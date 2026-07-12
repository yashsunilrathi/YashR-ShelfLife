using Microsoft.Extensions.Configuration;
using System.Net.Mail;
using ShelfLife.Identity.Domain;
using ShelfLife.SharedKernel;

namespace ShelfLife.Identity.Application;

// ── Register ──────────────────────────────────────────────────────────────────

public sealed record RegisterMemberCommand(string Email, string FullName, string Password);

public sealed class RegisterMemberHandler
{
    private readonly IMemberRepository _members;
    private readonly IPasswordHasher _hasher;
    private readonly IUnitOfWork _uow;

    public RegisterMemberHandler(IMemberRepository members, IPasswordHasher hasher, IUnitOfWork uow)
    {
        _members = members;
        _hasher = hasher;
        _uow = uow;
    }

    public async Task<Result<Guid>> HandleAsync(RegisterMemberCommand cmd, CancellationToken ct = default)
    {
        if (cmd.FullName is null || cmd.FullName.Trim().Length < 2)
            return Result.Failure<Guid>("Name must be at least 2 characters.");

        if (!MailAddress.TryCreate(cmd.Email, out var parsed) || parsed.Address != cmd.Email)
            return Result.Failure<Guid>("A valid email address is required.");

        if (cmd.Password is null || cmd.Password.Length < 8)
            return Result.Failure<Guid>("Password must be at least 8 characters.");

        var existing = await _members.FindByEmailAsync(cmd.Email, ct);
        if (existing is not null)
            return Result.Failure<Guid>("Email already registered.");

        var hash = _hasher.Hash(cmd.Password);
        var member = Member.Register(Guid.NewGuid(), cmd.Email, cmd.FullName, hash);
        member.RequestEmailConfirmation(TimeSpan.FromHours(48)); // raises the confirmation-email event → outbox
        await _members.AddAsync(member, ct);
        await _uow.SaveChangesAsync(ct);
        return Result.Success(member.Id);
    }
}

// ── Login ─────────────────────────────────────────────────────────────────────

public sealed record LoginCommand(string Email, string Password);
public sealed record LoginResult(string Token, Guid MemberId);

public sealed class LoginHandler
{
    private readonly IMemberRepository _members;
    private readonly IPasswordHasher _hasher;
    private readonly IJwtService _jwt;
    private readonly IConfiguration _config;

    public LoginHandler(IMemberRepository members, IPasswordHasher hasher, IJwtService jwt, IConfiguration config)
    {
        _members = members;
        _hasher = hasher;
        _jwt = jwt;
        _config = config;
    }

    public async Task<Result<LoginResult>> HandleAsync(LoginCommand cmd, CancellationToken ct = default)
    {
        var member = await _members.FindByEmailAsync(cmd.Email, ct);
        if (member is null || !_hasher.Verify(cmd.Password, member.PasswordHash))
            return Result.Failure<LoginResult>("Invalid credentials.");

        if (member.IsBlocked)
            return Result.Failure<LoginResult>("Account is blocked.");

        // Optional email-confirmation gate — OFF by default so the app runs without SMTP.
        // Set Identity:RequireEmailConfirmation=true (with SMTP configured) to enforce it.
        if (_config.GetValue("Identity:RequireEmailConfirmation", false) && !member.EmailConfirmed)
            return Result.Failure<LoginResult>("Please confirm your email address before signing in.");

        var token = _jwt.GenerateToken(member);
        return Result.Success(new LoginResult(token, member.Id));
    }
}

// ── Confirm Email ─────────────────────────────────────────────────────────────

public sealed record ConfirmEmailCommand(Guid Token);

public sealed class ConfirmEmailHandler
{
    private readonly IMemberRepository _members;
    private readonly IUnitOfWork _uow;

    public ConfirmEmailHandler(IMemberRepository members, IUnitOfWork uow)
    {
        _members = members;
        _uow = uow;
    }

    public async Task<Result> HandleAsync(ConfirmEmailCommand cmd, CancellationToken ct = default)
    {
        var member = await _members.FindByConfirmationTokenAsync(cmd.Token, ct);
        if (member is null || !member.IsConfirmationTokenValid(cmd.Token, DateTimeOffset.UtcNow))
            return Result.Failure("This confirmation link is invalid or has expired.");

        member.ConfirmEmail();
        await _uow.SaveChangesAsync(ct);
        return Result.Success();
    }
}
