using Microsoft.EntityFrameworkCore;
using ShelfLife.Identity.Contracts;
using ShelfLife.Identity.Domain;
using ShelfLife.Infrastructure.Outbox;
using ShelfLife.Infrastructure.Persistence;
using ShelfLife.SharedKernel;
using System.Text.Json;

namespace ShelfLife.Identity.Infrastructure;

public sealed class IdentityDbContext : ShelfLifeDbContext
{
    public IdentityDbContext(DbContextOptions<IdentityDbContext> options) : base(options) { }

    public DbSet<Member> Members => Set<Member>();

    public override async Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        WriteOutboxMessages();
        return await base.SaveChangesAsync(cancellationToken);
    }

    // Translate Member domain events into outbox rows so they publish through the same
    // outbox → notification pipeline the other modules use.
    private void WriteOutboxMessages()
    {
        var members = ChangeTracker.Entries<Member>()
            .Select(e => e.Entity)
            .Where(m => m.DomainEvents.Any())
            .ToList();

        foreach (var member in members)
        {
            foreach (var @event in member.DomainEvents)
            {
                var msg = ToOutboxMessage(@event);
                if (msg is not null)
                    OutboxMessages.Add(msg);
            }
            member.ClearDomainEvents();
        }
    }

    private static OutboxMessage? ToOutboxMessage(IDomainEvent @event) => @event switch
    {
        MemberEmailConfirmationRequestedDomainEvent e => Wrap(
            "shelflife.identity.email-confirmation-requested", nameof(MemberEmailConfirmationRequestedEvent),
            new MemberEmailConfirmationRequestedEvent(
                e.EventId, e.OccurredAt, e.MemberId, e.Email, e.FullName, e.Token)),

        _ => null
    };

    private static OutboxMessage Wrap<T>(string topicName, string type, T payload) where T : class
        => new() { TopicName = topicName, Type = type, Payload = JsonSerializer.Serialize(payload) };

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.Entity<Member>(b =>
        {
            b.ToTable("Members", "identity");
            b.HasKey(x => x.Id);
            b.Property(x => x.Email).HasMaxLength(256).IsRequired();
            b.HasIndex(x => x.Email).IsUnique();
            b.Property(x => x.FullName).HasMaxLength(200).IsRequired();
            b.Property(x => x.PasswordHash).IsRequired();
            b.Property(x => x.Role).HasConversion<string>().HasMaxLength(50);
        });
    }
}
