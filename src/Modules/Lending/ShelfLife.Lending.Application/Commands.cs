using Microsoft.Extensions.Configuration;
using ShelfLife.Catalog.Domain;
using ShelfLife.Lending.Domain;
using ShelfLife.SharedKernel;

namespace ShelfLife.Lending.Application;

// ── Borrow Book ───────────────────────────────────────────────────────────────

public sealed record BorrowBookCommand(Guid MemberId, Guid BookTitleId);
public sealed record BorrowBookResult(Guid LoanId, DateTimeOffset DueDate);

public sealed class BorrowBookHandler
{
    private readonly ILoanRepository _loans;
    private readonly IBookTitleRepository _books;
    private readonly IUnitOfWork _uow;
    private readonly IConfiguration _config;

    public BorrowBookHandler(ILoanRepository loans, IBookTitleRepository books, IUnitOfWork uow, IConfiguration config)
    {
        _loans = loans;
        _books = books;
        _uow = uow;
        _config = config;
    }

    public async Task<Result<BorrowBookResult>> HandleAsync(BorrowBookCommand cmd, CancellationToken ct = default)
    {
        var book = await _books.FindByIdAsync(cmd.BookTitleId, ct);
        if (book is null) return Result.Failure<BorrowBookResult>("Book title not found.");

        // A member holding a READY hold may take a copy reserved for the queue; everyone
        // else may only take a freely-available (non-reserved) copy, so reserved copies are
        // never handed to the wrong person.
        var holdLoan = await _loans.FindLoanWithReadyHoldForMemberAsync(cmd.MemberId, cmd.BookTitleId, ct);
        var copy = holdLoan is not null
            ? book.GetReservedCopy() ?? book.GetAvailableCopy()
            : book.GetAvailableCopy();
        if (copy is null) return Result.Failure<BorrowBookResult>("No copy available. Place a hold instead.");

        // Loan period defaults to 14 days; Lending:LoanPeriodMinutes overrides it (testing/demos).
        var overrideMinutes = _config.GetValue("Lending:LoanPeriodMinutes", 0);
        var period = overrideMinutes > 0
            ? LoanPeriod.Create(DateTimeOffset.UtcNow, TimeSpan.FromMinutes(overrideMinutes))
            : LoanPeriod.Create(DateTimeOffset.UtcNow);
        var loan = Loan.Create(Guid.NewGuid(), cmd.MemberId, cmd.BookTitleId, copy.Id, period);
        book.LoanCopy(copy.Id, loan.Id);

        // Fulfilling a hold closes it so no stale READY hold remains and the reservation
        // (the copy just moved to OnLoan) is consumed.
        holdLoan?.CompleteReadyHold(cmd.MemberId);

        await _loans.AddAsync(loan, ct);
        await _uow.SaveChangesAsync(ct);
        return Result.Success(new BorrowBookResult(loan.Id, period.DueDate));
    }
}

// ── Return Book ───────────────────────────────────────────────────────────────

public sealed record ReturnBookCommand(Guid LoanId);

public sealed class ReturnBookHandler
{
    private readonly ILoanRepository _loans;
    private readonly IBookTitleRepository _books;
    private readonly IUnitOfWork _uow;
    private readonly ProcessHoldQueueHandler _processHoldQueue;

    public ReturnBookHandler(
        ILoanRepository loans,
        IBookTitleRepository books,
        IUnitOfWork uow,
        ProcessHoldQueueHandler processHoldQueue)
    {
        _loans = loans;
        _books = books;
        _uow = uow;
        _processHoldQueue = processHoldQueue;
    }

