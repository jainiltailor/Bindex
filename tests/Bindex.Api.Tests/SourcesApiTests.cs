using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bindex.DemoEstate;

namespace Bindex.Api.Tests;

public class SourcesApiTests(DemoApiFactory factory) : IClassFixture<DemoApiFactory>
{
    private static readonly string HrPath = Path.Combine(AppContext.BaseDirectory, "TestData", "hr_export.csv");

    private static object HrSource(string name = "hr_export", string? mapping = null) => new
    {
        name,
        kind = "csv",
        settings = new { path = HrPath, key_columns = new[] { "employee_id" } },
        mappingYaml = mapping ?? DemoRows.MappingYaml("hr_export.yaml"),
        scheduleMinutes = 60,
    };

    [PostgresFact]
    public async Task RegisterTestDiscoverAndSyncACsvSource()
    {
        var client = factory.CreateClient();

        var created = await client.PostAsJsonAsync(new Uri("/api/sources", UriKind.Relative), HrSource());
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString();

        var test = await Post(client, $"/api/sources/{id}/test");
        Assert.True(test.GetProperty("succeeded").GetBoolean(), test.GetProperty("message").GetString());

        var discovery = await Post(client, $"/api/sources/{id}/discover");
        var profiles = discovery.GetProperty("profiles").GetProperty("hr_export").EnumerateArray().ToList();
        var email = profiles.Single(p => p.GetProperty("column").GetString() == "work_email");
        Assert.Equal("Email", email.GetProperty("dominantPattern").GetString());
        Assert.Equal(0, discovery.GetProperty("mappingErrors").GetArrayLength());

        var sync = await Post(client, "/api/sync");
        Assert.True(sync.GetProperty("applied").GetBoolean());
        Assert.Equal(200, sync.GetProperty("report").GetProperty("entitiesAdded").GetInt32());

        var list = await client.GetFromJsonAsync<JsonElement>(new Uri("/api/sources", UriKind.Relative));
        Assert.Equal("ok", list.EnumerateArray().Single().GetProperty("lastStatus").GetString());
    }

    [PostgresFact]
    public async Task RejectsInvalidSources()
    {
        var client = factory.CreateClient();

        var badMapping = await client.PostAsJsonAsync(new Uri("/api/sources", UriKind.Relative), HrSource("hr_bad", "source: hr_bad\nentities:\n  - type: User\n    from: hr_export\n    key: lower(\n"));
        var wrongName = await client.PostAsJsonAsync(new Uri("/api/sources", UriKind.Relative), HrSource("people"));
        var badKind = await client.PostAsJsonAsync(new Uri("/api/sources", UriKind.Relative), new { name = "x", kind = "oracle", mappingYaml = "source: x" });
        var noSecretRef = await client.PostAsJsonAsync(new Uri("/api/sources", UriKind.Relative), new { name = "access_control", kind = "postgres", mappingYaml = DemoRows.MappingYaml("access_control.yaml") });

        Assert.Equal(HttpStatusCode.BadRequest, badMapping.StatusCode);
        Assert.Contains("entities[0].key", await badMapping.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.BadRequest, wrongName.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, badKind.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, noSecretRef.StatusCode);
        Assert.Contains("connectionRef", await noSecretRef.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [PostgresFact]
    public async Task TestingADatabaseSourceWithoutItsSecretExplainsWhatToSet()
    {
        var client = factory.CreateClient();
        var created = await client.PostAsJsonAsync(new Uri("/api/sources", UriKind.Relative), new
        {
            name = "access_control",
            kind = "postgres",
            connectionRef = "Sources:access_control",
            mappingYaml = DemoRows.MappingYaml("access_control.yaml"),
        });
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString();

        var test = await Post(client, $"/api/sources/{id}/test");

        Assert.False(test.GetProperty("succeeded").GetBoolean());
        Assert.Contains("Sources__access_control", test.GetProperty("message").GetString(), StringComparison.Ordinal);

        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync(new Uri($"/api/sources/{id}", UriKind.Relative))).StatusCode);
    }

