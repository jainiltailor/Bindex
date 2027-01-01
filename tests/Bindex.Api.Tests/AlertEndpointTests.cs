using System.Net;
using System.Net.Http.Json;
using Bindex.Api.Endpoints;
using Microsoft.AspNetCore.Hosting;

namespace Bindex.Api.Tests;

/// <summary>The demo API with email alerts pointed at a port where nothing listens.</summary>
public sealed class AlertApiFactory : DemoApiFactory
{
    public const string SmtpPassword = "smtp-secret-value-77";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        base.ConfigureWebHost(builder);
        builder.UseSetting("Bindex:Policies:Email:Host", "127.0.0.1");
        builder.UseSetting("Bindex:Policies:Email:Port", "9");
        builder.UseSetting("Bindex:Policies:Email:Security", "none");
        builder.UseSetting("Bindex:Policies:Email:Username", "bindex");
        builder.UseSetting("Bindex:Policies:Email:Password", SmtpPassword);
        builder.UseSetting("Bindex:Policies:Email:From", "bindex@example.test");
        builder.UseSetting("Bindex:Policies:Email:To:0", "security@example.test");
    }
}

public class AlertEndpointTests(AlertApiFactory factory) : IClassFixture<AlertApiFactory>
{
    [PostgresFact]
    public async Task ListsChannelsWithTheirSetUp()
    {
        var client = factory.CreateClient();

        var channels = await client.GetFromJsonAsync<List<AlertChannelDto>>(new Uri("/api/admin/alerts", UriKind.Relative));

        Assert.NotNull(channels);
        var webhook = Assert.Single(channels, c => c.Name == "webhook");
        Assert.False(webhook.Configured);
        var email = Assert.Single(channels, c => c.Name == "email");
        Assert.True(email.Configured);
        Assert.Empty(email.Problems);
        Assert.Equal("127.0.0.1:9 to security@example.test", email.Target);
    }

    [PostgresFact]
    public async Task ATestReportsTheDeliveryErrorWithoutSecrets()
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Bindex-Client", "web");

        var response = await client.PostAsync(new Uri("/api/admin/alerts/email/test", UriKind.Relative), null);
        var body = await response.Content.ReadAsStringAsync();
        var result = await response.Content.ReadFromJsonAsync<AlertTestDto>();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.NotNull(result);
        Assert.False(result.Delivered);
        Assert.StartsWith("Could not deliver through 127.0.0.1:9", result.Error, StringComparison.Ordinal);
        Assert.DoesNotContain(AlertApiFactory.SmtpPassword, body, StringComparison.Ordinal);

        var unconfigured = await client.PostAsync(new Uri("/api/admin/alerts/webhook/test", UriKind.Relative), null);
        Assert.Equal("This channel is not configured.", (await unconfigured.Content.ReadFromJsonAsync<AlertTestDto>())!.Error);

        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync(new Uri("/api/admin/alerts/pager/test", UriKind.Relative), null)).StatusCode);
    }
}

public class AlertEndpointAuthTests(AuthApiFactory factory) : IClassFixture<AuthApiFactory>
{
    [PostgresFact]
    public async Task AnonymousCallersAreRefused()
    {
        var response = await factory.CreateClient().GetAsync(new Uri("/api/admin/alerts", UriKind.Relative));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }
}
