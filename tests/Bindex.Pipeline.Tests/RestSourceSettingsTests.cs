using Bindex.Connectors.Rest;
using Bindex.Data.Store;
using Microsoft.Extensions.Configuration;

namespace Bindex.Pipeline.Tests;

public class RestSourceSettingsTests
{
    private const string Settings = """
        {
          "base_url": "https://graph.example.com/v1.0/",
          "max_pages": 50,
          "objects": [
            { "name": "users", "path": "users?$select=id,mail", "items_path": "value", "key": ["id"], "next_link_path": "@odata.nextLink" }
          ]
        }
        """;

    [Fact]
    public void ReadsSnakeCaseSettings()
    {
        var settings = ConnectorFactory.ReadRestSettings(Settings);

        Assert.Equal("https://graph.example.com/v1.0/", settings.BaseUrl);
        Assert.Equal(50, settings.MaxPages);
        var users = Assert.Single(settings.Objects);
        Assert.Equal("value", users.ItemsPath);
        Assert.Equal(["id"], users.Key);
        Assert.Equal("@odata.nextLink", users.NextLinkPath);
    }

    [Fact]
    public void CreatesARestConnectorWithItsTokenFromConfiguration()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Sources:directory"] = "secret-token" })
            .Build();
        var source = new SourceSystem { Name = "directory", Kind = "rest", ConnectionRef = "Sources:directory", Settings = Settings };

        var connector = new ConnectorFactory(configuration).Create(source);

        Assert.IsType<RestConnector>(connector);
        Assert.Contains("rest", ConnectorFactory.SupportedKinds);
    }

    [Fact]
    public void AMissingTokenIsReportedClearly()
    {
        var source = new SourceSystem { Name = "directory", Kind = "rest", ConnectionRef = "Sources:directory", Settings = Settings };

        var error = Assert.Throws<InvalidOperationException>(() => new ConnectorFactory(new ConfigurationBuilder().Build()).Create(source));
        Assert.Contains("Sources__directory", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void CreatesAnEntraIdConnectorWithTheClientSecretFromConfiguration()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Sources:entra_id"] = "client-secret" })
            .Build();
        const string settings = """{ "tenant_id": "contoso.onmicrosoft.com", "client_id": "app-id", "include_sign_ins": true }""";
        var source = new SourceSystem { Name = "entra_id", Kind = "entra", ConnectionRef = "Sources:entra_id", Settings = settings };

        var parsed = ConnectorFactory.ReadEntraSettings(settings);
        var connector = new ConnectorFactory(configuration).Create(source);

        Assert.True(parsed.IncludeSignIns);
        Assert.True(parsed.IncludeAppRoleAssignments);
        Assert.Equal("rest", connector.Kind);
        Assert.Contains("entra", ConnectorFactory.SupportedKinds);
    }

    [Fact]
    public void ReadsFanOutObjectsInRestSettings()
    {
        const string settings = """
            { "base_url": "https://api.example.com/", "objects": [
              { "name": "teams", "path": "teams", "items_path": "", "key": ["id"] },
              { "name": "team_members", "path": "teams/{id}/members", "items_path": "", "key": ["parent.id", "id"], "for_each": "teams", "parent_fields": ["id"] } ] }
            """;

        var members = ConnectorFactory.ReadRestSettings(settings).Objects[1];

        Assert.Equal("teams", members.ForEach);
        Assert.Equal(["id"], members.ParentFields);
    }
}
