using System.Net;
using System.Text;
using Bindex.Connectors.Rest;

namespace Bindex.Connectors.Tests.Rest;

public class EntraIdPresetTests
{
    private const string Tenant = "11111111-2222-3333-4444-555555555555";
    private const string Secret = "very-secret-value";

    private static readonly EntraIdSettings Settings = new(Tenant, "app-client-id");

    [Fact]
    public async Task ReadsUsersGroupsMembersAndAppRoleAssignmentsThroughGraph()
    {
        var graph = FakeGraph.Standard();
        var connector = EntraIdPreset.Create(Settings, Secret, new HttpClient(graph));

        var users = await Read(connector, "users");
        var groups = await Read(connector, "groups");
        var members = await Read(connector, "group_members");
        var assignments = await Read(connector, "app_role_assignments");

        Assert.Equal(["u1", "u2"], users.Select(r => (string)r.Key["id"]!));
        Assert.Equal("ann@contoso.example", users[0].Values["userPrincipalName"]);
        Assert.Single(groups);
        Assert.Equal(2, members.Count);
        Assert.All(members, m => Assert.Equal("Camera Admins", m.Values["parent.displayName"]));
        Assert.Equal("g1", members[0].Key["parent.id"]);
        Assert.Equal("Camera Console", Assert.Single(assignments).Values["resourceDisplayName"]);
        Assert.Equal("ann@contoso.example", assignments[0].Values["parent.userPrincipalName"]);
    }

    [Fact]
    public async Task GetsOneTokenWithClientCredentialsAndSendsOnlyTheTokenToGraph()
    {
        var graph = FakeGraph.Standard();
        var connector = EntraIdPreset.Create(Settings, Secret, new HttpClient(graph));

        await Read(connector, "users");
        await Read(connector, "groups");

        var tokenRequest = Assert.Single(graph.TokenRequests);
        Assert.Equal($"https://login.microsoftonline.com/{Tenant}/oauth2/v2.0/token", tokenRequest.Url);
        Assert.Contains("grant_type=client_credentials", tokenRequest.Body, StringComparison.Ordinal);
        Assert.Contains("scope=https%3A%2F%2Fgraph.microsoft.com%2F.default", tokenRequest.Body, StringComparison.Ordinal);
        Assert.All(graph.GraphRequests, r =>
        {
            Assert.Equal("graph.microsoft.com", r.RequestUri!.Host);
            Assert.Equal("Bearer access-1", r.Headers.Authorization?.ToString());
            Assert.DoesNotContain(Secret, r.RequestUri.ToString(), StringComparison.Ordinal);
        });
    }

    [Fact]
    public async Task RenewsTheTokenWhenItIsAboutToExpire()
    {
        var graph = FakeGraph.Standard();
        var clock = new ManualClock(DateTimeOffset.Parse("2026-12-21T10:00:00Z", System.Globalization.CultureInfo.InvariantCulture));
        var connector = EntraIdPreset.Create(Settings, Secret, new HttpClient(graph), clock);

        await Read(connector, "groups");
        clock.Advance(TimeSpan.FromMinutes(30));
        await Read(connector, "groups");
        clock.Advance(TimeSpan.FromMinutes(30));
        await Read(connector, "groups");

        Assert.Equal(2, graph.TokenRequests.Count);
    }

