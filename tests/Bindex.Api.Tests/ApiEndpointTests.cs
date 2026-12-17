using System.Net;
using System.Net.Http.Json;
using Bindex.Api.Contracts;

namespace Bindex.Api.Tests;

public class ApiEndpointTests(ApiFactory factory)
    : IClassFixture<ApiFactory>
{
    private readonly HttpClient _client = factory.CreateClient();

    [Fact]
    public async Task LivenessReturnsHealthy()
    {
        var response = await _client.GetAsync(new Uri("/api/health/live", UriKind.Relative));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Healthy", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task ReadinessReturnsHealthy()
    {
        var response = await _client.GetAsync(new Uri("/api/health/ready", UriKind.Relative));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task InfoReturnsProductNameAndVersion()
    {
        var info = await _client.GetFromJsonAsync<ApiInfo>(new Uri("/api/info", UriKind.Relative));

        Assert.NotNull(info);
        Assert.Equal("Bindex", info.Name);
        Assert.Equal("0.1.0", info.Version);
    }

    [Fact]
    public async Task DemoEndpointIsOffByDefault()
    {
        var response = await _client.PostAsync(new Uri("/api/demo/sync", UriKind.Relative), null);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task UnknownRouteReturnsNotFound()
    {
        var response = await _client.GetAsync(new Uri("/api/does-not-exist", UriKind.Relative));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}
