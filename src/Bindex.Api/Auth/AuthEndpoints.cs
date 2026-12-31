using System.Security.Claims;
using Bindex.Data;
using Bindex.Data.Store;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Bindex.Api.Auth;

public sealed record AuthStatusDto(bool SetupRequired, string Mode, bool SingleSignOn = false, string? SingleSignOnText = null);

public sealed record MeDto(Guid Id, string UserName, string DisplayName, string Role, bool AuthDisabled);

public sealed record SignInRequest(string UserName, string Password);

public sealed record SetupRequest(string UserName, string DisplayName, string Password);

public sealed record PlatformUserDto(
    Guid Id, string UserName, string DisplayName, PlatformRole Role, bool IsDisabled, bool IsLocked, DateTimeOffset CreatedAt, DateTimeOffset? LastSignInAt)
{
    public static PlatformUserDto Of(PlatformUser u, DateTimeOffset now) =>
        new(u.Id, u.UserName, u.DisplayName, u.Role, u.IsDisabled, u.LockedUntil > now, u.CreatedAt, u.LastSignInAt);
}

public sealed record CreateUserRequest(string UserName, string DisplayName, string Password, PlatformRole Role);

public sealed record UpdateUserRequest(PlatformRole? Role, bool? IsDisabled, string? DisplayName);

public sealed record PasswordRequest(string Password);

/// <summary>Sign-in, first-run setup, the current user, and account management for administrators.</summary>
public static class AuthEndpoints
{
    public static RouteGroupBuilder MapAuthEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        var auth = api.MapGroup("/auth").WithTags("Auth");

        auth.MapGet("/status", async (AccountService accounts, IOptions<AuthSettings> settings, IOptions<OidcSettings> oidc, CancellationToken ct) =>
            settings.Value.IsDisabled
                ? Results.Ok(new AuthStatusDto(false, "Disabled"))
                : Results.Ok(new AuthStatusDto(await accounts.SetupRequiredAsync(ct), "Local", oidc.Value.Enabled, oidc.Value.Enabled ? oidc.Value.ButtonText : null)))
            .AllowAnonymous()
            .WithName("GetAuthStatus");

        auth.MapPost("/setup", async (SetupRequest request, AccountService accounts, IOptions<AuthSettings> settings, HttpContext http, CancellationToken ct) =>
        {
            if (settings.Value.IsDisabled)
            {
                return Results.Problem("Sign-in is disabled on this server.", statusCode: StatusCodes.Status409Conflict);
            }

            var result = await accounts.SetupAsync(request.UserName, request.DisplayName, request.Password, ct);
            if (!result.Succeeded)
            {
                return Results.Problem(result.Error, statusCode: result.Error == "Setup has already been completed." ? StatusCodes.Status409Conflict : StatusCodes.Status400BadRequest);
            }

            await http.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, AccountService.CreatePrincipal(result.User!));
            return Results.Ok(Me(result.User!));
        }).AllowAnonymous().RequireRateLimiting(Security.Hardening.SignInPolicy).WithName("CompleteSetup");

        auth.MapPost("/login", async (SignInRequest request, AccountService accounts, IOptions<AuthSettings> settings, HttpContext http, CancellationToken ct) =>
        {
            if (settings.Value.IsDisabled)
            {
                return Results.Problem("Sign-in is disabled on this server.", statusCode: StatusCodes.Status409Conflict);
            }

            var result = await accounts.SignInAsync(request.UserName, request.Password, ct);
            if (!result.Succeeded)
            {
                return Results.Problem(result.Error, statusCode: StatusCodes.Status401Unauthorized);
            }

            await http.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, AccountService.CreatePrincipal(result.User!));
            return Results.Ok(Me(result.User!));
        }).AllowAnonymous().RequireRateLimiting(Security.Hardening.SignInPolicy).WithName("SignIn");

        auth.MapGet("/oidc/login", (string? returnUrl, IOptions<AuthSettings> settings, IOptions<OidcSettings> oidc) =>
        {
            if (settings.Value.IsDisabled || !oidc.Value.Enabled)
            {
                return Results.NotFound();
            }

            // Only local paths: never send someone to another site after sign-in.
            var target = returnUrl is { Length: > 0 } && returnUrl.StartsWith('/') && !returnUrl.StartsWith("//", StringComparison.Ordinal) && !returnUrl.Contains('\\', StringComparison.Ordinal)
                ? returnUrl
                : "/";
            return Results.Challenge(new AuthenticationProperties { RedirectUri = target }, [OidcSettings.SchemeName]);
        }).AllowAnonymous().RequireRateLimiting(Security.Hardening.SignInPolicy).WithName("SignInWithIdentityProvider");

        auth.MapPost("/logout", async (HttpContext http, IOptions<AuthSettings> settings) =>
        {
            if (!settings.Value.IsDisabled)
            {
                await http.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            }

            return Results.NoContent();
        }).AllowAnonymous().WithName("SignOut");

        auth.MapGet("/me", (ClaimsPrincipal user, IOptions<AuthSettings> settings) => Results.Ok(new MeDto(
                Guid.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : Guid.Empty,
                user.Identity?.Name ?? string.Empty,
                user.FindFirstValue(AccountService.DisplayNameClaim) ?? string.Empty,
                user.FindFirstValue(ClaimTypes.Role) ?? string.Empty,
                settings.Value.IsDisabled)))
            .RequireAuthorization(BindexPolicies.Read)
            .WithName("GetCurrentUser");

        var users = api.MapGroup("/users").WithTags("Accounts").RequireAuthorization(BindexPolicies.Admin);

        users.MapGet("/", async (BindexDbContext db, TimeProvider time, CancellationToken ct) =>
        {
            var now = time.GetUtcNow();
            var list = await db.PlatformUsers.AsNoTracking().OrderBy(u => u.NormalizedUserName).ToListAsync(ct);
            return Results.Ok(list.Select(u => PlatformUserDto.Of(u, now)));
        }).WithName("ListAccounts");

        users.MapPost("/", async (CreateUserRequest request, AccountService accounts, TimeProvider time, CancellationToken ct) =>
        {
            var result = await accounts.CreateAsync(request.UserName, request.DisplayName, request.Password, request.Role, ct);
            return result.Succeeded
                ? Results.Created($"/api/users/{result.User!.Id}", PlatformUserDto.Of(result.User, time.GetUtcNow()))
                : Results.Problem(result.Error, statusCode: StatusCodes.Status400BadRequest);
        }).WithName("CreateAccount");

        users.MapPatch("/{id:guid}", async (Guid id, UpdateUserRequest request, AccountService accounts, TimeProvider time, CancellationToken ct) =>
            Outcome(await accounts.UpdateAsync(id, request.Role, request.IsDisabled, request.DisplayName, ct), time))
            .WithName("UpdateAccount");

        users.MapPost("/{id:guid}/password", async (Guid id, PasswordRequest request, AccountService accounts, TimeProvider time, CancellationToken ct) =>
            Outcome(await accounts.SetPasswordAsync(id, request.Password, ct), time))
            .WithName("SetAccountPassword");

        return api;
    }

    private static IResult Outcome(AccountResult result, TimeProvider time) =>
        result.Succeeded
            ? Results.Ok(PlatformUserDto.Of(result.User!, time.GetUtcNow()))
            : Results.Problem(result.Error, statusCode: result.Error == "Account not found." ? StatusCodes.Status404NotFound : StatusCodes.Status400BadRequest);

    private static MeDto Me(PlatformUser user) => new(user.Id, user.UserName, user.DisplayName, user.Role.ToString(), false);
}
