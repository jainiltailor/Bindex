using Bindex.Core.Model;
using Bindex.Data.Store;
using Bindex.Data.Sync;
using Microsoft.EntityFrameworkCore;

namespace Bindex.Data.Tests;

public class AuditChainTests
{
    private static readonly DateTimeOffset At = new(2026, 1, 5, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void FieldBoundariesCannotBeShiftedToForgeAHash()
    {
        // Same characters overall, split differently between event type and actor.
        var original = Event("entity.updated", actor: "ops\nadmin");
        var shifted = Event("entity.updated\nops", actor: "admin");

        Assert.NotEqual(AuditLog.ComputeHash(original), AuditLog.ComputeHash(shifted));
    }

    [Fact]
    public void MissingAndEmptyValuesHashDifferently()
    {
        Assert.NotEqual(AuditLog.ComputeHash(Event("x", actor: null)), AuditLog.ComputeHash(Event("x", actor: string.Empty)));
    }

    [Fact]
    public void HashIsStableForTheSameContent()
    {
        Assert.Equal(AuditLog.ComputeHash(Event("x", actor: "a")), AuditLog.ComputeHash(Event("x", actor: "a")));
    }

    [PostgresFact]
    public async Task VerifyReportsTheHeadAndAcceptsAMatchingExpectedHead()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.CreateContext();
        var log = new AuditLog(db);
        await log.AppendAsync(Drafts(5), At);

        var first = await log.VerifyAsync();
        Assert.True(first.IsValid);
        Assert.NotNull(first.Head);
        Assert.Equal(64, first.Head.Hash.Length);

        await log.AppendAsync(Drafts(3), At.AddMinutes(1));
        var later = await log.VerifyAsync(first.Head);

        Assert.True(later.IsValid);
        Assert.Equal(8, later.EventsChecked);
        Assert.NotEqual(first.Head.EventId, later.Head!.EventId);
    }

    [PostgresFact]
    public async Task RemovingTheNewestEventsIsDetectedAgainstARecordedHead()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.CreateContext();
        var log = new AuditLog(db);
        await log.AppendAsync(Drafts(6), At);
        var recorded = (await log.VerifyAsync()).Head!;

        // Cutting the tail leaves a chain that is internally valid...
        await db.Database.ExecuteSqlAsync($"DELETE FROM audit_events WHERE id > {recorded.EventId - 2}");
        Assert.True((await log.VerifyAsync()).IsValid);

        // ...but not against the head recorded earlier.
        var result = await log.VerifyAsync(recorded);
        Assert.False(result.IsValid);
        Assert.Equal(ChainProblem.HeadMissing, result.Problem);
        Assert.Equal(recorded.EventId, result.FirstBrokenEventId);
    }

    [PostgresFact]
    public async Task RewritingHistoryIsDetectedAgainstARecordedHead()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.CreateContext();
        var log = new AuditLog(db);
        await log.AppendAsync(Drafts(4), At);
        var recorded = (await log.VerifyAsync()).Head!;

        // Rewrite every event and recompute every hash: the chain is consistent again, but its head changed.
        var previous = AuditLog.GenesisHash;
        foreach (var audit in await db.AuditEvents.OrderBy(e => e.Id).ToListAsync())
        {
            audit.EventType = "forged." + audit.EventType;
            audit.PreviousHash = previous;
            audit.Hash = AuditLog.ComputeHash(audit);
            previous = audit.Hash;
        }

        await db.SaveChangesAsync();
        Assert.True((await log.VerifyAsync()).IsValid);

        var result = await log.VerifyAsync(recorded);
        Assert.False(result.IsValid);
        Assert.Equal(ChainProblem.HeadMismatch, result.Problem);
    }

    [PostgresFact]
    public async Task ProblemSaysWhetherAnEventWasEditedOrRemoved()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.CreateContext();
        var log = new AuditLog(db);
        var events = await log.AppendAsync(Drafts(5), At);

        await db.Database.ExecuteSqlAsync($"UPDATE audit_events SET event_type = 'forged' WHERE id = {events[1].Id}");
        Assert.Equal(ChainProblem.HashMismatch, (await log.VerifyAsync()).Problem);

        await db.Database.ExecuteSqlAsync($"DELETE FROM audit_events WHERE id = {events[1].Id}");
        var removed = await log.VerifyAsync();
        Assert.Equal(ChainProblem.LinkMismatch, removed.Problem);
        Assert.Equal(events[2].Id, removed.FirstBrokenEventId);
    }

    private static List<AuditEventDraft> Drafts(int count) =>
        Enumerable.Range(0, count)
            .Select(i => new AuditEventDraft($"entity.added.{i}", SubjectKind.Entity, Guid.NewGuid(), null, $"{{\"n\":{i}}}", At))
            .ToList();

    private static AuditEvent Event(string eventType, string? actor) => new()
    {
        OccurredAt = At,
        ObservedAt = At,
        Channel = AuditChannel.Observed,
        EventType = eventType,
        SubjectKind = SubjectKind.Entity,
        SubjectId = Guid.Empty,
        Before = null,
        After = "{\"a\":1}",
        Actor = actor,
        PreviousHash = AuditLog.GenesisHash,
    };
}
