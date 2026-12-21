using Bindex.Data.Sync;
using Microsoft.EntityFrameworkCore;

namespace Bindex.Data.Tests;

public class BulkInsertTests
{
    [PostgresFact]
    public async Task CopyWritesExactlyWhatInsertsWould()
    {
        await using var bulkDatabase = await TestDatabase.CreateAsync();
        await using var plainDatabase = await TestDatabase.CreateAsync();
        await using var bulk = bulkDatabase.CreateContext();
        await using var plain = plainDatabase.CreateContext();
        var (identities, links) = await DemoSnapshots.BuildAsync(day2: false);

        await new SnapshotApplier(bulk, new AuditLog(bulk)) { BulkInsertThreshold = 1 }.ApplyAsync(identities, links, DemoSnapshots.Day1);
        await new SnapshotApplier(plain, new AuditLog(plain)) { BulkInsertThreshold = int.MaxValue }.ApplyAsync(identities, links, DemoSnapshots.Day1);

        Assert.Equal(await plain.Entities.CountAsync(), await bulk.Entities.CountAsync());
        Assert.Equal(await plain.EntityVersions.CountAsync(), await bulk.EntityVersions.CountAsync());
        Assert.Equal(await plain.Edges.CountAsync(), await bulk.Edges.CountAsync());
        Assert.Equal(await plain.Grants.CountAsync(), await bulk.Grants.CountAsync());
        Assert.Equal(await plain.SourceRecords.CountAsync(), await bulk.SourceRecords.CountAsync());
        Assert.Equal(await plain.Evidence.CountAsync(), await bulk.Evidence.CountAsync());
        Assert.Equal(await plain.AuditEvents.CountAsync(), await bulk.AuditEvents.CountAsync());

        // Same content: identical attribute JSON and identical audit hashes in the same order.
        var plainAttributes = await plain.EntityVersions.OrderBy(v => v.DisplayName).ThenBy(v => v.Attributes).Select(v => v.DisplayName + v.Attributes).ToListAsync();
        var bulkAttributes = await bulk.EntityVersions.OrderBy(v => v.DisplayName).ThenBy(v => v.Attributes).Select(v => v.DisplayName + v.Attributes).ToListAsync();
        Assert.Equal(plainAttributes, bulkAttributes);
        Assert.True((await new AuditLog(bulk).VerifyAsync()).IsValid);

        // A later ordinary sync on top of a bulk load behaves normally.
        var (day2Identities, day2Links) = await DemoSnapshots.BuildAsync(day2: true);
        var day2 = await new SnapshotApplier(bulk, new AuditLog(bulk)).ApplyAsync(day2Identities, day2Links, DemoSnapshots.Day2);
        Assert.Equal(5, day2.EntitiesRemoved);
        Assert.True((await new AuditLog(bulk).VerifyAsync()).IsValid);
    }
}
