namespace Bindex.Connectors.Rest;

/// <summary>Settings for a Microsoft Entra ID source, read through Microsoft Graph with an app registration.</summary>
/// <param name="TenantId">The directory (tenant) ID.</param>
/// <param name="ClientId">The app registration's application (client) ID.</param>
/// <param name="IncludeSignIns">Also read sign-in logs (needs AuditLog.Read.All and an Entra ID P1 or P2 licence).</param>
/// <param name="IncludeAppRoleAssignments">Read app role assignments, one request per user.</param>
/// <param name="GraphBaseUrl">Graph endpoint; change only for national clouds.</param>
/// <param name="AuthorityHost">Sign-in endpoint; change only for national clouds.</param>
public sealed record EntraIdSettings(
    string TenantId,
    string ClientId,
    bool IncludeSignIns = false,
    bool IncludeAppRoleAssignments = true,
    int MaxPages = 10_000,
    string GraphBaseUrl = EntraIdPreset.DefaultGraphBaseUrl,
    string AuthorityHost = EntraIdPreset.DefaultAuthorityHost);

/// <summary>
/// A ready-made REST source for Microsoft Entra ID: users, groups, group members, app role assignments and
/// (optionally) sign-in logs, read-only through Microsoft Graph with the client credentials grant.
/// </summary>
public static class EntraIdPreset
{
    public const string DefaultGraphBaseUrl = "https://graph.microsoft.com/v1.0/";
    public const string DefaultAuthorityHost = "https://login.microsoftonline.com/";
    private const string NextLink = "@odata.nextLink";

    /// <summary>Microsoft Graph application permissions the app registration needs.</summary>
    public static IReadOnlyList<string> RequiredPermissions(EntraIdSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var permissions = new List<string> { "User.Read.All", "GroupMember.Read.All" };
        if (settings.IncludeAppRoleAssignments)
        {
            permissions.Add("Application.Read.All");
        }

        if (settings.IncludeSignIns)
        {
            permissions.Add("AuditLog.Read.All");
        }

        return permissions;
    }

    /// <summary>The Graph collections Bindex reads, as REST objects.</summary>
    public static IReadOnlyList<RestObject> Objects(EntraIdSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var objects = new List<RestObject>
        {
            new("users",
                "users?$select=id,userPrincipalName,mail,displayName,givenName,surname,accountEnabled,department,jobTitle,onPremisesSamAccountName,onPremisesDomainName&$top=999",
                "value", ["id"], NextLink),
            new("groups",
                "groups?$select=id,displayName,mail,securityEnabled,mailEnabled,description&$top=999",
                "value", ["id"], NextLink),
            new("group_members",
                "groups/{id}/members?$select=id,userPrincipalName,displayName&$top=999",
                "value", ["parent.id", "id"], NextLink, ForEach: "groups", ParentFields: ["id", "displayName"]),
        };

        if (settings.IncludeAppRoleAssignments)
        {
            objects.Add(new RestObject("app_role_assignments",
                "users/{id}/appRoleAssignments?$top=999",
                "value", ["id"], NextLink, ForEach: "users", ParentFields: ["id", "userPrincipalName"]));
        }

        if (settings.IncludeSignIns)
        {
            objects.Add(new RestObject("sign_ins", "auditLogs/signIns?$top=500", "value", ["id"], NextLink));
        }

        return objects;
    }

    /// <summary>The token endpoint for the tenant.</summary>
    public static Uri TokenEndpoint(EntraIdSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (!Guid.TryParse(settings.TenantId, out _) && !IsDomainName(settings.TenantId))
        {
            throw new ArgumentException("tenant_id must be the directory ID (a GUID) or the tenant's domain name.", nameof(settings));
        }

        var host = settings.AuthorityHost.EndsWith('/') ? settings.AuthorityHost : settings.AuthorityHost + "/";
        return new Uri(new Uri(host), $"{Uri.EscapeDataString(settings.TenantId)}/oauth2/v2.0/token");
    }

    /// <summary>The scope that grants the app's Graph application permissions.</summary>
    public static string Scope(EntraIdSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var graph = new Uri(settings.GraphBaseUrl);
        return $"{graph.Scheme}://{graph.Authority}/.default";
    }

    /// <summary>A REST connector for the tenant, authenticated with the app registration's client secret.</summary>
    public static RestConnector Create(EntraIdSettings settings, string clientSecret, HttpClient http, TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var token = new ClientCredentialsToken(TokenEndpoint(settings), settings.ClientId, clientSecret, Scope(settings), http, time);
        var options = new RestConnectorOptions(new Uri(settings.GraphBaseUrl), Objects(settings), MaxPages: settings.MaxPages, TokenProvider: token.GetAsync);
        return new RestConnector(options, http);
    }

    private static bool IsDomainName(string value) =>
        value.Length is > 3 and < 254 && value.Contains('.', StringComparison.Ordinal) && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-');
}
