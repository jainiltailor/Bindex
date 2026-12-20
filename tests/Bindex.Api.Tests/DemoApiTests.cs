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

    [PostgresFact]
    public async Task ExplainsWhereEntitiesAndLinksCameFrom()
    {
        var client = factory.CreateClient();
        await Post(client, "/api/demo/sync?day=1");

        var camera = (await Get(client, "/api/entities?type=device&q=NTG-01-CAM-002")).EnumerateArray().First();
        var id = camera.GetProperty("id").GetString();

        var sources = (await Get(client, $"/api/entities/{id}/sources")).EnumerateArray().ToList();
        Assert.Contains(sources, s => s.GetProperty("source").GetString() == "camera_ops");

        var edge = (await Get(client, $"/api/entities/{id}/graph?depth=1")).GetProperty("edges").EnumerateArray().First();
        var why = await Get(client, $"/api/edges/{edge.GetProperty("id").GetString()}/evidence");
        Assert.Equal("Edge", why.GetProperty("kind").GetString());
        Assert.NotEmpty(why.GetProperty("evidence").EnumerateArray());

        var grant = (await Get(client, "/api/entities?type=group&q=Camera Admins")).EnumerateArray().First();
        var grants = (await Get(client, $"/api/entities/{grant.GetProperty("id").GetString()}/grants")).EnumerateArray().First();
        var grantWhy = await Get(client, $"/api/grants/{grants.GetProperty("id").GetString()}/evidence");
        Assert.Contains(grantWhy.GetProperty("evidence").EnumerateArray(), e => e.GetProperty("source").GetString() == "access_control");

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(new Uri($"/api/edges/{Guid.NewGuid()}/evidence", UriKind.Relative))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(new Uri($"/api/entities/{Guid.NewGuid()}/sources", UriKind.Relative))).StatusCode);
    }

    [PostgresFact]
    public async Task ListsPolicyFindingsAfterADemoSync()
    {
        var client = factory.CreateClient();
        var day1 = await Post(client, "/api/demo/sync?day=1");
        Assert.True(day1.GetProperty("newFindings").GetInt32() >= 0);

        var findings = (await Get(client, "/api/policy/findings?rule=leaver-holds-access")).EnumerateArray().ToList();
        Assert.NotEmpty(findings);
        Assert.All(findings, f =>
        {
            Assert.Equal("high", f.GetProperty("severity").GetString());
            Assert.Equal("User", f.GetProperty("subject").GetProperty("type").GetString());
        });

        var summary = (await Get(client, "/api/policy/summary")).EnumerateArray().ToList();
        Assert.Contains(summary, s => s.GetProperty("ruleId").GetString() == "leaver-holds-access");

        var run = await Post(client, "/api/policy/evaluate");
        Assert.Equal(0, run.GetProperty("newFindings").GetInt32());
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync(new Uri("/api/policy/findings?status=maybe", UriKind.Relative))).StatusCode);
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