    [Fact]
    public async Task ExplainsATokenFailureWithoutRevealingTheSecret()
    {
        var graph = FakeGraph.Standard();
        graph.TokenStatus = HttpStatusCode.Unauthorized;
        var connector = EntraIdPreset.Create(Settings, Secret, new HttpClient(graph));

        var result = await connector.TestConnectionAsync(CancellationToken.None);

        Assert.False(result.Succeeded);
        Assert.Contains("invalid_client", result.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(Secret, result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void SignInsAreOptionalAndListTheirPermission()
    {
        Assert.DoesNotContain(EntraIdPreset.Objects(Settings), o => o.Name == "sign_ins");
        var withSignIns = Settings with { IncludeSignIns = true };
        Assert.Contains(EntraIdPreset.Objects(withSignIns), o => o.Name == "sign_ins");
        Assert.Contains("AuditLog.Read.All", EntraIdPreset.RequiredPermissions(withSignIns));
        Assert.Equal(["User.Read.All", "GroupMember.Read.All", "Application.Read.All"], EntraIdPreset.RequiredPermissions(Settings));
    }

    [Theory]
    [InlineData("contoso.onmicrosoft.com", true)]
    [InlineData(Tenant, true)]
    [InlineData("not a tenant/../x", false)]
    public void ValidatesTheTenant(string tenant, bool valid)
    {
        var settings = Settings with { TenantId = tenant };
        if (valid)
        {
            Assert.StartsWith("https://login.microsoftonline.com/", EntraIdPreset.TokenEndpoint(settings).ToString(), StringComparison.Ordinal);
        }
        else
        {
            Assert.Throws<ArgumentException>(() => EntraIdPreset.TokenEndpoint(settings));
        }
    }

    [Fact]
    public void FillsFanOutPlaceholdersWithEscapedValues()
    {
        var path = RestConnector.FillPlaceholders("groups/{id}/members", new Dictionary<string, object?> { ["id"] = "a b/c" }, "members");
        Assert.Equal("groups/a%20b%2Fc/members", path);
        Assert.Throws<RestSourceException>(() => RestConnector.FillPlaceholders("groups/{missing}", new Dictionary<string, object?>(), "members"));
    }

    private static async Task<List<SourceRow>> Read(RestConnector connector, string name)
    {
        var rows = new List<SourceRow>();
        await foreach (var row in connector.ExtractSnapshotAsync(new SourceObjectRef(null, name), new ExtractOptions(), CancellationToken.None))
        {
            rows.Add(row);
        }

        return rows;
    }

    private sealed class ManualClock(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }

    /// <summary>Answers the token endpoint and a handful of Graph paths, ignoring query strings.</summary>
    private sealed class FakeGraph : HttpMessageHandler
    {
        private readonly Dictionary<string, string> _graph = new(StringComparer.Ordinal);

        public HttpStatusCode TokenStatus { get; set; } = HttpStatusCode.OK;

        public List<(string Url, string Body)> TokenRequests { get; } = [];

        public List<HttpRequestMessage> GraphRequests { get; } = [];

        public static FakeGraph Standard()
        {
            var fake = new FakeGraph();
            fake._graph["/v1.0/users"] = """{"value":[{"id":"u1","userPrincipalName":"ann@contoso.example","mail":"Ann@Contoso.example","displayName":"Ann","accountEnabled":true}],"@odata.nextLink":"https://graph.microsoft.com/v1.0/users?$skiptoken=2"}""";
            fake._graph["/v1.0/users?skiptoken=2"] = """{"value":[{"id":"u2","userPrincipalName":"bo@contoso.example","mail":null,"displayName":"Bo","accountEnabled":false}]}""";
            fake._graph["/v1.0/groups"] = """{"value":[{"id":"g1","displayName":"Camera Admins","securityEnabled":true}]}""";
            fake._graph["/v1.0/groups/g1/members"] = """{"value":[{"id":"u1","userPrincipalName":"ann@contoso.example"},{"id":"u2","userPrincipalName":"bo@contoso.example"}]}""";
            fake._graph["/v1.0/users/u1/appRoleAssignments"] = """{"value":[{"id":"a1","principalId":"u1","resourceDisplayName":"Camera Console","appRoleId":"r1"}]}""";
            fake._graph["/v1.0/users/u2/appRoleAssignments"] = """{"value":[]}""";
            return fake;
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri!.Host == "login.microsoftonline.com")
            {
                TokenRequests.Add((request.RequestUri.ToString(), await request.Content!.ReadAsStringAsync(cancellationToken)));
                var body = TokenStatus == HttpStatusCode.OK
                    ? $$"""{"access_token":"access-{{TokenRequests.Count}}","expires_in":3600,"token_type":"Bearer"}"""
                    : """{"error":"invalid_client","error_description":"AADSTS7000215: Invalid client secret provided."}""";
                return Json(TokenStatus, body);
            }

            GraphRequests.Add(request);
            var path = request.RequestUri.AbsolutePath;
            var key = request.RequestUri.Query.Contains("skiptoken=2", StringComparison.Ordinal) ? path + "?skiptoken=2" : path;
            return _graph.TryGetValue(key, out var json) ? Json(HttpStatusCode.OK, json) : Json(HttpStatusCode.NotFound, "{}");
        }

        private static HttpResponseMessage Json(HttpStatusCode status, string body) =>
            new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
    }
}
