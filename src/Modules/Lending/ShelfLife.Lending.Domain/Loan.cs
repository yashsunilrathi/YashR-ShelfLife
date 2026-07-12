using ShelfLife.SharedKernel;

namespace ShelfLife.Lending.Domain;

public enum LoanStatus { Active, Returned, Overdue }

public sealed class Loan : AggregateRoot<Guid>
{
    private readonly List<Hold> _holds = [];

    public Guid MemberId { get; private set; }
    public Guid BookTitleId { get; private set; }
    public Guid CopyId { get; private set; }
    public LoanPeriod Period { get; private set; } = null!;
    public LoanStatus Status { get; private set; } = LoanStatus.Active;
    public DateTimeOffset? ReturnedAt { get; private set; }
    public DateTimeOffset? ReminderSentAt { get; private set; }

    public IReadOnlyList<Hold> Holds => _holds.AsReadOnly();

    private Loan() { }

    public static Loan Create(Guid id, Guid memberId, Guid bookTitleId, Guid copyId, LoanPeriod period)
    {
        var loan = new Loan
        {
            Id = id,
            MemberId = memberId,
            BookTitleId = bookTitleId,
            CopyId = copyId,
            Period = period
        };
        loan.Raise(new LoanCreatedDomainEvent(
            Guid.NewGuid(), DateTimeOffset.UtcNow,
            id, memberId, bookTitleId, copyId, period.DueDate));
        return loan;
    }

    public void Return()
    {
        if (Status == LoanStatus.Returned)
            throw new InvalidOperationException("Loan already returned.");

        Status = LoanStatus.Returned;
        ReturnedAt = DateTimeOffset.UtcNow;
        Raise(new LoanReturnedDomainEvent(
            Guid.NewGuid(), DateTimeOffset.UtcNow,
            Id, MemberId, BookTitleId, CopyId));

        // Hold promotion is orchestrated at the title level by the application layer
        // (ProcessHoldQueueHandler), so the front of the queue is served regardless of
        // which loan a hold happened to be placed against — and a copy is reserved for it.
    }

    /// <summary>
    /// Promotes the earliest pending hold on this loan to <see cref="HoldStatus.Ready"/>
    /// and raises <see cref="HoldReadyDomainEvent"/>. Shared by the return workflow and
    /// the add-copy workflow so a hold is promoted under identical business rules whenever
    /// a copy of the title becomes available. Returns the promoted hold, or null when no
    /// pending hold is waiting.
    /// </summary>
    public Hold? PromoteNextHold()
    {
        // Serve the queue in FIFO order. The owned Holds collection has no guaranteed load
        // order (EF materialises it by key), so order explicitly by when the hold was placed
        // to keep queue order deterministic and correct.
        var nextHold = _holds
            .Where(h => h.Status == HoldStatus.Pending)
            .OrderBy(h => h.PlacedAt)
            .ThenBy(h => h.Id)
            .FirstOrDefault();
        if (nextHold is null)
            return null;

        nextHold.MarkReady();
        Raise(new HoldReadyDomainEvent(
            Guid.NewGuid(), DateTimeOffset.UtcNow,
            nextHold.Id, nextHold.MemberId, BookTitleId, nextHold.ExpiresAt!.Value));
        return nextHold;
    }

    public Hold PlaceHold(Guid holdId, Guid memberId)
    {
        if (_holds.Any(h => h.MemberId == memberId && h.Status == HoldStatus.Pending))
            throw new InvalidOperationException("Member already has an active hold on this title.");

        var hold = Hold.Create(holdId, memberId, BookTitleId);
        _holds.Add(hold);
        Raise(new HoldPlacedDomainEvent(Guid.NewGuid(), DateTimeOffset.UtcNow, holdId, memberId, BookTitleId));
        return hold;
    }

    /// <summary>
    /// Completes the member's READY hold on this loan (they have picked up / borrowed the
    /// reserved copy) so no stale READY hold is left behind. Returns the completed hold, or null.
    /// </summary>
    public Hold? CompleteReadyHold(Guid memberId)
    {
        var hold = _holds.FirstOrDefault(h => h.MemberId == memberId && h.Status == HoldStatus.Ready);
        hold?.Complete();
        return hold;
    }

    /// <summary>
    /// Expires every READY hold on this loan whose pickup window has closed as of
    /// <paramref name="asOf"/>. Returns the holds that were expired so the caller can release
    /// their reserved copies and promote the next member in each queue.
    /// </summary>
    public IReadOnlyList<Hold> ExpireDueReadyHolds(DateTimeOffset asOf)
    {
        var due = _holds
            .Where(h => h.Status == HoldStatus.Ready && h.ExpiresAt.HasValue && h.ExpiresAt.Value <= asOf)
            .ToList();
        foreach (var hold in due)
            hold.Expire();
        return due;
    }

    public void MarkOverdue()
    {
        Status = LoanStatus.Overdue;
        Raise(new LoanOverdueDomainEvent(
            Guid.NewGuid(), DateTimeOffset.UtcNow,
            Id, MemberId, BookTitleId, Period.DueDate));
    }

    public void RecordReminderSent() => ReminderSentAt = DateTimeOffset.UtcNow;
}
