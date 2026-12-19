using System.Security.Claims;
using System.Text.Encodings.Web;
using Bindex.Data.Store;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace Bindex.Api.Auth;

/// <summary>Used only when <c>Bindex:Auth:Mode</c> is <c>Disabled</c>: treats every request as a local administrator.</summary>
public sealed class DisabledAuthHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "BindexAuthDisabled";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var identity = new ClaimsIdentity(
            [
                new Claim(ClaimTypes.NameIdentifier, Guid.Empty.ToString()),
                new Claim(ClaimTypes.Name, "local"),
                new Claim(ClaimTypes.Role, nameof(PlatformRole.Admin)),
                new Claim(AccountService.DisplayNameClaim, "Local administrator (sign-in disabled)"),
            ],
            SchemeName);
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName)));
    }
}
