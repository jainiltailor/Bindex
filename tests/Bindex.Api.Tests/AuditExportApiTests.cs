using System.Net;
using System.Text.Json;

namespace Bindex.Api.Tests;

public class AuditExportApiTests(DemoApiFactory factory) : IClassFixture<DemoApiFactory>
{
    [PostgresFact]
    public async Task ExportsCsvAndNdjsonAndReportsTheRange()
    {
        var client = factory.CreateClient();
        (await client.PostAsync(new Uri("/api/demo/sync?day=1", UriKind.Relative), null)).EnsureSuccessStatusCode();

        var csv = await client.GetAsync(new Uri("/api/audit/export?format=csv", UriKind.Relative));
        Assert.Equal(HttpStatusCode.OK, csv.StatusCode);
        Assert.Equal("text/csv", csv.Content.Headers.ContentType?.MediaType);
        Assert.EndsWith(".csv", csv.Content.Headers.ContentDisposition?.FileName?.Trim('"'), StringComparison.Ordinal);
        var csvLines = (await csv.Content.ReadAsStringAsync()).Split('\n', StringSplitOptions.RemoveEmptyEntries);

        var ndjson = await client.GetStringAsync(new Uri("/api/audit/export?format=ndjson", UriKind.Relative));
        var records = ndjson.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(csvLines.Length - 1, records.Length);
        using (var first = JsonDocument.Parse(records[0]))
        {
            Assert.Equal(64, first.RootElement.GetProperty("hash").GetString()!.Length);
        }

        var report = await client.GetStringAsync(new Uri("/api/audit/report", UriKind.Relative));
        using var doc = JsonDocument.Parse(report);
        Assert.Equal(records.Length, doc.RootElement.GetProperty("eventCount").GetInt64());
        Assert.True(doc.RootElement.GetProperty("range").GetProperty("isValid").GetBoolean());
        Assert.True(doc.RootElement.GetProperty("fullChain").GetProperty("isValid").GetBoolean());

        var bad = await client.GetAsync(new Uri("/api/audit/export?format=xml", UriKind.Relative));
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
    }
}
