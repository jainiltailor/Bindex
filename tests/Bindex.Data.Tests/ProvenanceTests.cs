using Bindex.Core.Model;
using Bindex.Data.Queries;
using Bindex.Data.Sync;
using Microsoft.EntityFrameworkCore;

namespace Bindex.Data.Tests;

public class ProvenanceTests
{
    [PostgresFact]
    public async Task EveryEntityEdgeAndGrantCanSayWhereItCameFrom()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.CreateContext();
        var (identities, links) = await DemoSnapshots.BuildAsync(day2: false);
        await new SnapshotApplier(db, new AuditLog(db)).ApplyAsync(identities, links, DemoSnapshots.Day1);
        var provenance = new ProvenanceQueries(db);

        // Every entity has at least one source row behind it.
        var withoutSource = await db.Entities.Where(e => !db.Evidence.Any(x => x.OwnerKind == SubjectKind.Entity && x.OwnerId == e.Id)).CountAsync();
        Assert.Equal(0, withoutSource);

        // A re-registered camera shows both of its rows in the camera operations table.
        var reRegistered = DemoSnapshots.Estate.Cameras.First(c => c.Name.EndsWith("-OLD", StringComparison.Ordinal));
        var deviceId = await new GraphQueries(db).FindEntityIdAsync(EntityType.Device, reRegistered.Mac);
        Assert.NotNull(deviceId);
        var rows = await provenance.GetEntitySourcesAsync(deviceId.Value);
        Assert.Equal(2, rows.Count(r => r.Source == "camera_ops"));

        // Every edge and grant has evidence.
        var edgesWithout = await db.Edges.Where(e => !db.Evidence.Any(x => x.OwnerKind == SubjectKind.Edge && x.OwnerId == e.Id)).CountAsync();
        var grantsWithout = await db.Grants.Where(g => !db.Evidence.Any(x => x.OwnerKind == SubjectKind.Grant && x.OwnerId == g.Id)).CountAsync();
        Assert.Equal(0, edgesWithout);
        Assert.Equal(0, grantsWithout);

        var edge = await db.Edges.FirstAsync();
        var why = await provenance.GetEdgeAsync(edge.Id);
        Assert.NotNull(why);
        Assert.NotEmpty(why.Evidence);
        Assert.Equal(edge.Derivation, why.Derivation);

        // Sources seen only in mapped data are recorded as unregistered and stay disabled.
        Assert.All(await db.Sources.ToListAsync(), s =>
        {
            Assert.Equal(Store.SourceSystem.UnregisteredKind, s.Kind);
            Assert.False(s.Enabled);
        });
    }

    [PostgresFact]
    public async Task ApplyingAgainWritesNoNewProvenance()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.CreateContext();
        var (identities, links) = await DemoSnapshots.BuildAsync(day2: false);
        var applier = new SnapshotApplier(db, new AuditLog(db));
        await applier.ApplyAsync(identities, links, DemoSnapshots.Day1);
        var records = await db.SourceRecords.CountAsync();
        var evidence = await db.Evidence.CountAsync();

        await applier.ApplyAsync(identities, links, DemoSnapshots.Day1.AddHours(1));

        Assert.Equal(records, await db.SourceRecords.CountAsync());
        Assert.Equal(evidence, await db.Evidence.CountAsync());
    }
}
