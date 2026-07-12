using FluentAssertions;
using ShelfLife.Lending.Domain;
using Xunit;

namespace ShelfLife.Lending.Domain.Tests;

public sealed class LoanTests
{
    private static Loan CreateLoan() =>
        Loan.Create(
            Guid.NewGuid(),
            memberId: Guid.NewGuid(),
            bookTitleId: Guid.NewGuid(),
            copyId: Guid.NewGuid(),
            LoanPeriod.Create(DateTimeOffset.UtcNow));

    [Fact]
    public void Create_RaisesLoanCreatedDomainEvent()
    {
        var loan = CreateLoan();
        loan.DomainEvents.Should().ContainSingle(e => e is LoanCreatedDomainEvent);
    }

    [Fact]
    public void Return_SetsStatusToReturned()
    {
        var loan = CreateLoan();
        loan.Return();
        loan.Status.Should().Be(LoanStatus.Returned);
    }

    [Fact]
    public void Return_RaisesLoanReturnedDomainEvent()
    {
        var loan = CreateLoan();
        loan.Return();
        loan.DomainEvents.Should().Contain(e => e is LoanReturnedDomainEvent);
    }

    [Fact]
    public void Return_WhenAlreadyReturned_Throws()
    {
        var loan = CreateLoan();
        loan.Return();
        var act = () => loan.Return();
        act.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void PlaceHold_AddsHoldToCollection()
    {
        var loan = CreateLoan();
        loan.PlaceHold(Guid.NewGuid(), Guid.NewGuid());
        loan.Holds.Should().HaveCount(1);
    }

    [Fact]
    public void PlaceHold_DuplicateMember_Throws()
    {
        var loan = CreateLoan();
        var memberId = Guid.NewGuid();
        loan.PlaceHold(Guid.NewGuid(), memberId);
        var act = () => loan.PlaceHold(Guid.NewGuid(), memberId);
        act.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void Return_DoesNotPromoteHoldsItself_PromotionIsOrchestratedExternally()
    {
        // Promotion is now title-level (ProcessHoldQueueHandler), so Return() alone must
        // leave the hold Pending and raise no HoldReadyDomainEvent.
        var loan = CreateLoan();
        loan.PlaceHold(Guid.NewGuid(), Guid.NewGuid());
        loan.Return();
        loan.DomainEvents.Should().NotContain(e => e is HoldReadyDomainEvent);
        loan.Holds.Single().Status.Should().Be(HoldStatus.Pending);
    }

    [Fact]
    public void CompleteReadyHold_MarksMembersReadyHoldFulfilled()
    {
        var loan = CreateLoan();
        var memberId = Guid.NewGuid();
        loan.PlaceHold(Guid.NewGuid(), memberId);
        loan.PromoteNextHold(); // → Ready

        var completed = loan.CompleteReadyHold(memberId);

        completed.Should().NotBeNull();
        completed!.Status.Should().Be(HoldStatus.Fulfilled);
    }

    [Fact]
    public void CompleteReadyHold_WhenMemberHasNoReadyHold_ReturnsNull()
    {
        var loan = CreateLoan();
        loan.PlaceHold(Guid.NewGuid(), Guid.NewGuid()); // pending, different member
        loan.CompleteReadyHold(Guid.NewGuid()).Should().BeNull();
    }

    [Fact]
    public void ExpireDueReadyHolds_ExpiresReadyHoldsPastTheWindow()
    {
        var loan = CreateLoan();
        loan.PlaceHold(Guid.NewGuid(), Guid.NewGuid());
        loan.PromoteNextHold(); // Ready, ExpiresAt = now + 3 days

        var expired = loan.ExpireDueReadyHolds(DateTimeOffset.UtcNow.AddDays(10));

        expired.Should().HaveCount(1);
        expired[0].Status.Should().Be(HoldStatus.Expired);
    }

    [Fact]
    public void ExpireDueReadyHolds_DoesNotExpireBeforeWindowCloses()
    {
        var loan = CreateLoan();
        loan.PlaceHold(Guid.NewGuid(), Guid.NewGuid());
        loan.PromoteNextHold();

        var expired = loan.ExpireDueReadyHolds(DateTimeOffset.UtcNow); // window is now + 3 days

        expired.Should().BeEmpty();
        loan.Holds.Single().Status.Should().Be(HoldStatus.Ready);
    }

    [Fact]
    public void ExpireDueReadyHolds_IgnoresPendingHolds()
    {
        var loan = CreateLoan();
        loan.PlaceHold(Guid.NewGuid(), Guid.NewGuid()); // stays pending

        var expired = loan.ExpireDueReadyHolds(DateTimeOffset.UtcNow.AddDays(10));

        expired.Should().BeEmpty();
        loan.Holds.Single().Status.Should().Be(HoldStatus.Pending);
    }

    [Fact]
    public void PromoteNextHold_WithPendingHold_MarksItReadyAndRaisesEvent()
    {
        var loan = CreateLoan();
        var hold = loan.PlaceHold(Guid.NewGuid(), Guid.NewGuid());

        var promoted = loan.PromoteNextHold();

        promoted.Should().BeSameAs(hold);
        hold.Status.Should().Be(HoldStatus.Ready);
        hold.ReadyAt.Should().NotBeNull();
        hold.ExpiresAt.Should().NotBeNull();
        loan.DomainEvents.Should().Contain(e => e is HoldReadyDomainEvent);
    }

    [Fact]
    public void PromoteNextHold_WithNoPendingHold_ReturnsNullAndRaisesNoEvent()
    {
        var loan = CreateLoan();

        var promoted = loan.PromoteNextHold();

        promoted.Should().BeNull();
        loan.DomainEvents.Should().NotContain(e => e is HoldReadyDomainEvent);
    }

    [Fact]
    public void PromoteNextHold_DoesNotChangeLoanStatus()
    {
        // Promotion triggered by added inventory must leave an active loan active —
        // unlike Return(), it does not end the borrower's loan.
        var loan = CreateLoan();
        loan.PlaceHold(Guid.NewGuid(), Guid.NewGuid());

        loan.PromoteNextHold();

        loan.Status.Should().Be(LoanStatus.Active);
    }

    [Fact]
    public void PromoteNextHold_PromotesOnlyOneHoldPerCall()
    {
        var loan = CreateLoan();
        loan.PlaceHold(Guid.NewGuid(), Guid.NewGuid());
        loan.PlaceHold(Guid.NewGuid(), Guid.NewGuid());

        loan.PromoteNextHold();

        loan.Holds.Count(h => h.Status == HoldStatus.Ready).Should().Be(1);
        loan.Holds.Count(h => h.Status == HoldStatus.Pending).Should().Be(1);
    }

    [Fact]
    public void LoanPeriod_IsOverdue_WhenPastDueDate()
    {
        var period = LoanPeriod.Create(DateTimeOffset.UtcNow.AddDays(-20));
        period.IsOverdue(DateTimeOffset.UtcNow).Should().BeTrue();
    }
}