    public async Task<Result> HandleAsync(ReturnBookCommand cmd, CancellationToken ct = default)
    {
        var loan = await _loans.FindByIdAsync(cmd.LoanId, ct);
        if (loan is null) return Result.Failure("Loan not found.");
        if (loan.Status == LoanStatus.Returned) return Result.Failure("Loan already returned.");

        var book = await _books.FindByIdAsync(loan.BookTitleId, ct);
        if (book is null) return Result.Failure("Book title not found.");

        loan.Return();
        book.ReturnCopy(loan.CopyId);
        await _uow.SaveChangesAsync(ct);

        // The freed copy may satisfy the next member in the queue. Run the shared queue
        // logic (also used by add-copy and expiry) so the front-of-queue hold — wherever
        // it was placed — is promoted to READY and a copy is reserved for it.
        await _processHoldQueue.HandleAsync(new ProcessHoldQueueCommand(loan.BookTitleId), ct);
        return Result.Success();
    }
}

// ── Place Hold ────────────────────────────────────────────────────────────────

public sealed record PlaceHoldCommand(Guid MemberId, Guid BookTitleId);

public sealed class PlaceHoldHandler
{
    private readonly ILoanRepository _loans;
    private readonly IBookTitleRepository _books;
    private readonly IUnitOfWork _uow;

    public PlaceHoldHandler(ILoanRepository loans, IBookTitleRepository books, IUnitOfWork uow)
    {
        _loans = loans;
        _books = books;
        _uow = uow;
    }

    public async Task<Result<Guid>> HandleAsync(PlaceHoldCommand cmd, CancellationToken ct = default)
    {
        var book = await _books.FindByIdAsync(cmd.BookTitleId, ct);
        if (book is null) return Result.Failure<Guid>("Book title not found.");

        // A member who already has this title on an active loan must not queue for it.
        if (await _loans.HasActiveLoanForTitleAsync(cmd.MemberId, cmd.BookTitleId, ct))
            return Result.Failure<Guid>("You already have an active loan for this book.");

        if (book.HasAvailableCopy()) return Result.Failure<Guid>("Book is available — borrow it directly.");

        var onLoanCopy = book.Copies.FirstOrDefault(c => c.Status == Catalog.Domain.CopyStatus.OnLoan);
        if (onLoanCopy is null) return Result.Failure<Guid>("No copies available to place a hold against.");

        var activeLoan = await _loans.FindActiveLoanByCopyAsync(onLoanCopy.Id, ct);

        if (activeLoan is null) return Result.Failure<Guid>("No active loan found to place hold against.");

        try
        {
            var hold = activeLoan.PlaceHold(Guid.NewGuid(), cmd.MemberId);
            await _uow.SaveChangesAsync(ct);
            return Result.Success(hold.Id);
        }
        catch (InvalidOperationException ex)
        {
            return Result.Failure<Guid>(ex.Message);
        }
    }
}

// ── Process Hold Queue ─────────────────────────────────────────────────────────
// Runs the same hold-promotion logic used by the return workflow, but triggered
// whenever a title's available inventory increases (e.g. a new copy is added).
// Promotes the first waiting hold to Ready and raises HoldReadyDomainEvent, which
// flows through the existing outbox → notification pipeline.

public sealed record ProcessHoldQueueCommand(Guid BookTitleId);

public sealed class ProcessHoldQueueHandler
{
    private readonly ILoanRepository _loans;
    private readonly IBookTitleRepository _books;
    private readonly IUnitOfWork _uow;

    public ProcessHoldQueueHandler(ILoanRepository loans, IBookTitleRepository books, IUnitOfWork uow)
    {
        _loans = loans;
        _books = books;
        _uow = uow;
    }

