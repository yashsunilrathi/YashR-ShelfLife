using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ShelfLife.Api.IntegrationTests.Fixtures;
using ShelfLife.Catalog.Domain;
using ShelfLife.Catalog.Infrastructure;
using ShelfLife.Lending.Application;
using ShelfLife.Lending.Domain;
using ShelfLife.Lending.Infrastructure;

namespace ShelfLife.Api.IntegrationTests.Tests;

/// <summary>
/// End-to-end coverage of the production hold-fulfillment workflow: reserving a copy when
/// a hold becomes READY, borrowing the reserved copy (hold completed), blocking other
/// members from reserved copies, expiring stale holds, and promoting the next member.
/// </summary>
[Collection("Integration")]
[Trait("Category", "Integration")]
public sealed class HoldFulfillmentTests(ShelfLifeApiFactory factory)
{
    // ── HTTP helpers ────────────────────────────────────────────────────────────
    //
    // Members are represented by bare GUIDs rather than registered identity accounts.
    // Borrowing and hold placement do not validate member existence (the Lending and
    // Identity modules are decoupled — no cross-module FK), so this keeps these tests from
    // polluting the shared Members table that other suites (e.g. MembersTests) assert against.

    private HttpClient LibrarianClient()
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", TestTokenHelper.LibrarianToken(Guid.NewGuid()));
        return client;
    }

    private HttpClient MemberClient(Guid memberId)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", TestTokenHelper.MemberToken(memberId));
        return client;
    }

    private async Task<Guid> AddBookAsync(HttpClient lib)
    {
        var resp = await lib.PostAsJsonAsync("/api/v1/catalog/books/manual", new
        {
            Title = $"Reserved Reads {Guid.NewGuid():N}",
            Author = "Test Author",
            PublicationYear = 2010,
        });
        resp.EnsureSuccessStatusCode();
        return (await resp.Content.ReadFromJsonAsync<IdBody>())!.Id;
    }

    private async Task AddCopyAsync(HttpClient lib, Guid bookId)
    {
        var resp = await lib.PostAsJsonAsync($"/api/v1/catalog/books/{bookId}/copies",
            new { Barcode = $"HF-{Guid.NewGuid():N}" });
        resp.EnsureSuccessStatusCode();
    }

    private async Task<Guid> BorrowAsync(HttpClient lib, Guid memberId, Guid bookId)
    {
        var resp = await lib.PostAsJsonAsync("/api/v1/lending/loans",
            new { MemberId = memberId, BookTitleId = bookId });
        resp.StatusCode.Should().Be(HttpStatusCode.Created);
        return (await resp.Content.ReadFromJsonAsync<BorrowBody>())!.LoanId;
    }

    private async Task PlaceHoldAsync(Guid memberId, Guid bookId)
    {
        var resp = await MemberClient(memberId).PostAsJsonAsync("/api/v1/lending/holds",
            new { BookTitleId = bookId });
        resp.StatusCode.Should().Be(HttpStatusCode.Created, "a hold is allowed when no copy is available");
    }

    private async Task ReturnAsync(HttpClient lib, Guid loanId) =>
        (await lib.PostAsJsonAsync($"/api/v1/lending/loans/{loanId}/return", new { }))
            .EnsureSuccessStatusCode();

    // ── DB helpers ────────────────────────────────────────────────────────────

    private async Task<HoldStatus> HoldStatusAsync(Guid bookId, Guid memberId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<LendingDbContext>();
        var hold = (await db.Loans.Include(l => l.Holds).ToListAsync())
            .SelectMany(l => l.Holds)
            .Where(h => h.BookTitleId == bookId && h.MemberId == memberId)
            .OrderByDescending(h => h.PlacedAt)
            .First();
        return hold.Status;
    }

    private async Task<(int Available, int Reserved, int OnLoan)> CopyCountsAsync(Guid bookId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CatalogDbContext>();
        var title = await db.BookTitles.Include(b => b.Copies).FirstAsync(b => b.Id == bookId);
        return (
            title.Copies.Count(c => c.Status == CopyStatus.Available),
            title.Copies.Count(c => c.Status == CopyStatus.Reserved),
            title.Copies.Count(c => c.Status == CopyStatus.OnLoan));
    }

    private async Task ForceReadyHoldExpiredAsync(Guid bookId, Guid memberId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<LendingDbContext>();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE [lending].[Holds]
            SET    [ExpiresAt] = {DateTimeOffset.UtcNow.AddDays(-1)}
            WHERE  [BookTitleId] = {bookId} AND [MemberId] = {memberId} AND [Status] = 'Ready'
            """);
    }

    private async Task<int> RunExpiryAsync()
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var handler = scope.ServiceProvider.GetRequiredService<ExpireReadyHoldsHandler>();
        return await handler.HandleAsync();
    }

    // ── Scenario: single hold, return reserves the copy ─────────────────────────

    [Fact]
    public async Task Return_WithWaitingHold_ReservesCopyAndMarksHoldReady()
    {
        var lib = LibrarianClient();
        var bookId = await AddBookAsync(lib);
        await AddCopyAsync(lib, bookId);

        var memberA = Guid.NewGuid();
        var loanA = await BorrowAsync(lib, memberA, bookId);

        var memberB = Guid.NewGuid();
        await PlaceHoldAsync(memberB, bookId);

        await ReturnAsync(lib, loanA);

        (await HoldStatusAsync(bookId, memberB)).Should().Be(HoldStatus.Ready);

        var (available, reserved, onLoan) = await CopyCountsAsync(bookId);
        available.Should().Be(0, "the freed copy is now reserved, not freely available");
        reserved.Should().Be(1);
        onLoan.Should().Be(0);
    }

    // ── Scenario: the reserved member borrows the reserved copy ─────────────────

    [Fact]
    public async Task ReservedMember_BorrowsReservedCopy_HoldFulfilledAndReservationConsumed()
    {
        var lib = LibrarianClient();
        var bookId = await AddBookAsync(lib);
        await AddCopyAsync(lib, bookId);

        var memberA = Guid.NewGuid();
        var loanA = await BorrowAsync(lib, memberA, bookId);
        var memberB = Guid.NewGuid();
        await PlaceHoldAsync(memberB, bookId);
        await ReturnAsync(lib, loanA); // B → Ready, copy reserved

        // B picks up (librarian issues the loan on B's behalf).
        await BorrowAsync(lib, memberB, bookId);

        (await HoldStatusAsync(bookId, memberB)).Should().Be(HoldStatus.Fulfilled,
            "borrowing the reserved copy must close the hold — no stale READY hold");

        var (available, reserved, onLoan) = await CopyCountsAsync(bookId);
        available.Should().Be(0);
        reserved.Should().Be(0, "the reservation is consumed by the loan");
        onLoan.Should().Be(1);
    }

    // ── Scenario: another member cannot take a reserved copy ────────────────────

    [Fact]
    public async Task OtherMember_CannotBorrowReservedCopy_Returns400()
    {
        var lib = LibrarianClient();
        var bookId = await AddBookAsync(lib);
        await AddCopyAsync(lib, bookId);

        var memberA = Guid.NewGuid();
        var loanA = await BorrowAsync(lib, memberA, bookId);
        var memberB = Guid.NewGuid();
        await PlaceHoldAsync(memberB, bookId);
        await ReturnAsync(lib, loanA); // copy reserved for B

        // C has no hold — the reserved copy must be off-limits.
        var memberC = Guid.NewGuid();
        var resp = await lib.PostAsJsonAsync("/api/v1/lending/loans",
            new { MemberId = memberC, BookTitleId = bookId });

        resp.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var (_, reserved, _) = await CopyCountsAsync(bookId);
        reserved.Should().Be(1, "the reservation for B must remain intact");
        (await HoldStatusAsync(bookId, memberB)).Should().Be(HoldStatus.Ready);
    }

    // ── Scenario: expiry with no one else waiting releases the copy ─────────────

    [Fact]
    public async Task ExpiredReadyHold_WithNoQueue_ReleasesCopyAndExpiresHold()
    {
        var lib = LibrarianClient();
        var bookId = await AddBookAsync(lib);
        await AddCopyAsync(lib, bookId);

        var memberA = Guid.NewGuid();
        var loanA = await BorrowAsync(lib, memberA, bookId);
        var memberB = Guid.NewGuid();
        await PlaceHoldAsync(memberB, bookId);
        await ReturnAsync(lib, loanA); // B → Ready, copy reserved

        await ForceReadyHoldExpiredAsync(bookId, memberB);
        var expired = await RunExpiryAsync();

        expired.Should().BeGreaterThanOrEqualTo(1);
        (await HoldStatusAsync(bookId, memberB)).Should().Be(HoldStatus.Expired);

        var (available, reserved, onLoan) = await CopyCountsAsync(bookId);
        available.Should().Be(1, "an expired hold releases its reserved copy back to the shelf");
        reserved.Should().Be(0);
        onLoan.Should().Be(0);
    }

    // ── Scenario: expiry promotes the next member in the queue ──────────────────

    [Fact]
    public async Task ExpiredReadyHold_WithQueue_PromotesNextMemberAndKeepsCopyReserved()
    {
        var lib = LibrarianClient();
        var bookId = await AddBookAsync(lib);
        await AddCopyAsync(lib, bookId);

        var memberA = Guid.NewGuid();
        var loanA = await BorrowAsync(lib, memberA, bookId);

        var memberB = Guid.NewGuid();
        var memberC = Guid.NewGuid();
        await PlaceHoldAsync(memberB, bookId); // first in queue
        await PlaceHoldAsync(memberC, bookId); // second in queue

        await ReturnAsync(lib, loanA); // B → Ready (front of queue), copy reserved

        (await HoldStatusAsync(bookId, memberB)).Should().Be(HoldStatus.Ready);
        (await HoldStatusAsync(bookId, memberC)).Should().Be(HoldStatus.Pending);

        await ForceReadyHoldExpiredAsync(bookId, memberB);
        await RunExpiryAsync();

        (await HoldStatusAsync(bookId, memberB)).Should().Be(HoldStatus.Expired);
        (await HoldStatusAsync(bookId, memberC)).Should().Be(HoldStatus.Ready,
            "the next member in the queue is promoted when the front hold expires");

        var (available, reserved, onLoan) = await CopyCountsAsync(bookId);
        available.Should().Be(0);
        reserved.Should().Be(1, "the copy stays reserved — now for C");
        onLoan.Should().Be(0);
    }

    // ── Scenario: multiple copies + multiple holds never over-promise ───────────

    [Fact]
    public async Task MultipleCopies_MultipleHolds_ReservationsMatchInventory()
    {
        var lib = LibrarianClient();
        var bookId = await AddBookAsync(lib);
        await AddCopyAsync(lib, bookId);
        await AddCopyAsync(lib, bookId);

        var borrower1 = Guid.NewGuid();
        var borrower2 = Guid.NewGuid();
        var loan1 = await BorrowAsync(lib, borrower1, bookId);
        var loan2 = await BorrowAsync(lib, borrower2, bookId);

        var memberB = Guid.NewGuid();
        var memberD = Guid.NewGuid();
        await PlaceHoldAsync(memberB, bookId); // first
        await PlaceHoldAsync(memberD, bookId); // second

        // Two returns free two copies → both holds become READY, both copies reserved.
        await ReturnAsync(lib, loan1);
        await ReturnAsync(lib, loan2);

        (await HoldStatusAsync(bookId, memberB)).Should().Be(HoldStatus.Ready);
        (await HoldStatusAsync(bookId, memberD)).Should().Be(HoldStatus.Ready);

        var counts = await CopyCountsAsync(bookId);
        counts.Available.Should().Be(0);
        counts.Reserved.Should().Be(2, "two ready holds are backed by exactly two reserved copies");
        counts.OnLoan.Should().Be(0);

        // B picks up: one reservation is consumed, D's remains.
        await BorrowAsync(lib, memberB, bookId);

        (await HoldStatusAsync(bookId, memberB)).Should().Be(HoldStatus.Fulfilled);
        (await HoldStatusAsync(bookId, memberD)).Should().Be(HoldStatus.Ready);

        var after = await CopyCountsAsync(bookId);
        after.Reserved.Should().Be(1, "one reservation remains for D");
        after.OnLoan.Should().Be(1);
        after.Available.Should().Be(0);
    }

    private sealed record IdBody(Guid Id);
    private sealed record BorrowBody(Guid LoanId, DateTimeOffset DueDate);
}
