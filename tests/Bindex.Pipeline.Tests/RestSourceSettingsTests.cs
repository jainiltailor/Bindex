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
}
