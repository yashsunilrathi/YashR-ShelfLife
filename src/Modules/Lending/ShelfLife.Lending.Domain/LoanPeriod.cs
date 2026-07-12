using ShelfLife.SharedKernel;

namespace ShelfLife.Lending.Domain;

public sealed class LoanPeriod : ValueObject
{
    public DateTimeOffset BorrowedAt { get; }
    public DateTimeOffset DueDate { get; }

    private LoanPeriod(DateTimeOffset borrowedAt, DateTimeOffset dueDate)
    {
        BorrowedAt = borrowedAt;
        DueDate = dueDate;
    }

    public static LoanPeriod Create(DateTimeOffset borrowedAt, int loanDays = 14)
    {
        if (loanDays <= 0) throw new ArgumentException("Loan days must be positive.");
        return new LoanPeriod(borrowedAt, borrowedAt.AddDays(loanDays));
    }

    // Overload for a precise duration so the loan period can be configured (e.g. minutes)
    // for testing/demos without changing the day-based production default.
    public static LoanPeriod Create(DateTimeOffset borrowedAt, TimeSpan duration)
    {
        if (duration <= TimeSpan.Zero) throw new ArgumentException("Loan duration must be positive.");
        return new LoanPeriod(borrowedAt, borrowedAt.Add(duration));
    }

    public bool IsOverdue(DateTimeOffset now) => now > DueDate;

    protected override IEnumerable<object?> GetEqualityComponents()
    {
        yield return BorrowedAt;
        yield return DueDate;
    }
}
