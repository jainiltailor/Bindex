using Bindex.Data.Store;
using Bindex.DemoEstate;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace Bindex.Pipeline.Tests;

public class LinkDiscoveryTests
{
    [PostgresFact]
    public async Task FindsHiddenLinksAcrossRealSources()
    {
        await using var storeDb = await ScratchDatabase.CreateAsync("bindex_store");
        await using var accessDb = await ScratchDatabase.CreateAsync("bindex_src");
        await accessDb.ExecuteAsync(await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "TestData", "access_control.postgres.sql")));
        await using var store = storeDb.CreateStoreContext();
        await store.Database.MigrateAsync();
        store.Sources.AddRange(
            new SourceSystem
            {
                Id = Guid.NewGuid(), Name = "hr_export", Kind = "csv", CreatedAt = DateTimeOffset.UtcNow,
                Settings = $$"""{"path":{{System.Text.Json.JsonSerializer.Serialize(Path.Combine(AppContext.BaseDirectory, "TestData", "hr_export.csv"))}},"key_columns":["employee_id"]}""",
                MappingYaml = DemoRows.MappingYaml("hr_export.yaml"),
            },
            new SourceSystem
            {
                Id = Guid.NewGuid(), Name = "access_control", Kind = "postgres", CreatedAt = DateTimeOffset.UtcNow.AddSeconds(1),
                ConnectionRef = "Sources:access_control", MappingYaml = DemoRows.MappingYaml("access_control.yaml"),
            },
            new SourceSystem
            {
                Id = Guid.NewGuid(), Name = "broken", Kind = "postgres", CreatedAt = DateTimeOffset.UtcNow.AddSeconds(2),
                ConnectionRef = "Sources:not_set",
            });
        await store.SaveChangesAsync();
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Sources:access_control"] = accessDb.ConnectionString })
            .Build();

        var result = await new LinkDiscovery(store, new ConnectorFactory(configuration)).RunAsync();

        Assert.Equal(["hr_export", "access_control"], result.SourcesScanned);
        Assert.Contains("broken", result.Failures.Keys);
        var logins = Assert.Single(result.Suggestions, s => s.Dependent.ToString() == "access_control:ac.group_members.member_login");
        Assert.Equal("hr_export:hr_export.ad_login", logins.Referenced.ToString());
        Assert.Equal(1.0, logins.Containment);
        Assert.Contains(result.Suggestions, s => s.Dependent.ToString() == "access_control:ac.group_members.group_name"
            && s.Referenced.ToString() == "access_control:ac.groups.group_name");
    }
}
