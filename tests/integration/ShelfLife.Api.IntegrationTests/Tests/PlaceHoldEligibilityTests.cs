using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ShelfLife.Api.IntegrationTests.Fixtures;
using ShelfLife.Lending.Infrastructure;

namespace ShelfLife.Api.IntegrationTests.Tests;

/// <summary>
/// Business rule: a member may not place a hold on a title they currently have on an
/// active loan (they already have the book). Members are represented by bare GUIDs —
/// borrow/hold do not validate member existence, so this avoids polluting the shared
/// Members table other suites assert against.
/// </summary>
[Collection("Integration")]
[Trait("Category", "Integration")]
public sealed class PlaceHoldEligibilityTests(ShelfLifeApiFactory factory)
{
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

    private async Task<Guid> AddBookWithOneCopyAsync(HttpClient lib)
    {
        var addBook = await lib.PostAsJsonAsync("/api/v1/catalog/books/manual", new
        {
            Title = $"Hold Eligibility {Guid.NewGuid():N}",
            Author = "Test Author",
            PublicationYear = 2012,
        });
        addBook.EnsureSuccessStatusCode();
        var bookId = (await addBook.Content.ReadFromJsonAsync<IdBody>())!.Id;

        var addCopy = await lib.PostAsJsonAsync($"/api/v1/catalog/books/{bookId}/copies",
            new { Barcode = $"HE-{Guid.NewGuid():N}" });
        addCopy.EnsureSuccessStatusCode();
        return bookId;
    }

    private async Task BorrowAsync(HttpClient lib, Guid memberId, Guid bookId) =>
        (await lib.PostAsJsonAsync("/api/v1/lending/loans", new { MemberId = memberId, BookTitleId = bookId }))
            .EnsureSuccessStatusCode();

    private Task<HttpResponseMessage> PlaceHoldAsync(Guid memberId, Guid bookId) =>
        MemberClient(memberId).PostAsJsonAsync("/api/v1/lending/holds", new { BookTitleId = bookId });

    private async Task<int> HoldCountAsync(Guid bookId, Guid memberId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<LendingDbContext>();
        return (await db.Loans.Include(l => l.Holds).ToListAsync())
            .SelectMany(l => l.Holds)
            .Count(h => h.BookTitleId == bookId && h.MemberId == memberId);
    }

    // ── Rule: cannot hold a book you already have on loan ───────────────────────

    [Fact]
    public async Task PlaceHold_WhenMemberHasActiveLoanOnSameBook_Returns400AndCreatesNoHold()
    {
        var lib = LibrarianClient();
        var bookId = await AddBookWithOneCopyAsync(lib);
        var member = Guid.NewGuid();

        await BorrowAsync(lib, member, bookId); // member now holds the only copy

        var resp = await PlaceHoldAsync(member, bookId);

        resp.StatusCode.Should().Be(HttpStatusCode.BadRequest,
            "a member with an active loan on the title must not be allowed to place a hold");
        (await resp.Content.ReadAsStringAsync()).Should().Contain("active loan");
        (await HoldCountAsync(bookId, member)).Should().Be(0, "no hold should have been created");
    }

    // ── Valid: another member (no active loan) can still place a hold ───────────

    [Fact]
    public async Task PlaceHold_WhenMemberHasNoActiveLoan_Succeeds()
    {
        var lib = LibrarianClient();
        var bookId = await AddBookWithOneCopyAsync(lib);

        var borrower = Guid.NewGuid();
        await BorrowAsync(lib, borrower, bookId); // borrower takes the only copy

        var waiter = Guid.NewGuid();
        var resp = await PlaceHoldAsync(waiter, bookId);

        resp.StatusCode.Should().Be(HttpStatusCode.Created,
            "a member without an active loan may queue for the title");
        (await HoldCountAsync(bookId, waiter)).Should().Be(1);
    }

    // ── Valid: a borrower can still hold a *different* title ────────────────────

    [Fact]
    public async Task PlaceHold_OnDifferentBookNotBorrowed_Succeeds()
    {
        var lib = LibrarianClient();
        var bookA = await AddBookWithOneCopyAsync(lib);
        var bookB = await AddBookWithOneCopyAsync(lib);

        var member = Guid.NewGuid();
        await BorrowAsync(lib, member, bookA); // member holds book A

        // Someone else takes book B's only copy so a hold can be placed against it.
        await BorrowAsync(lib, Guid.NewGuid(), bookB);

        // The member has no loan for book B, so holding it is allowed.
        var resp = await PlaceHoldAsync(member, bookB);

        resp.StatusCode.Should().Be(HttpStatusCode.Created);
        (await HoldCountAsync(bookB, member)).Should().Be(1);
    }

    private sealed record IdBody(Guid Id);
}
