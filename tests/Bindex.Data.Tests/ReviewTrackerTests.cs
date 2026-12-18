using Bindex.Data.Store;
using Bindex.Data.Sync;
using Microsoft.EntityFrameworkCore;

namespace Bindex.Data.Tests;

public class ReviewTrackerTests
{
    private static readonly DateTimeOffset T1 = new(2026, 1, 5, 9, 0, 0, TimeSpan.Zero);

    [PostgresFact]
    public async Task TracksItemsAcrossSyncs()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.CreateContext();
        var tracker = new ReviewTracker(db);
        var conflict = new ReviewCandidate(ReviewKinds.MatchConflict, "Device serial 'VC-1' is claimed by a, b");
        var missing = new ReviewCandidate(ReviewKinds.UnresolvedEndpoint, "no entity for User:x", "hr", "people", "7");

        var first = await tracker.RecordAsync([conflict, missing], T1);
        Assert.Equal(new ReviewRecordReport(2, 0, 0), first);

        // A person dismisses the conflict; the missing link gets fixed at the source.
        var stored = await db.ReviewItems.SingleAsync(r => r.Kind == ReviewKinds.MatchConflict);
        stored.Status = ReviewStatus.Dismissed;
        await db.SaveChangesAsync();

        var second = await tracker.RecordAsync([conflict], T1.AddDays(1));
        Assert.Equal(new ReviewRecordReport(0, 0, 1), second);
        Assert.Equal(ReviewStatus.Dismissed, (await db.ReviewItems.SingleAsync(r => r.Kind == ReviewKinds.MatchConflict)).Status);
        Assert.Equal(ReviewStatus.Resolved, (await db.ReviewItems.SingleAsync(r => r.Kind == ReviewKinds.UnresolvedEndpoint)).Status);

        // The missing link comes back: its item reopens rather than duplicating.
        var third = await tracker.RecordAsync([conflict, missing], T1.AddDays(2));
        Assert.Equal(1, third.Opened);
        Assert.Equal(2, await db.ReviewItems.CountAsync());
    }

    [Fact]
    public void SameProblemHasTheSameFingerprint()
    {
        var a = new ReviewCandidate("k", "d", "s", "o", "1");

        Assert.Equal(a.Fingerprint, (a with { }).Fingerprint);
        Assert.NotEqual(a.Fingerprint, (a with { RowKey = "2" }).Fingerprint);
    }
}
