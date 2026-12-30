using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Bindex.Api.Tests;

/// <summary>Provenance, policy findings and reports over the demo estate, on a database of their own.</summary>
public class DemoInsightsApiTests(DemoApiFactory factory) : IClassFixture<DemoApiFactory>
{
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

    [PostgresFact]
    public async Task RunsReportsAsCsvAndJson()
    {
        var client = factory.CreateClient();
        await Post(client, "/api/demo/sync?day=1");

        var list = (await Get(client, "/api/reports")).EnumerateArray().Select(r => r.GetProperty("name").GetString()).ToList();
        Assert.Equal(["access", "devices", "models", "findings", "device-usage"], list);

        var csv = await client.GetAsync(new Uri("/api/reports/devices?format=csv", UriKind.Relative));
        Assert.Equal(HttpStatusCode.OK, csv.StatusCode);
        Assert.Equal("text/csv", csv.Content.Headers.ContentType?.MediaType);
        var lines = (await csv.Content.ReadAsStringAsync()).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("device,device_key,status,site,model,operator,operator_key", lines[0]);
        Assert.Equal(503 + 1, lines.Length);

        var models = await Get(client, "/api/reports/models?format=json");
        var rows = models.GetProperty("rows").EnumerateArray().ToList();
        Assert.Equal(6, rows.Count);
        Assert.Equal(503, rows.Sum(r => int.Parse(r.GetProperty("all_devices").GetString()!, System.Globalization.CultureInfo.InvariantCulture)));

        var accessRows = (await Get(client, "/api/reports/access?format=json")).GetProperty("rows").EnumerateArray().ToList();
        Assert.Contains(accessRows, r => r.GetProperty("via_groups").GetString()!.Contains('>', StringComparison.Ordinal));

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(new Uri("/api/reports/nope", UriKind.Relative))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync(new Uri("/api/reports/models?format=xls", UriKind.Relative))).StatusCode);
    }

    [PostgresFact]
    public async Task ReportsOpenFindingsAndDeviceUsage()
    {
        var client = factory.CreateClient();
        await Post(client, "/api/demo/sync?day=1");

        var open = (await Get(client, "/api/policy/findings?status=open&limit=500")).EnumerateArray().Count();
        var findings = (await Get(client, "/api/reports/findings?format=json")).GetProperty("rows").EnumerateArray().ToList();
        Assert.Equal(open, findings.Count);
        var severities = findings.Select(f => f.GetProperty("severity").GetString()).ToList();
        Assert.Equal(severities.OrderBy(s => s == "high" ? 0 : 1).ToList(), severities);
        Assert.Contains(findings, f => f.GetProperty("rule").GetString() == "leaver-still-active" && f.GetProperty("subject_type").GetString() == "User");

        var usage = (await Get(client, "/api/reports/device-usage?format=json")).GetProperty("rows").EnumerateArray().ToList();
        Assert.Equal(82, usage.Count);
        var unassigned = usage.TakeWhile(u => u.GetProperty("assigned").GetString() == "no").ToList();
        Assert.Equal(usage.Count(u => u.GetProperty("assigned").GetString() == "no"), unassigned.Count);
        Assert.Contains(unassigned, u => u.GetProperty("device").GetString() == "LDN-02-CAM-002" && u.GetProperty("user").GetString() == "Priya Brown"
            && u.GetProperty("assigned_operator").GetString() == "Olivia Shah");
        Assert.All(usage, u => Assert.Equal("0.80", u.GetProperty("confidence").GetString()));

        var csv = await client.GetAsync(new Uri("/api/reports/device-usage?format=csv", UriKind.Relative));
        var header = (await csv.Content.ReadAsStringAsync()).Split('\n')[0];
        Assert.Equal("device,device_key,site,assigned_operator,user,user_key,user_status,assigned,confidence", header);
    }

    [PostgresFact]
    public async Task OverviewSummarisesTheEstate()
    {
        var client = factory.CreateClient();
        await Post(client, "/api/demo/sync?day=1");

        var overview = await Get(client, "/api/overview");

        Assert.Equal(200, overview.GetProperty("entities").GetProperty("User").GetInt32());
        Assert.Equal(503, overview.GetProperty("entities").GetProperty("Device").GetInt32());
        Assert.Equal(57, overview.GetProperty("grants").GetInt32());
        Assert.True(overview.GetProperty("relationships").GetProperty("RUNS").GetInt32() > 0);
        Assert.True(overview.GetProperty("openFindings").GetProperty("high").GetInt32() > 0);
        Assert.Equal(JsonValueKind.Array, overview.GetProperty("sources").ValueKind);
        Assert.NotEqual(JsonValueKind.Null, overview.GetProperty("lastChangeAt").ValueKind);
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
