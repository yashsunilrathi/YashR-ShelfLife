using ShelfLife.SharedKernel;

namespace ShelfLife.Identity.Contracts;

public sealed record MemberRegisteredEvent(
    Guid EventId,
    DateTimeOffset OccurredAt,
    Guid MemberId,
    string Email,
    string FullName) : IDomainEvent;

public sealed record MemberEmailConfirmationRequestedEvent(
    Guid EventId,
    DateTimeOffset OccurredAt,
    Guid MemberId,
    string Email,
    string FullName,
    Guid Token) : IDomainEvent;
