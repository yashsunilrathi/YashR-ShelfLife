using ShelfLife.SharedKernel;

namespace ShelfLife.Identity.Domain;

public enum MemberRole { Member, Librarian, Admin }

public sealed class Member : AggregateRoot<Guid>
{
    public string Email { get; private set; } = string.Empty;
    public string FullName { get; private set; } = string.Empty;
    public string PasswordHash { get; private set; } = string.Empty;
    public MemberRole Role { get; private set; } = MemberRole.Member;
    public DateTimeOffset RegisteredAt { get; private set; }
    public bool IsBlocked { get; private set; }
    public bool EmailConfirmed { get; private set; }
    public Guid? ConfirmationToken { get; private set; }
    public DateTimeOffset? ConfirmationTokenExpiresAt { get; private set; }

    private Member() { }

    public static Member Register(Guid id, string email, string fullName, string passwordHash)
    {
        var member = new Member
        {
            Id = id,
            Email = email,
            FullName = fullName,
            PasswordHash = passwordHash,
            RegisteredAt = DateTimeOffset.UtcNow
        };
        member.Raise(new MemberRegisteredDomainEvent(Guid.NewGuid(), DateTimeOffset.UtcNow, id, email, fullName));
        return member;
    }

    public void AssignRole(MemberRole role) => Role = role;

    public void Block() => IsBlocked = true;

    public void Unblock() => IsBlocked = false;

    /// <summary>
    /// Issues a fresh, time-limited email-confirmation token and raises the confirmation-requested
    /// event, which flows through the outbox → notification pipeline so the member is emailed a
    /// confirmation link.
    /// </summary>
    public void RequestEmailConfirmation(TimeSpan validity)
    {
        ConfirmationToken = Guid.NewGuid();
        ConfirmationTokenExpiresAt = DateTimeOffset.UtcNow.Add(validity);
        Raise(new MemberEmailConfirmationRequestedDomainEvent(
            Guid.NewGuid(), DateTimeOffset.UtcNow, Id, Email, FullName, ConfirmationToken.Value));
    }

    /// <summary>Marks the email confirmed and clears the one-time token.</summary>
    public void ConfirmEmail()
    {
        EmailConfirmed = true;
        ConfirmationToken = null;
        ConfirmationTokenExpiresAt = null;
    }

    /// <summary>True when <paramref name="token"/> matches an outstanding, unexpired confirmation token.</summary>
    public bool IsConfirmationTokenValid(Guid token, DateTimeOffset now) =>
        !EmailConfirmed
        && ConfirmationToken == token
        && ConfirmationTokenExpiresAt is { } expiry && expiry > now;
}

public sealed record MemberRegisteredDomainEvent(
    Guid EventId,
    DateTimeOffset OccurredAt,
    Guid MemberId,
    string Email,
    string FullName) : IDomainEvent;

public sealed record MemberEmailConfirmationRequestedDomainEvent(
    Guid EventId,
    DateTimeOffset OccurredAt,
    Guid MemberId,
    string Email,
    string FullName,
    Guid Token) : IDomainEvent;
