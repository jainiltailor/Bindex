using System.IO.Compression;
using System.Net;
using System.Text.Json;
using Bindex.Api.Diagnostics;
using Microsoft.AspNetCore.Hosting;

namespace Bindex.Api.Tests;

public class DiagnosticsScrubTests
{
    [Theory]
    [InlineData("ConnectionStrings:Bindex", true)]
    [InlineData("Sources:camera_ops", true)]
    [InlineData("Bindex:Auth:Oidc:ClientSecret", true)]
    [InlineData("Bindex:Auth:BootstrapAdminPassword", true)]
    [InlineData("Bindex:Policies:WebhookUrl", true)]
    [InlineData("Bindex:Policies:Email:Password", true)]
    [InlineData("Bindex:Auth:Mode", false)]
    [InlineData("Bindex:Demo:Enabled", false)]
    public void RecognisesSecretKeys(string key, bool secret) => Assert.Equal(secret, DiagnosticsBundle.IsSecretKey(key));

    [Fact]
    public void ScrubsKnownSecretsAndConnectionStringPasswords()
    {
        var text = "token=abc12345 then Host=db;Username=u;Password=hunter22;Database=x and pwd = other99";

        var scrubbed = DiagnosticsBundle.Scrub(text, ["abc12345"]);

        Assert.DoesNotContain("abc12345", scrubbed, StringComparison.Ordinal);
        Assert.DoesNotContain("hunter22", scrubbed, StringComparison.Ordinal);
        Assert.DoesNotContain("other99", scrubbed, StringComparison.Ordinal);
        Assert.Contains("Password=[redacted]", scrubbed, StringComparison.Ordinal);
    }
}

/// <summary>The demo API with a few secrets configured, to prove none of them reaches the bundle.</summary>
public sealed class DiagnosticsApiFactory : DemoApiFactory
{
    public const string SourceSecret = "Sup3r-Secret-Source-Pass";
    public const string ClientSecret = "oidc-client-secret-value";
    public const string Webhook = "https://hooks.example.invalid/T000/B000/very-secret-path";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        base.ConfigureWebHost(builder);
        builder.UseSetting("Sources:camera_ops", $"Server=sql.example.test;User Id=reader;Password={SourceSecret};");
        builder.UseSetting("Bindex:Auth:Oidc:ClientSecret", ClientSecret);
        builder.UseSetting("Bindex:Policies:WebhookUrl", Webhook);
    }
}

public class DiagnosticsApiTests(DiagnosticsApiFactory factory) : IClassFixture<DiagnosticsApiFactory>
{
    [PostgresFact]
    public async Task BundleHasVersionsHealthMigrationsAndLogsButNoSecrets()
    {
        var client = factory.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync(new Uri("/api/demo/sync?day=1", UriKind.Relative), null)).StatusCode);

        var response = await client.GetAsync(new Uri("/api/admin/diagnostics", UriKind.Relative));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/zip", response.Content.Headers.ContentType?.MediaType);
        using var zip = new ZipArchive(await response.Content.ReadAsStreamAsync());
        var files = zip.Entries.ToDictionary(e => e.FullName, e => new StreamReader(e.Open()).ReadToEnd());

        Assert.Equal(
            ["README.txt", "configuration.json", "counts.json", "health.json", "logs.txt", "migrations.json", "sources.json", "version.json"],
            files.Keys.Order(StringComparer.Ordinal));
        Assert.Equal("Healthy", JsonDocument.Parse(files["health.json"]).RootElement.GetProperty("status").GetString());
        Assert.NotEmpty(JsonDocument.Parse(files["migrations.json"]).RootElement.GetProperty("applied").EnumerateArray());
        Assert.True(JsonDocument.Parse(files["counts.json"]).RootElement.GetProperty("entities").GetInt32() >= 200);
        Assert.NotEmpty(files["logs.txt"]);

        var configuration = JsonDocument.Parse(files["configuration.json"]).RootElement;
        Assert.Equal(DiagnosticsBundle.Redacted, configuration.GetProperty("Sources:camera_ops").GetString());
        Assert.Equal(DiagnosticsBundle.Redacted, configuration.GetProperty("ConnectionStrings:Bindex").GetString());
        Assert.Equal("Disabled", configuration.GetProperty("Bindex:Auth:Mode").GetString());

        foreach (var (name, content) in files)
        {
            Assert.DoesNotContain(DiagnosticsApiFactory.SourceSecret, content, StringComparison.Ordinal);
            Assert.DoesNotContain(DiagnosticsApiFactory.ClientSecret, content, StringComparison.Ordinal);
            Assert.DoesNotContain("very-secret-path", content, StringComparison.Ordinal);
            Assert.DoesNotContain("Password=change-me", content, StringComparison.OrdinalIgnoreCase);
            Assert.False(content.Contains("password_hash", StringComparison.OrdinalIgnoreCase), $"{name} mentions password hashes");
        }
    }
}

public class DiagnosticsAuthTests(AuthApiFactory factory) : IClassFixture<AuthApiFactory>
{
    [PostgresFact]
    public async Task AnonymousCallersCannotDownloadTheBundle()
    {
        var response = await factory.CreateClient().GetAsync(new Uri("/api/admin/diagnostics", UriKind.Relative));
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }
}