    public async Task<Result> HandleAsync(ProcessHoldQueueCommand cmd, CancellationToken ct = default)
    {
        var book = await _books.FindByIdAsync(cmd.BookTitleId, ct);
        if (book is null) return Result.Failure("Book title not found.");

        // Only promote a hold while a copy is actually free to satisfy it — mirrors the
        // return workflow, where the returned copy becomes available before promotion.
        if (!book.HasAvailableCopy()) return Result.Success();

        var loan = await _loans.FindLoanWithPendingHoldForTitleAsync(cmd.BookTitleId, ct);
        if (loan is null) return Result.Success(); // no one waiting in the queue

        var promoted = loan.PromoteNextHold();
        if (promoted is not null)
        {
            // Reserve the copy that satisfies this hold so it cannot be borrowed by others.
            // Availability was checked above, so a copy is free to reserve.
            book.ReserveCopy();
            await _uow.SaveChangesAsync(ct);
        }

        return Result.Success();
    }
}

// ── Expire Ready Holds ─────────────────────────────────────────────────────────
// Background maintenance: any READY hold past its pickup window is expired, its
// reserved copy is released, and the next member in that title's queue is promoted
// (reusing ProcessHoldQueueHandler). Notifications for the newly-promoted member
// flow through the existing HoldReadyDomainEvent → outbox pipeline.

public sealed class ExpireReadyHoldsHandler
{
    private readonly ILoanRepository _loans;
    private readonly IBookTitleRepository _books;
    private readonly IUnitOfWork _uow;
    private readonly ProcessHoldQueueHandler _processHoldQueue;

    public ExpireReadyHoldsHandler(
        ILoanRepository loans,
        IBookTitleRepository books,
        IUnitOfWork uow,
        ProcessHoldQueueHandler processHoldQueue)
    {
        _loans = loans;
        _books = books;
        _uow = uow;
        _processHoldQueue = processHoldQueue;
    }

    /// <summary>Returns the number of holds expired.</summary>
    public async Task<int> HandleAsync(CancellationToken ct = default)
    {
        var now = DateTimeOffset.UtcNow;
        var loans = await _loans.GetLoansWithDueReadyHoldsAsync(now, ct);

        // One release per expired hold, tracking each affected title so we can promote
        // exactly one replacement hold per freed copy (no over-promising).
        var freedTitleIds = new List<Guid>();
        foreach (var loan in loans)
        {
            foreach (var expired in loan.ExpireDueReadyHolds(now))
            {
                var book = await _books.FindByIdAsync(expired.BookTitleId, ct);
                book?.ReleaseReservedCopy();
                freedTitleIds.Add(expired.BookTitleId);
            }
        }

        if (freedTitleIds.Count == 0)
            return 0;

        await _uow.SaveChangesAsync(ct);

        // Promote the next hold for each freed copy — identical queue logic to return/add-copy.
        foreach (var titleId in freedTitleIds)
            await _processHoldQueue.HandleAsync(new ProcessHoldQueueCommand(titleId), ct);

        return freedTitleIds.Count;
    }
}

// ── Send Overdue Reminders ──────────────────────────────────────────────────────
// Shared overdue-scan logic. Any Active loan past its due date that has not yet been
// reminded is marked Overdue (which raises LoanOverdueDomainEvent → outbox → notification
// + insights pipeline) and stamped so it is reminded exactly once. Hosted both in-process
// by the API (OverdueReminderHostedService) and by the standalone ShelfLife.OverdueWorker.

public sealed class SendOverdueRemindersHandler
{
    private readonly ILoanRepository _loans;
    private readonly IUnitOfWork _uow;

    public SendOverdueRemindersHandler(ILoanRepository loans, IUnitOfWork uow)
    {
        _loans = loans;
        _uow = uow;
    }

    /// <summary>Returns the number of overdue reminders raised.</summary>
    public async Task<int> HandleAsync(CancellationToken ct = default)
    {
        var overdue = await _loans.GetOverdueLoansAsync(ct);
        if (overdue.Count == 0)
            return 0;

        foreach (var loan in overdue)
        {
            loan.MarkOverdue();        // status → Overdue + raises LoanOverdueDomainEvent
            loan.RecordReminderSent(); // stamp so this loan is never reminded again
        }

        await _uow.SaveChangesAsync(ct);
        return overdue.Count;
    }
}
