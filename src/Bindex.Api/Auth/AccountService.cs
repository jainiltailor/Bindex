using System.Security.Claims;
using System.Text.RegularExpressions;
using Bindex.Data;
using Bindex.Data.Store;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Bindex.Api.Auth;

/// <summary>The outcome of an account operation. <see cref="Error"/> is safe to show to the caller.</summary>
public sealed record AccountResult(bool Succeeded, string? Error = null, PlatformUser? User = null)
{
    public static AccountResult Fail(string error) => new(false, error);

    public static AccountResult Ok(PlatformUser user) => new(true, null, user);
}

/// <summary>Bindex's own accounts: creating them, checking passwords, locking after failures and building sign-in claims.</summary>
public sealed partial class AccountService(
    BindexDbContext db,
    IPasswordHasher<PlatformUser> hasher,
    IOptions<AuthSettings> settings,
    TimeProvider time,
    ILogger<AccountService> logger)
{
    public const string DisplayNameClaim = "bindex:display_name";
    public const string SecurityStampClaim = "bindex:security_stamp";
    public const int MinPasswordLength = 12;

    /// <summary>Same message for every failed sign-in, so it never reveals whether an account exists.</summary>
    public const string SignInFailed = "Incorrect user name or password, or the account is locked or disabled.";

    private const long SetupLockId = 7_426_002;

    public async Task<bool> SetupRequiredAsync(CancellationToken ct) => !await db.PlatformUsers.AnyAsync(ct);

    /// <summary>Creates the first administrator. Fails once any account exists, even under concurrent calls.</summary>
    public async Task<AccountResult> SetupAsync(string userName, string displayName, string password, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlRawAsync($"SELECT pg_advisory_xact_lock({SetupLockId})", ct);
        if (await db.PlatformUsers.AnyAsync(ct))
        {
            return AccountResult.Fail("Setup has already been completed.");
        }

        var result = await CreateAsync(userName, displayName, password, PlatformRole.Admin, ct);
        if (result.Succeeded)
        {
            await transaction.CommitAsync(ct);
        }

        return result;
    }

    public async Task<AccountResult> CreateAsync(string userName, string displayName, string password, PlatformRole role, CancellationToken ct)
    {
        var problem = ValidateUserName(userName) ?? ValidatePassword(password) ?? ValidateDisplayName(displayName) ?? ValidateRole(role);
        if (problem is not null)
        {
            return AccountResult.Fail(problem);
        }

        var normalized = Normalize(userName);
        if (await db.PlatformUsers.AnyAsync(u => u.NormalizedUserName == normalized, ct))
        {
            return AccountResult.Fail("That user name is already taken.");
        }

        var user = new PlatformUser
        {
            Id = Guid.CreateVersion7(),
            UserName = userName.Trim(),
            NormalizedUserName = normalized,
            DisplayName = displayName.Trim(),
            PasswordHash = string.Empty,
            Role = role,
            SecurityStamp = Guid.NewGuid(),
            CreatedAt = time.GetUtcNow(),
        };
        user.PasswordHash = hasher.HashPassword(user, password);
        db.PlatformUsers.Add(user);
        await db.SaveChangesAsync(ct);
        LogAccountCreated(logger, user.UserName, role);
        return AccountResult.Ok(user);
    }

    /// <summary>Checks a password, counting failures and locking the account after too many in a row.</summary>
    public async Task<AccountResult> SignInAsync(string userName, string password, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var normalized = Normalize(userName ?? string.Empty);
        var user = await db.PlatformUsers.SingleOrDefaultAsync(u => u.NormalizedUserName == normalized, ct);
        if (user is null)
        {
            // Hash anyway so a missing account takes as long as a wrong password.
            hasher.HashPassword(new PlatformUser { UserName = "x", NormalizedUserName = "x", DisplayName = "x", PasswordHash = "x" }, password ?? string.Empty);
            LogSignInFailed(logger, normalized, "unknown account");
            return AccountResult.Fail(SignInFailed);
        }

        if (user.IsDisabled || user.LockedUntil > now)
        {
            LogSignInFailed(logger, user.UserName, user.IsDisabled ? "disabled" : "locked");
            return AccountResult.Fail(SignInFailed);
        }

        var verdict = hasher.VerifyHashedPassword(user, user.PasswordHash, password ?? string.Empty);
        if (verdict == PasswordVerificationResult.Failed)
        {
            user.FailedSignIns++;
            if (user.FailedSignIns >= settings.Value.MaxFailedSignIns)
            {
                user.LockedUntil = now.AddMinutes(settings.Value.LockoutMinutes);
                user.FailedSignIns = 0;
                LogLockedOut(logger, user.UserName, settings.Value.LockoutMinutes);
            }

            await db.SaveChangesAsync(ct);
            LogSignInFailed(logger, user.UserName, "wrong password");
            return AccountResult.Fail(SignInFailed);
        }

        if (verdict == PasswordVerificationResult.SuccessRehashNeeded)
        {
            user.PasswordHash = hasher.HashPassword(user, password!);
        }

        user.FailedSignIns = 0;
        user.LockedUntil = null;
        user.LastSignInAt = now;
        await db.SaveChangesAsync(ct);
        return AccountResult.Ok(user);
    }

    /// <summary>Changes role, status or display name. Refuses to leave the system without an active administrator.</summary>
    public async Task<AccountResult> UpdateAsync(Guid id, PlatformRole? role, bool? disabled, string? displayName, CancellationToken ct)
    {
        var user = await db.PlatformUsers.SingleOrDefaultAsync(u => u.Id == id, ct);
        if (user is null)
        {
            return AccountResult.Fail("Account not found.");
        }

        if (role is { } r && ValidateRole(r) is { } roleProblem)
        {
            return AccountResult.Fail(roleProblem);
        }

        if (displayName is not null && ValidateDisplayName(displayName) is { } nameProblem)
        {
            return AccountResult.Fail(nameProblem);
        }

        var losesAdmin = user.Role == PlatformRole.Admin && !user.IsDisabled
            && ((role is { } newRole && newRole != PlatformRole.Admin) || disabled == true);
        if (losesAdmin && !await db.PlatformUsers.AnyAsync(u => u.Id != id && u.Role == PlatformRole.Admin && !u.IsDisabled, ct))
        {
            return AccountResult.Fail("This is the last active administrator. Make another account an administrator first.");
        }

        var changesAccess = (role is not null && role != user.Role) || (disabled is not null && disabled != user.IsDisabled);
        user.Role = role ?? user.Role;
        user.IsDisabled = disabled ?? user.IsDisabled;
        user.DisplayName = displayName?.Trim() ?? user.DisplayName;
        if (changesAccess)
        {
            user.SecurityStamp = Guid.NewGuid();
        }

        await db.SaveChangesAsync(ct);
        return AccountResult.Ok(user);
    }

    /// <summary>Sets a new password, clears any lock and signs the account out everywhere.</summary>
    public async Task<AccountResult> SetPasswordAsync(Guid id, string password, CancellationToken ct)
    {
        if (ValidatePassword(password) is { } problem)
        {
            return AccountResult.Fail(problem);
        }

        var user = await db.PlatformUsers.SingleOrDefaultAsync(u => u.Id == id, ct);
        if (user is null)
        {
            return AccountResult.Fail("Account not found.");
        }

        user.PasswordHash = hasher.HashPassword(user, password);
        user.SecurityStamp = Guid.NewGuid();
        user.FailedSignIns = 0;
        user.LockedUntil = null;
        await db.SaveChangesAsync(ct);
        return AccountResult.Ok(user);
    }

    /// <summary>Creates the configured bootstrap administrator when no account exists yet.</summary>
    public async Task EnsureBootstrapAdminAsync(CancellationToken ct)
    {
        var configured = settings.Value;
        if (string.IsNullOrWhiteSpace(configured.BootstrapAdminUserName) || string.IsNullOrEmpty(configured.BootstrapAdminPassword))
        {
            return;
        }

        var result = await SetupAsync(configured.BootstrapAdminUserName, configured.BootstrapAdminUserName, configured.BootstrapAdminPassword, ct);
        if (!result.Succeeded && result.Error != "Setup has already been completed.")
        {
            throw new InvalidOperationException($"Bootstrap administrator could not be created: {result.Error}");
        }
    }

    /// <summary>True while the account still exists, is enabled and its security stamp matches the cookie's.</summary>
    public async Task<bool> IsStillValidAsync(ClaimsPrincipal principal, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(principal);
        if (!Guid.TryParse(principal.FindFirstValue(ClaimTypes.NameIdentifier), out var id)
            || !Guid.TryParse(principal.FindFirstValue(SecurityStampClaim), out var stamp))
        {
            return false;
        }

        return await db.PlatformUsers.AnyAsync(u => u.Id == id && !u.IsDisabled && u.SecurityStamp == stamp, ct);
    }

    public static ClaimsPrincipal CreatePrincipal(PlatformUser user)
    {
        ArgumentNullException.ThrowIfNull(user);
        var identity = new ClaimsIdentity(
            [
                new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()),
                new Claim(ClaimTypes.Name, user.UserName),
                new Claim(ClaimTypes.Role, user.Role.ToString()),
                new Claim(DisplayNameClaim, user.DisplayName),
                new Claim(SecurityStampClaim, user.SecurityStamp.ToString()),
            ],
            CookieAuthenticationDefaults.AuthenticationScheme);
        return new ClaimsPrincipal(identity);
    }

    public static string? ValidatePassword(string? password) =>
        string.IsNullOrEmpty(password) || password.Length < MinPasswordLength
            ? $"Passwords need at least {MinPasswordLength} characters."
            : password.Length > 256 ? "Passwords can have at most 256 characters." : null;

    public static string? ValidateUserName(string? userName) =>
        userName is not null && UserNamePattern().IsMatch(userName.Trim())
            ? null
            : "User names are 3 to 100 characters: letters, digits, dot, dash, underscore or @.";

    private static string? ValidateDisplayName(string? displayName) =>
        string.IsNullOrWhiteSpace(displayName) || displayName.Trim().Length > 200 ? "Display names are 1 to 200 characters." : null;

    private static string? ValidateRole(PlatformRole role) =>
        Enum.IsDefined(role) ? null : "Unknown role.";

    private static string Normalize(string userName) => userName.Trim().ToLowerInvariant();

    [GeneratedRegex(@"^[A-Za-z0-9._@-]{3,100}$")]
    private static partial Regex UserNamePattern();

    [LoggerMessage(Level = LogLevel.Information, Message = "Account {UserName} created with role {Role}")]
    private static partial void LogAccountCreated(ILogger logger, string userName, PlatformRole role);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Sign-in failed for {UserName}: {Reason}")]
    private static partial void LogSignInFailed(ILogger logger, string userName, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Account {UserName} locked for {Minutes} minutes after repeated failed sign-ins")]
    private static partial void LogLockedOut(ILogger logger, string userName, int minutes);
}
