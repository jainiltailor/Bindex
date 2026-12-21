using System.Net;
using System.Text;
using Bindex.Connectors.Rest;

namespace Bindex.Connectors.Tests.Rest;

public class RestConnectorTests
{
    private static readonly Uri Base = new("https://api.example.com/v1/");

    [Fact]
    public async Task FollowsNextLinksAndFlattensItems()
    {
        var api = new FakeApi
        {
            ["/v1/users"] = """{"value":[{"id":"u1","mail":"Ann@Example.com","manager":{"id":"u9"},"tags":["a","b"]}],"@odata.nextLink":"https://api.example.com/v1/users?page=2"}""",
            ["/v1/users?page=2"] = """{"value":[{"id":"u2","mail":"bo@example.com","manager":null,"enabled":true,"score":4.5}]}""",
        };
        var connector = Connector(api, new RestObject("users", "users", "value", ["id"], "@odata.nextLink"));

        var rows = await Collect(connector.ExtractSnapshotAsync(new SourceObjectRef(null, "users"), new ExtractOptions(), CancellationToken.None));

        Assert.Equal(2, rows.Count);
        Assert.Equal("u1", rows[0].Key["id"]);
        Assert.Equal("u9", rows[0].Values["manager.id"]);
        Assert.Equal("[\"a\",\"b\"]", rows[0].Values["tags"]);
        Assert.Equal(true, rows[1].Values["enabled"]);
        Assert.Equal(4.5m, rows[1].Values["score"]);
        Assert.All(api.Requests, r => Assert.Equal("Bearer", r.Headers.Authorization?.Scheme));
    }

    [Fact]
    public async Task DiscoversColumnsAndTypesFromAPage()
    {
        var api = new FakeApi
        {
            ["/v1/devices"] = """{"data":{"items":[{"serial":"A1","ports":2,"active":true},{"serial":"A2","ports":3.5,"site":{"code":"LDN"}}]}}""",
        };
        var connector = Connector(api, new RestObject("devices", "devices", "data.items", ["serial"]));

        var schema = await connector.DiscoverSchemaAsync(CancellationToken.None);

        var devices = Assert.Single(schema.Objects);
        Assert.Equal(["serial"], devices.PrimaryKey);
        Assert.Equal("serial", devices.Columns[0].Name);
        var types = devices.Columns.ToDictionary(c => c.Name, c => c.DataType);
        Assert.Equal("decimal", types["ports"]);
        Assert.Equal("boolean", types["active"]);
        Assert.Equal("text", types["site.code"]);
    }

    [Fact]
    public async Task RefusesToSendTheTokenToAnotherHost()
    {
        var api = new FakeApi
        {
            ["/v1/users"] = """{"value":[{"id":"u1"}],"next":"https://evil.example.net/steal"}""",
        };
        var connector = Connector(api, new RestObject("users", "users", "value", ["id"], "next"));

        await Assert.ThrowsAsync<RestSourceException>(async () =>
            await Collect(connector.ExtractSnapshotAsync(new SourceObjectRef(null, "users"), new ExtractOptions(), CancellationToken.None)));
        Assert.Single(api.Requests);
    }

    [Fact]
    public async Task ReportsAuthenticationFailuresAndMissingKeys()
    {
        var unauthorised = Connector(new FakeApi(), new RestObject("users", "users", "value", ["id"]));
        var test = await unauthorised.TestConnectionAsync(CancellationToken.None);
        Assert.False(test.Succeeded);
        Assert.Contains("404", test.Message, StringComparison.Ordinal);

        var noKey = Connector(new FakeApi { ["/v1/users"] = """{"value":[{"mail":"x@example.com"}]}""" }, new RestObject("users", "users", "value", ["id"]));
        await Assert.ThrowsAsync<RestSourceException>(async () =>
            await Collect(noKey.ExtractSnapshotAsync(new SourceObjectRef(null, "users"), new ExtractOptions(), CancellationToken.None)));
    }

    [Fact]
    public void RequiresHttps()
    {
        var options = new RestConnectorOptions(new Uri("http://api.example.com/"), [new RestObject("users", "users", "value", ["id"])]);
        Assert.Throws<ArgumentException>(() => new RestConnector(options, new HttpClient(new FakeApi())));
    }

    private static RestConnector Connector(FakeApi api, RestObject definition) =>
        new(new RestConnectorOptions(Base, [definition], BearerToken: "token-123"), new HttpClient(api));

    private static async Task<List<SourceRow>> Collect(IAsyncEnumerable<SourceRow> rows)
    {
        var list = new List<SourceRow>();
        await foreach (var row in rows)
        {
            list.Add(row);
        }

        return list;
    }

    /// <summary>Answers GET requests from a path-and-query table; anything else is 404.</summary>
    private sealed class FakeApi : HttpMessageHandler
    {
        private readonly Dictionary<string, string> _responses = new(StringComparer.Ordinal);

        public List<HttpRequestMessage> Requests { get; } = [];

        public string this[string pathAndQuery]
        {
            set => _responses[pathAndQuery] = value;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            var found = request.Method == HttpMethod.Get && _responses.TryGetValue(request.RequestUri!.PathAndQuery, out var body);
            var response = new HttpResponseMessage(found ? HttpStatusCode.OK : HttpStatusCode.NotFound)
            {
                Content = new StringContent(found ? _responses[request.RequestUri!.PathAndQuery] : "{}", Encoding.UTF8, "application/json"),
            };
            return Task.FromResult(response);
        }
    }
}
