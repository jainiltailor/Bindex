using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Bindex.Api.Tests;

public class DemoApiTests(DemoApiFactory factory) : IClassFixture<DemoApiFactory>
{
    [PostgresFact]
    public async Task DemoEstateLoadsAndCanBeExplored()
    {
        var client = factory.CreateClient();

        // Day 1 then day 2, through the real pipeline.
        var day1 = await Post(client, "/api/demo/sync?day=1");
        Assert.Equal(723, day1.GetProperty("report").GetProperty("entitiesAdded").GetInt32());
        Assert.Equal(3, day1.GetProperty("conflicts").GetInt32());
        Assert.Equal(0, day1.GetProperty("review").GetInt32());
        var day2 = await Post(client, "/api/demo/sync?day=2");
        Assert.Equal(5, day2.GetProperty("report").GetProperty("entitiesRemoved").GetInt32());

        // Search finds a person by part of their name, case-insensitively.
        var people = await Get(client, "/api/entities?type=user&q=PRIYA");
        Assert.NotEmpty(people.EnumerateArray());
        Assert.All(people.EnumerateArray(), p => Assert.Equal("User", p.GetProperty("type").GetString()));

        // A camera's neighbourhood includes its model, site and operator.
        var camera = (await Get(client, "/api/entities?type=device&q=NTG-01-CAM-002")).EnumerateArray().First();
        var id = camera.GetProperty("id").GetString();
        var graph = await Get(client, $"/api/entities/{id}/graph?depth=1");
        var types = graph.GetProperty("nodes").EnumerateArray().Select(n => n.GetProperty("type").GetString()).ToHashSet();
        Assert.Contains("Application", types);
        Assert.Contains("Resource", types);
        Assert.False(graph.GetProperty("truncated").GetBoolean());

        // Its timeline lists what happened to it, newest first.
        var timeline = (await Get(client, $"/api/entities/{id}/timeline")).EnumerateArray().ToList();
        Assert.NotEmpty(timeline);
        Assert.Contains(timeline, e => e.GetProperty("eventType").GetString() == "entity_added");
        var ids = timeline.Select(e => e.GetProperty("id").GetInt64()).ToList();
        Assert.Equal(ids.OrderDescending(), ids);

        // The audit chain is intact.
        var verify = await Get(client, "/api/audit/verify");
        Assert.True(verify.GetProperty("isValid").GetBoolean());

        // Checking against the head just reported passes; a forged head fails; half a head is rejected.
        var head = verify.GetProperty("head");
        var headId = head.GetProperty("eventId").GetInt64();
        var headHash = head.GetProperty("hash").GetString();
        var again = await Get(client, $"/api/audit/verify?expectedHeadId={headId}&expectedHeadHash={headHash}");
        Assert.True(again.GetProperty("isValid").GetBoolean());
        var forged = await Get(client, $"/api/audit/verify?expectedHeadId={headId}&expectedHeadHash={new string('0', 64)}");
        Assert.False(forged.GetProperty("isValid").GetBoolean());
        Assert.Equal("head_mismatch", forged.GetProperty("problem").GetString());
        var half = await client.GetAsync(new Uri($"/api/audit/verify?expectedHeadId={headId}", UriKind.Relative));
        Assert.Equal(HttpStatusCode.BadRequest, half.StatusCode);

        var recent = await Get(client, "/api/audit?limit=5");
        Assert.Equal(5, recent.GetArrayLength());
    }

    [PostgresFact]
    public async Task ReadsTheGraphAsOfAPastMoment()
    {
        var client = factory.CreateClient();
        await Post(client, "/api/demo/sync?day=1");
        await Post(client, "/api/demo/sync?day=2");

        var leaver = (await Get(client, "/api/audit?eventType=entity_changed&limit=1")).EnumerateArray().Single();
        var id = leaver.GetProperty("subjectId").GetString();

        var now = await Get(client, $"/api/entities/{id}");
        var then = await Get(client, $"/api/entities/{id}?asOf=2026-01-05T12:00:00Z");

        Assert.Equal("Leaver", now.GetProperty("status").GetString());
        Assert.Equal("Active", then.GetProperty("status").GetString());
    }

    [PostgresFact]
    public async Task RejectsBadParameters()
    {
        var client = factory.CreateClient();

        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync(new Uri("/api/entities?type=printer", UriKind.Relative))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync(new Uri("/api/demo/sync?day=3", UriKind.Relative), null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(new Uri($"/api/entities/{Guid.NewGuid()}", UriKind.Relative))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(new Uri($"/api/entities/{Guid.NewGuid()}/graph", UriKind.Relative))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(new Uri($"/api/entities/{Guid.NewGuid()}/activity", UriKind.Relative))).StatusCode);
    }

    [PostgresFact]
    public async Task ShowsEffectiveAccessThroughNestedGroups()
    {
        var client = factory.CreateClient();
        await Post(client, "/api/demo/sync?day=1");

        // Somebody who reaches a site through more than one group.
        var site = (await Get(client, "/api/entities?type=resource&q=NTG-01")).EnumerateArray()
            .First(e => e.GetProperty("key").GetString() == "site:NTG-01");
        var holders = (await Get(client, $"/api/entities/{site.GetProperty("id").GetString()}/holders?type=user")).EnumerateArray().ToList();
        Assert.NotEmpty(holders);
        Assert.All(holders, h => Assert.Equal("User", h.GetProperty("entity").GetProperty("type").GetString()));
        var nested = holders.First(h => h.GetProperty("via").GetArrayLength() >= 2);

        var userId = nested.GetProperty("entity").GetProperty("id").GetString();
        var access = await Get(client, $"/api/entities/{userId}/access");
        Assert.Equal(userId, access.GetProperty("principal").GetProperty("id").GetString());
        Assert.True(access.GetProperty("groups").GetArrayLength() >= 2);
        Assert.Contains(access.GetProperty("grants").EnumerateArray(), g =>
            g.GetProperty("grant").GetProperty("id").GetString() == nested.GetProperty("grant").GetProperty("id").GetString());

        var badType = await client.GetAsync(new Uri($"/api/entities/{site.GetProperty("id").GetString()}/holders?type=planet", UriKind.Relative));
        Assert.Equal(HttpStatusCode.BadRequest, badType.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(new Uri($"/api/entities/{Guid.NewGuid()}/access", UriKind.Relative))).StatusCode);
    }

    private static async Task<JsonElement> Get(HttpClient client, string url)
    {
        var response = await client.GetAsync(new Uri(url, UriKind.Relative));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static async Task<JsonElement> Post(HttpClient client, string url)
    {
        var response = await client.PostAsync(new Uri(url, UriKind.Relative), null);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }
}
