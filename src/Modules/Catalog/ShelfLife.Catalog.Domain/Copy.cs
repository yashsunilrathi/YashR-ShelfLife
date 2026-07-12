using ShelfLife.SharedKernel;

namespace ShelfLife.Catalog.Domain;

public enum CopyCondition { Good, Damaged, Lost }
public enum CopyStatus { Available, OnLoan, Lost, Reserved }

public sealed class Copy : Entity<Guid>
{
    public CopyBarcode Barcode { get; private set; } = null!;
    public CopyCondition Condition { get; private set; } = CopyCondition.Good;
    public CopyStatus Status { get; private set; } = CopyStatus.Available;
    public Guid? CurrentLoanId { get; private set; }

    private Copy() { }

    internal static Copy Create(Guid id, CopyBarcode barcode)
        => new() { Id = id, Barcode = barcode };

    internal void Loan(Guid loanId)
    {
        // A copy reserved for a waiting member may be loaned (to fulfil that hold);
        // the caller is responsible for ensuring only the entitled member does so.
        if (Status is not (CopyStatus.Available or CopyStatus.Reserved))
            throw new InvalidOperationException($"Copy {Barcode} is not available.");
        Status = CopyStatus.OnLoan;
        CurrentLoanId = loanId;
    }

    internal void Return()
    {
        Status = CopyStatus.Available;
        CurrentLoanId = null;
    }

    internal void Reserve()
    {
        if (Status != CopyStatus.Available)
            throw new InvalidOperationException($"Copy {Barcode} cannot be reserved; it is {Status}.");
        Status = CopyStatus.Reserved;
    }

    internal void ReleaseReservation()
    {
        if (Status != CopyStatus.Reserved)
            throw new InvalidOperationException($"Copy {Barcode} is not reserved.");
        Status = CopyStatus.Available;
    }

    internal void MarkLost()
    {
        Status = CopyStatus.Lost;
        Condition = CopyCondition.Lost;
    }
}
