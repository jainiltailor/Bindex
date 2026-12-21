using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Bindex.Api.Tests;

/// <summary>Sign-in on, with a deliberately small sign-in rate limit.</summary>
public sealed class HardenedApiFactory : DemoApiFactory
{
    protected override string AuthMode => "Local";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.UseSetting("Bindex:Security:SignInAttemptsPerMinute", "3");
    }
}

public class SecurityApiTests(HardenedApiFactory factory) : IClassFixture<HardenedApiFactory>
{
    [PostgresFact]
    public async Task ResponsesCarrySecurityHeaders()
    {
        var response = await factory.CreateClient().GetAsync(new Uri("/api/info", UriKind.Relative));

        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("DENY", response.Headers.GetValues("X-Frame-Options").Single());
        Assert.Equal("no-referrer", response.Headers.GetValues("Referrer-Policy").Single());
        Assert.Contains("frame-ancestors 'none'", response.Headers.GetValues("Content-Security-Policy").Single(), StringComparison.Ordinal);
        Assert.True(response.Headers.CacheControl?.NoStore);
    }

    [PostgresFact]
    public async Task ChangesWithoutTheClientHeaderAreRefusedThenSignInIsRateLimited()
    {
        var bare = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        var refused = await bare.PostAsJsonAsync(new Uri("/api/auth/login", UriKind.Relative), new { userName = "x", password = "y" });
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);

        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        client.DefaultRequestHeaders.Add("X-Bindex-Client", "tests");
        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < 4; i++)
        {
            statuses.Add((await client.PostAsJsonAsync(new Uri("/api/auth/login", UriKind.Relative), new { userName = "nobody", password = "wrong-password" })).StatusCode);
        }

        Assert.Equal([HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized, HttpStatusCode.TooManyRequests], statuses);
    }
}
