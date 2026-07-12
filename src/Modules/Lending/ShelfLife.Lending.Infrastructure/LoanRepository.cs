using Microsoft.EntityFrameworkCore;
using ShelfLife.Lending.Domain;

namespace ShelfLife.Lending.Infrastructure;

public sealed class LoanRepository : ILoanRepository
{
    private readonly LendingDbContext _db;

    public LoanRepository(LendingDbContext db) => _db = db;

    public Task<Loan?> FindByIdAsync(Guid id, CancellationToken ct = default) =>
        _db.Loans.Include(l => l.Holds).FirstOrDefaultAsync(l => l.Id == id, ct);

    public Task<Loan?> FindActiveLoanByCopyAsync(Guid copyId, CancellationToken ct = default) =>
        _db.Loans.Include(l => l.Holds)
            .FirstOrDefaultAsync(l => l.CopyId == copyId && l.Status == LoanStatus.Active, ct);

    public Task<bool> HasActiveLoanForTitleAsync(Guid memberId, Guid bookTitleId, CancellationToken ct = default) =>
        // "Active" here means the member still holds the book — i.e. not yet returned
        // (Active or Overdue). A returned loan does not block a new hold.
        _db.Loans.AnyAsync(
            l => l.MemberId == memberId
              && l.BookTitleId == bookTitleId
              && l.Status != LoanStatus.Returned, ct);

    public async Task<Loan?> FindLoanWithPendingHoldForTitleAsync(Guid bookTitleId, CancellationToken ct = default)
    {
        // Holds for a title are spread across the loans of its copies. The front of the
        // queue is the earliest-placed pending hold; load its owning loan (with holds) so
        // the aggregate can promote it via the same logic used on return.
        var candidates = await _db.Loans
            .Include(l => l.Holds)
            .Where(l => l.Holds.Any(h => h.BookTitleId == bookTitleId && h.Status == HoldStatus.Pending))
            .ToListAsync(ct);

        return candidates
            .OrderBy(l => l.Holds
                .Where(h => h.BookTitleId == bookTitleId && h.Status == HoldStatus.Pending)
                .Min(h => h.PlacedAt))
            .FirstOrDefault();
    }

    public Task<Loan?> FindLoanWithReadyHoldForMemberAsync(Guid memberId, Guid bookTitleId, CancellationToken ct = default) =>
        _db.Loans.Include(l => l.Holds)
            .FirstOrDefaultAsync(l => l.Holds.Any(h =>
                h.MemberId == memberId && h.BookTitleId == bookTitleId && h.Status == HoldStatus.Ready), ct);

    public async Task<IReadOnlyList<Loan>> GetLoansWithDueReadyHoldsAsync(DateTimeOffset asOf, CancellationToken ct = default) =>
        await _db.Loans.Include(l => l.Holds)
            .Where(l => l.Holds.Any(h =>
                h.Status == HoldStatus.Ready && h.ExpiresAt != null && h.ExpiresAt <= asOf))
            .ToListAsync(ct);

    public async Task<IReadOnlyList<Loan>> GetOverdueLoansAsync(CancellationToken ct = default)
    {
        var now = DateTimeOffset.UtcNow;
        return await _db.Loans
            .Where(l => l.Status == LoanStatus.Active && l.Period.DueDate < now && l.ReminderSentAt == null)
            .ToListAsync(ct);
    }

    public async Task AddAsync(Loan loan, CancellationToken ct = default) =>
        await _db.Loans.AddAsync(loan, ct);
}
