using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Bindex.Api.Tests;

public class ReviewApiTests(DemoApiFactory factory) : IClassFixture<DemoApiFactory>
{
    [PostgresFact]
    public async Task DemoConflictsLandInTheReviewQueueAndDismissalsStick()
    {
        var client = factory.CreateClient();
        await client.PostAsync(new Uri("/api/demo/sync?day=1", UriKind.Relative), null);

        var open = await client.GetFromJsonAsync<JsonElement>(new Uri("/api/review?kind=match-conflict", UriKind.Relative));
        Assert.Equal(3, open.GetArrayLength());
        var id = open[0].GetProperty("id").GetString();

        var dismissed = await client.PostAsync(new Uri($"/api/review/{id}/dismiss", UriKind.Relative), null);
        Assert.Equal(HttpStatusCode.OK, dismissed.StatusCode);
        await client.PostAsync(new Uri("/api/demo/sync?day=2", UriKind.Relative), null);

        var stillOpen = await client.GetFromJsonAsync<JsonElement>(new Uri("/api/review?kind=match-conflict", UriKind.Relative));
        var summary = await client.GetFromJsonAsync<JsonElement>(new Uri("/api/review/summary", UriKind.Relative));
        Assert.Equal(2, stillOpen.GetArrayLength());
        Assert.Contains(summary.EnumerateArray(), s => s.GetProperty("status").GetString() == "dismissed" && s.GetProperty("count").GetInt32() == 1);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync(new Uri($"/api/review/{Guid.NewGuid()}/dismiss", UriKind.Relative), null)).StatusCode);
    }
}
