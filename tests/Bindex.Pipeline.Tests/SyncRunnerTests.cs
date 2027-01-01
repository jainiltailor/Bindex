using Bindex.Pipeline.Alerts;
using Bindex.Data;
using Bindex.Data.Store;
using Bindex.Data.Sync;
using Bindex.DemoEstate;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Bindex.Data.Policies;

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
    [PostgresFact]
    public async Task NewPolicyFindingsArePostedToTheWebhookOnce()
    {
        using var hook = new WebhookCatcher();
        await using var env = await Environment.CreateAsync(policyOptions: new PolicyOptions { WebhookUrl = hook.Url });

        await env.RunAsync();
        env.Clock.Now = Start.AddHours(2);
        await env.RunAsync();

        // HR marks some people as leavers whose group memberships were never removed.
        var body = Assert.Single(hook.Bodies);
        Assert.Contains("leaver-holds-access", body, StringComparison.Ordinal);
        var open = await env.Store.PolicyFindings.Where(f => f.ResolvedAt == null).ToListAsync();
        Assert.NotEmpty(open);
        Assert.All(open, f => Assert.Equal(PolicyEvaluator.LeaverAccess, f.RuleId));
    }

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

        private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(5) };

        public static async Task<Environment> CreateAsync(bool withSecret = true, PolicyOptions? policyOptions = null)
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
            var policies = new PolicyAlerts(
                new PolicyEvaluator(store, Options.Create(policyOptions ?? new PolicyOptions())),
                Options.Create(policyOptions ?? new PolicyOptions()),
                [new WebhookAlertChannel(Options.Create(policyOptions ?? new PolicyOptions()), Http)],
                NullLogger<PolicyAlerts>.Instance);
            var runner = new SyncRunner(store, new SnapshotApplier(store, new AuditLog(store)), new ReviewTracker(store), policies, new ConnectorFactory(configuration), clock, NullLogger<SyncRunner>.Instance);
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

/// <summary>A tiny local HTTP endpoint that records every request body it receives.</summary>
internal sealed class WebhookCatcher : IDisposable
{
    private readonly System.Net.HttpListener _listener = new();
    private readonly Task _loop;

    public WebhookCatcher()
    {
        var probe = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        probe.Start();
        var port = ((System.Net.IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        Url = $"http://127.0.0.1:{port}/hook/";
        _listener.Prefixes.Add(Url);
        _listener.Start();
        _loop = Task.Run(async () =>
        {
            while (_listener.IsListening)
            {
                System.Net.HttpListenerContext context;
                try
                {
                    context = await _listener.GetContextAsync();
                }
                catch (Exception ex) when (ex is System.Net.HttpListenerException or ObjectDisposedException or InvalidOperationException)
                {
                    return;
                }

                using (var reader = new StreamReader(context.Request.InputStream))
                {
                    Bodies.Add(await reader.ReadToEndAsync());
                }

                context.Response.StatusCode = 204;
                context.Response.Close();
            }
        });
    }

    public string Url { get; }

    public System.Collections.Concurrent.ConcurrentBag<string> Bodies { get; } = [];

    public void Dispose()
    {
        _listener.Stop();
        _listener.Close();
        _loop.Wait(TimeSpan.FromSeconds(2));
    }
}
