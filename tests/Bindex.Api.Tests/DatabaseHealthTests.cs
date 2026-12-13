using System.Net;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Bindex.Api.Tests;

public class DatabaseHealthTests
{
    [Fact]
    public async Task ReadinessFailsWhenTheDatabaseIsUnreachable()
    {
        await using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            builder.UseSetting("ConnectionStrings:Bindex", "Host=127.0.0.1;Port=1;Database=none;Username=x;Password=x;Timeout=2"));
        using var client = factory.CreateClient();

        var ready = await client.GetAsync(new Uri("/api/health/ready", UriKind.Relative));
        var live = await client.GetAsync(new Uri("/api/health/live", UriKind.Relative));

        Assert.Equal(HttpStatusCode.ServiceUnavailable, ready.StatusCode);
        Assert.Equal(HttpStatusCode.OK, live.StatusCode);
    }
}
