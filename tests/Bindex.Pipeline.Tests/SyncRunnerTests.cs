using Bindex.Data;
using Bindex.Data.Store;
using Bindex.Data.Sync;
using Bindex.DemoEstate;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bindex.Pipeline.Tests;

public class SyncRunnerTests
{
    private static readonly DateTimeOffset Start = new(2026, 1, 5, 9, 0, 0, TimeSpan.Zero);

    [PostgresFact]
    public async Task SyncsRealSourcesThenChangesNothingTheSecondTime()
    {
        await using var env = await Environment.CreateAsync();

        var first = await env.RunAsync();
        env.Clock.Now = Start.AddHours(2);
        var second = await env.RunAsync();

        Assert.True(first.Applied, first.SkippedReason);
        Assert.Equal(200 + 9 + 5, first.Report!.EntitiesAdded); // users, groups, sites
        Assert.All(first.Sources, s => Assert.Equal(SourceStatus.Ok, s.Status));
        Assert.Equal(200, first.Sources.Single(s => s.Source == "hr_export").Rows);
        Assert.True(first.ReviewItems > 0); // camera grants: no camera source is connected in this test
        Assert.True(second.Applied);
        Assert.True(second.Report!.NothingChanged);
        Assert.True((await new AuditLog(env.Store).VerifyAsync()).IsValid);
    }

    [PostgresFact]
    public async Task RenamedMappedColumnPausesTheSourceAndAppliesNothing()
    {
        await using var env = await Environment.CreateAsync();
        await env.RunAsync();
        var eventsBefore = await env.Store.AuditEvents.CountAsync();

        await env.AccessDb.ExecuteAsync("ALTER TABLE ac.groups RENAME COLUMN parent_group_name TO parent_name");
        var result = await env.RunAsync();

        Assert.False(result.Applied);
        var access = result.Sources.Single(s => s.Source == "access_control");
        Assert.Equal(SourceStatus.Paused, access.Status);
        Assert.Contains("parent_group_name", access.Message, StringComparison.Ordinal);
        Assert.Equal(eventsBefore, await env.Store.AuditEvents.CountAsync());
        Assert.Equal(0, await env.Store.Entities.CountAsync(e => e.RemovedAt != null));
    }

    [PostgresFact]
    public async Task RetypedMappedColumnPausesTheSourceUntilResumed()
    {
        await using var env = await Environment.CreateAsync();
        await env.RunAsync();

        await env.AccessDb.ExecuteAsync("ALTER TABLE ac.grants ALTER COLUMN privilege TYPE varchar(50)");
        var paused = await env.RunAsync();
        Assert.False(paused.Applied);
        Assert.Equal(SourceStatus.Paused, paused.Sources.Single(s => s.Source == "access_control").Status);

        // A person reviews the change and resumes the source; the new fingerprint is accepted.
        var source = await env.Store.Sources.SingleAsync(s => s.Name == "access_control");
        source.PausedReason = null;
        source.SchemaFingerprint = null;
        await env.Store.SaveChangesAsync();

        var resumed = await env.RunAsync();
        Assert.True(resumed.Applied, resumed.SkippedReason);
    }

    [PostgresFact]
    public async Task UnrelatedColumnChangesDoNotPause()
    {
        await using var env = await Environment.CreateAsync();
        await env.RunAsync();

        await env.AccessDb.ExecuteAsync("ALTER TABLE ac.grants ADD COLUMN note text; ALTER TABLE ac.grants ALTER COLUMN granted_at TYPE timestamp");
        var result = await env.RunAsync();

        Assert.True(result.Applied, result.SkippedReason);
    }