    [PostgresFact]
    public async Task SuggestsPreviewsAndDraftsAMappingForANewSource()
    {
        var client = factory.CreateClient();
        var created = await client.PostAsJsonAsync(new Uri("/api/sources", UriKind.Relative), HrSource("hr_wizard",
            DemoRows.MappingYaml("hr_export.yaml").Replace("source: hr_export", "source: hr_wizard", StringComparison.Ordinal)));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString();

        var suggestions = await Post(client, $"/api/sources/{id}/suggestions");
        var hr = suggestions.GetProperty("objects").EnumerateArray().Single();
        var best = hr.GetProperty("suggestions")[0];
        Assert.Equal("User", best.GetProperty("type").GetString());
        Assert.Equal("norm_email(work_email)", best.GetProperty("key").GetProperty("expression").GetString());
        Assert.Equal(0, suggestions.GetProperty("draftErrors").GetArrayLength());
        var draft = suggestions.GetProperty("draftYaml").GetString()!;
        Assert.Contains("source: hr_wizard", draft, StringComparison.Ordinal);

        var preview = await client.PostAsJsonAsync(new Uri($"/api/sources/{id}/preview", UriKind.Relative), new { mappingYaml = draft, limit = 20 });
        var previewBody = await preview.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(20, previewBody.GetProperty("rowsRead").GetInt32());
        var entities = previewBody.GetProperty("entities").EnumerateArray().ToList();
        Assert.Equal(20, entities.Count);
        Assert.All(entities, e => Assert.Equal(e.GetProperty("key").GetString(), e.GetProperty("key").GetString()!.ToLowerInvariant()));

        var broken = await client.PostAsJsonAsync(new Uri($"/api/sources/{id}/preview", UriKind.Relative), new { mappingYaml = "source: hr_wizard\nentities:\n  - type: User\n    from: hr_export\n    key: no_such_column\n" });
        var brokenBody = await broken.Content.ReadFromJsonAsync<JsonElement>();
        Assert.NotEqual(0, brokenBody.GetProperty("errors").GetArrayLength());

        var drafted = await client.PostAsJsonAsync(new Uri("/api/mappings/draft", UriKind.Relative), new
        {
            source = "hr_wizard",
            entities = new[] { new { type = "User", from = "hr_export", key = "norm_email(work_email)", displayName = "first_name" } },
        });
        var draftBody = await drafted.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(0, draftBody.GetProperty("errors").GetArrayLength());
        Assert.Contains("display_name: first_name", draftBody.GetProperty("yaml").GetString(), StringComparison.Ordinal);

        // Leave the shared database as other tests in this class expect it: no extra registered sources.
        var deleted = await client.DeleteAsync(new Uri($"/api/sources/{id}", UriKind.Relative));
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
    }

    [PostgresFact]
    public async Task ASourceCanStartWithAnEmptyMappingAndGetOneFromTheWizard()
    {
        var client = factory.CreateClient();
        var created = await client.PostAsJsonAsync(new Uri("/api/sources", UriKind.Relative), HrSource("hr_blank", "version: 1\nsource: hr_blank\n"));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var source = await created.Content.ReadFromJsonAsync<JsonElement>();
        var id = source.GetProperty("id").GetString();

        var suggestions = await Post(client, $"/api/sources/{id}/suggestions");
        var draft = suggestions.GetProperty("draftYaml").GetString();

        var saved = await client.PutAsJsonAsync(new Uri($"/api/sources/{id}", UriKind.Relative), new
        {
            name = "hr_blank",
            kind = "csv",
            settings = source.GetProperty("settings"),
            mappingYaml = draft,
            scheduleMinutes = 60,
            enabled = true,
        });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var stored = await client.GetFromJsonAsync<JsonElement>(new Uri($"/api/sources/{id}", UriKind.Relative));
        Assert.Contains("norm_email(work_email)", stored.GetProperty("mappingYaml").GetString(), StringComparison.Ordinal);

        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync(new Uri($"/api/sources/{id}", UriKind.Relative))).StatusCode);
    }

    private static async Task<JsonElement> Post(HttpClient client, string url)
    {
        var response = await client.PostAsync(new Uri(url, UriKind.Relative), null);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }
}
