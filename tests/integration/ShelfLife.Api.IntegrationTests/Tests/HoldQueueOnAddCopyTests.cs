using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ShelfLife.Api.IntegrationTests.Fixtures;
using ShelfLife.Catalog.Domain;
using ShelfLife.Catalog.Infrastructure;
using ShelfLife.Lending.Domain;
using ShelfLife.Lending.Infrastructure;

namespace ShelfLife.Api.IntegrationTests.Tests;

/// <summary>
/// Regression coverage for the bug where a waiting hold was only promoted on
/// return. Adding a new copy (inventory increase) must run the same hold-processing
/// logic and flip the first waiting hold to Ready.
/// </summary>
[Collection("Integration")]
[Trait("Category", "Integration")]
public sealed class HoldQueueOnAddCopyTests(ShelfLifeApiFactory factory)
{
    private async Task<Guid> RegisterMemberAsync()
    {
        var client = factory.CreateClient();
        var resp = await client.PostAsJsonAsync("/api/v1/identity/register", new
        {
            Email = $"holdq-{Guid.NewGuid()}@test.com",
            FullName = "Hold Queue Member",
            Password = "Pass123!",
        });
        resp.EnsureSuccessStatusCode();
        var body = await resp.Content.ReadFromJsonAsync<IdBody>();
        return body!.Id;
    }

    private HttpClient LibrarianClient()
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", TestTokenHelper.LibrarianToken(Guid.NewGuid()));
        return client;
    }

    private async Task<Guid> AddBookWithOneCopyAsync(HttpClient libClient)
    {
        var addBookResp = await libClient.PostAsJsonAsync("/api/v1/catalog/books/manual", new
        {
            Title = $"Clean Code {Guid.NewGuid():N}",
            Author = "Robert C. Martin",
            PublicationYear = 2008,
        });
        addBookResp.EnsureSuccessStatusCode();
        var bookTitleId = (await addBookResp.Content.ReadFromJsonAsync<IdBody>())!.Id;

        var addCopyResp = await libClient.PostAsJsonAsync(
            $"/api/v1/catalog/books/{bookTitleId}/copies",
            new { Barcode = $"HQ-{Guid.NewGuid():N}" });
        addCopyResp.EnsureSuccessStatusCode();

        return bookTitleId;
    }

    [Fact]
    public async Task AddCopy_WithWaitingHold_PromotesFirstHoldToReady()
    {
        // ── Arrange: one title, one copy, borrowed by member A ───────────────
        var libClient = LibrarianClient();
        var bookTitleId = await AddBookWithOneCopyAsync(libClient);

        var memberAId = await RegisterMemberAsync();
        var borrowResp = await libClient.PostAsJsonAsync("/api/v1/lending/loans",
            new { MemberId = memberAId, BookTitleId = bookTitleId });
        borrowResp.EnsureSuccessStatusCode();

        // ── Member B places a hold while no copy is available ────────────────
        var memberBId = await RegisterMemberAsync();
        var memberBClient = factory.CreateClient();
        memberBClient.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", TestTokenHelper.MemberToken(memberBId));

        var placeHoldResp = await memberBClient.PostAsJsonAsync("/api/v1/lending/holds",
            new { BookTitleId = bookTitleId });
        placeHoldResp.StatusCode.Should().Be(HttpStatusCode.Created, "no copy is available so a hold is allowed");

        // The hold must start life as Pending (nobody has returned/added a copy yet).
        (await GetHoldStatusAsync(bookTitleId, memberBId))
            .Should().Be(HoldStatus.Pending, "the hold waits until inventory frees up");

        // ── Act: librarian adds a second copy ────────────────────────────────
        var addCopyResp = await libClient.PostAsJsonAsync(
            $"/api/v1/catalog/books/{bookTitleId}/copies",
            new { Barcode = $"HQ-{Guid.NewGuid():N}" });
        addCopyResp.StatusCode.Should().Be(HttpStatusCode.Created);

        // ── Assert: hold auto-promoted to Ready with a pickup window ─────────
        await using var scope = factory.Services.CreateAsyncScope();
        var lendingDb = scope.ServiceProvider.GetRequiredService<LendingDbContext>();

        var hold = (await lendingDb.Loans.Include(l => l.Holds).ToListAsync())
            .SelectMany(l => l.Holds)
            .Single(h => h.BookTitleId == bookTitleId && h.MemberId == memberBId);

        hold.Status.Should().Be(HoldStatus.Ready, "adding a copy must run the hold-processing logic");
        hold.ReadyAt.Should().NotBeNull();
        hold.ExpiresAt.Should().NotBeNull();

        // ── Assert: the new copy is reserved for the promoted member (not free) ──
        // One copy is still OnLoan (member A); the newly-added copy is Reserved for B,
        // so it is no longer borrowable by anyone else — no over-promising.
        var catalogDb = scope.ServiceProvider.GetRequiredService<CatalogDbContext>();
        var title = await catalogDb.BookTitles.Include(b => b.Copies)
            .FirstAsync(b => b.Id == bookTitleId);
        title.Copies.Count(c => c.Status == CopyStatus.OnLoan).Should().Be(1);
        title.Copies.Count(c => c.Status == CopyStatus.Reserved).Should().Be(1);
        title.Copies.Count(c => c.Status == CopyStatus.Available).Should().Be(0);

        // ── Assert: notification pipeline triggered (hold-ready outbox row) ──
        var holdReadyMessages = await lendingDb.OutboxMessages
            .Where(m => m.TopicName == "shelflife.lending.hold-ready")
            .ToListAsync();
        holdReadyMessages.Should().Contain(m => m.Payload.Contains(memberBId.ToString()),
            "a HoldReady integration event must be queued so the member is notified");
    }

    [Fact]
    public async Task AddCopy_WithNoWaitingHold_AddsCopyAndPromotesNothing()
    {
        // Adding a copy when there is no queue must succeed and create no holds.
        var libClient = LibrarianClient();
        var bookTitleId = await AddBookWithOneCopyAsync(libClient);

        var addCopyResp = await libClient.PostAsJsonAsync(
            $"/api/v1/catalog/books/{bookTitleId}/copies",
            new { Barcode = $"HQ-{Guid.NewGuid():N}" });
        addCopyResp.StatusCode.Should().Be(HttpStatusCode.Created);

        await using var scope = factory.Services.CreateAsyncScope();
        var lendingDb = scope.ServiceProvider.GetRequiredService<LendingDbContext>();
        var holds = (await lendingDb.Loans.Include(l => l.Holds).ToListAsync())
            .SelectMany(l => l.Holds)
            .Where(h => h.BookTitleId == bookTitleId);
        holds.Should().BeEmpty();
    }

    private async Task<HoldStatus> GetHoldStatusAsync(Guid bookTitleId, Guid memberId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var lendingDb = scope.ServiceProvider.GetRequiredService<LendingDbContext>();
        var hold = (await lendingDb.Loans.Include(l => l.Holds).ToListAsync())
            .SelectMany(l => l.Holds)
            .Single(h => h.BookTitleId == bookTitleId && h.MemberId == memberId);
        return hold.Status;
    }

    private sealed record IdBody(Guid Id);
}