    [PostgresFact]
    public async Task AFailingSourceBlocksTheWholeSync()
    {
        await using var env = await Environment.CreateAsync();
        await env.RunAsync();
        var hr = await env.Store.Sources.SingleAsync(s => s.Name == "hr_export");
        hr.Settings = """{"path":"/no/such/file.csv","key_columns":["employee_id"]}""";
        await env.Store.SaveChangesAsync();

        var result = await env.RunAsync();

        Assert.False(result.Applied);
        Assert.Equal(SourceStatus.Failed, result.Sources.Single(s => s.Source == "hr_export").Status);
        Assert.Equal(0, await env.Store.Entities.CountAsync(e => e.RemovedAt != null)); // nobody "left"
        Assert.NotNull((await env.Store.Sources.AsNoTracking().SingleAsync(s => s.Name == "hr_export")).LastError);
    }

    [PostgresFact]
    public async Task SourcesBecomeDueOnTheirSchedule()
    {
        await using var env = await Environment.CreateAsync();
        Assert.True(await env.Runner.IsDueAsync());

        await env.RunAsync();
        Assert.False(await env.Runner.IsDueAsync());

        env.Clock.Now = Start.AddMinutes(61);
        Assert.True(await env.Runner.IsDueAsync());
    }

    [PostgresFact]
    public async Task MissingConnectionSecretFailsClearly()
    {
        await using var env = await Environment.CreateAsync(withSecret: false);

        var result = await env.RunAsync();

        var access = result.Sources.Single(s => s.Source == "access_control");
        Assert.Equal(SourceStatus.Failed, access.Status);
        Assert.Contains("Sources__access_control", access.Message, StringComparison.Ordinal);
    }

    /// <summary>A canonical store, a demo access control database, the HR CSV, and a runner wired to them.</summary>
    private sealed class Environment : IAsyncDisposable
    {
        private Environment(ScratchDatabase storeDb, ScratchDatabase accessDb, BindexDbContext store, ManualClock clock, SyncRunner runner)
        {
            StoreDb = storeDb;
            AccessDb = accessDb;
            Store = store;
            Clock = clock;
            Runner = runner;
        }

        public ScratchDatabase StoreDb { get; }
        public ScratchDatabase AccessDb { get; }
        public BindexDbContext Store { get; }
        public ManualClock Clock { get; }
        public SyncRunner Runner { get; }

        public static async Task<Environment> CreateAsync(bool withSecret = true)
        {
            var storeDb = await ScratchDatabase.CreateAsync("bindex_store");
            var accessDb = await ScratchDatabase.CreateAsync("bindex_src");
            await accessDb.ExecuteAsync(await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "TestData", "access_control.postgres.sql")));

            var store = storeDb.CreateStoreContext();
            await store.Database.MigrateAsync();
            store.Sources.AddRange(
                new SourceSystem
                {
                    Id = Guid.NewGuid(), Name = "hr_export", Kind = "csv", CreatedAt = Start.AddMinutes(-2),
                    Settings = $$"""{"path":{{System.Text.Json.JsonSerializer.Serialize(Path.Combine(AppContext.BaseDirectory, "TestData", "hr_export.csv"))}},"key_columns":["employee_id"]}""",
                    MappingYaml = DemoRows.MappingYaml("hr_export.yaml"),
                },
                new SourceSystem
                {
                    Id = Guid.NewGuid(), Name = "access_control", Kind = "postgres", CreatedAt = Start.AddMinutes(-1),
                    ConnectionRef = "Sources:access_control",
                    MappingYaml = DemoRows.MappingYaml("access_control.yaml"),
                });
            await store.SaveChangesAsync();

            var configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(withSecret ? new Dictionary<string, string?> { ["Sources:access_control"] = accessDb.ConnectionString } : [])
                .Build();
            var clock = new ManualClock(Start);
            var runner = new SyncRunner(store, new SnapshotApplier(store, new AuditLog(store)), new ReviewTracker(store), new ConnectorFactory(configuration), clock, NullLogger<SyncRunner>.Instance);
            return new Environment(storeDb, accessDb, store, clock, runner);
        }

        public Task<SyncRunResult> RunAsync() => Runner.RunAsync();

        public async ValueTask DisposeAsync()
        {
            await Store.DisposeAsync();
            await StoreDb.DisposeAsync();
            await AccessDb.DisposeAsync();
        }
    }
}
