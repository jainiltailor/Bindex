using System.Security.Claims;
using Bindex.Data.Store;

namespace Bindex.Api.Auth;

/// <summary>
/// Configuration section <c>Bindex:Auth:Oidc</c>: single sign-on with an OpenID Connect identity provider
/// (Microsoft Entra ID, Keycloak, Okta and others), alongside Bindex's own accounts. Off by default.
/// </summary>
public sealed class OidcSettings
{
    public const string SectionName = "Bindex:Auth:Oidc";
    public const string SchemeName = "oidc";
    public const string AuthSourceClaim = "bindex:auth_source";
    public const string AuthSourceValue = "oidc";

    public bool Enabled { get; set; }

    /// <summary>The provider's issuer, for example <c>https://login.microsoftonline.com/{tenant}/v2.0</c>.</summary>
    public string? Authority { get; set; }

    public string? ClientId { get; set; }

    /// <summary>Set through an environment variable or secret store, never in a file.</summary>
    public string? ClientSecret { get; set; }

    /// <summary>Label of the button on the sign-in page.</summary>
    public string ButtonText { get; set; } = "Sign in with your organisation";

    public List<string> Scopes { get; set; } = ["openid", "profile", "email"];

    /// <summary>The claim whose values decide the Bindex role: <c>roles</c> (app roles) or <c>groups</c>.</summary>
    public string RoleClaim { get; set; } = "roles";

    /// <summary>Claim value → Bindex role (Admin, Mapper, Auditor, Viewer). The highest matching role wins.</summary>
    public Dictionary<string, string> RoleMappings { get; set; } = new(StringComparer.Ordinal);

    /// <summary>Role for people with no mapped claim value. Leave empty to refuse them.</summary>
    public string? DefaultRole { get; set; }

    public string CallbackPath { get; set; } = "/api/auth/oidc/callback";

    /// <summary>Only for a local test provider over plain HTTP.</summary>
    public bool RequireHttpsMetadata { get; set; } = true;

    /// <summary>Every problem that would stop sign-in from working, in plain words. Empty when the settings are usable.</summary>
    public IReadOnlyList<string> Validate()
    {
        var problems = new List<string>();
        if (!Enabled)
        {
            return problems;
        }

        if (!Uri.TryCreate(Authority, UriKind.Absolute, out var authority))
        {
            problems.Add("Authority must be the identity provider's issuer URL.");
        }
        else if (RequireHttpsMetadata && authority.Scheme != Uri.UriSchemeHttps)
        {
            problems.Add("Authority must use https:// (set RequireHttpsMetadata=false only for a local test provider).");
        }

        if (string.IsNullOrWhiteSpace(ClientId))
        {
            problems.Add("ClientId is required.");
        }

        if (string.IsNullOrWhiteSpace(ClientSecret))
        {
            problems.Add("ClientSecret is required; set it with the environment variable Bindex__Auth__Oidc__ClientSecret.");
        }

        if (string.IsNullOrWhiteSpace(RoleClaim))
        {
            problems.Add("RoleClaim is required (usually 'roles' or 'groups').");
        }

        foreach (var (value, role) in RoleMappings)
        {
            if (!Enum.TryParse<PlatformRole>(role, ignoreCase: true, out _))
            {
                problems.Add($"RoleMappings['{value}'] = '{role}' is not a role; use Admin, Mapper, Auditor or Viewer.");
            }
        }

        if (!string.IsNullOrWhiteSpace(DefaultRole) && !Enum.TryParse<PlatformRole>(DefaultRole, ignoreCase: true, out _))
        {
            problems.Add($"DefaultRole '{DefaultRole}' is not a role; use Admin, Mapper, Auditor or Viewer.");
        }

        if (RoleMappings.Count == 0 && string.IsNullOrWhiteSpace(DefaultRole))
        {
            problems.Add("Set RoleMappings or DefaultRole, otherwise nobody signing in would get a role.");
        }

        if (!CallbackPath.StartsWith('/'))
        {
            problems.Add("CallbackPath must start with '/'.");
        }

        return problems;
    }
}

/// <summary>Decides the Bindex role of someone signing in through the identity provider.</summary>
public static class OidcRoleMapper
{
    private static readonly PlatformRole[] ByPrivilege = [PlatformRole.Admin, PlatformRole.Mapper, PlatformRole.Auditor, PlatformRole.Viewer];

    /// <summary>The highest-privilege mapped role among the person's claim values, else the default role, else null (refused).</summary>
    public static PlatformRole? Map(IEnumerable<Claim> claims, OidcSettings settings)
    {
        ArgumentNullException.ThrowIfNull(claims);
        ArgumentNullException.ThrowIfNull(settings);

        var values = claims.Where(c => c.Type == settings.RoleClaim).Select(c => c.Value).ToHashSet(StringComparer.Ordinal);
        var granted = settings.RoleMappings
            .Where(m => values.Contains(m.Key))
            .Select(m => Enum.TryParse<PlatformRole>(m.Value, ignoreCase: true, out var role) ? role : (PlatformRole?)null)
            .OfType<PlatformRole>()
            .ToHashSet();

        foreach (var role in ByPrivilege)
        {
            if (granted.Contains(role))
            {
                return role;
            }
        }

        return Enum.TryParse<PlatformRole>(settings.DefaultRole, ignoreCase: true, out var fallback) ? fallback : null;
    }

    /// <summary>The cookie principal Bindex keeps for an identity-provider sign-in. No local account row is created.</summary>
    public static ClaimsPrincipal CreatePrincipal(ClaimsPrincipal external, PlatformRole role)
    {
        ArgumentNullException.ThrowIfNull(external);
        var subject = external.FindFirstValue(ClaimTypes.NameIdentifier) ?? external.FindFirstValue("sub") ?? external.FindFirstValue("oid") ?? string.Empty;
        var userName = external.FindFirstValue("preferred_username") ?? external.FindFirstValue(ClaimTypes.Email)
            ?? external.FindFirstValue("email") ?? external.FindFirstValue(ClaimTypes.Name) ?? subject;
        var displayName = external.FindFirstValue("name") ?? external.FindFirstValue(ClaimTypes.Name) ?? userName;

        var identity = new ClaimsIdentity(
            [
                new Claim(ClaimTypes.NameIdentifier, subject),
                new Claim(ClaimTypes.Name, userName),
                new Claim(ClaimTypes.Role, role.ToString()),
                new Claim(AccountService.DisplayNameClaim, displayName),
                new Claim(OidcSettings.AuthSourceClaim, OidcSettings.AuthSourceValue),
            ],
            Microsoft.AspNetCore.Authentication.Cookies.CookieAuthenticationDefaults.AuthenticationScheme);
        return new ClaimsPrincipal(identity);
    }
}
