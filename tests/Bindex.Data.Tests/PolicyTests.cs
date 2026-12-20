using Bindex.Data.Policies;
using Bindex.Data.Sync;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Bindex.Data.Tests;

public class PolicyTests
{
    [PostgresFact]
    public async Task FlagsLeaversUnassignedDevicesAndUnapprovedModels()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.CreateContext();
        var (identities, links) = await DemoSnapshots.BuildAsync(day2: false);
        await new SnapshotApplier(db, new AuditLog(db)).ApplyAsync(identities, links, DemoSnapshots.Day1);

        var options = new PolicyOptions();
        options.ApprovedModels.Add("person-detection@3.2");
        var matches = await new PolicyEvaluator(db, Options.Create(options)).MatchAsync();

        var estate = DemoSnapshots.Estate;
        // Every leaver stays in "All Staff", so every leaver is flagged.
        Assert.Equal(estate.People.Count(p => p.IsLeaver), matches.Count(m => m.RuleId == PolicyEvaluator.LeaverAccess));

        // Every active device not running person-detection 3.2 is flagged.
        Assert.Contains(matches, m => m.RuleId == PolicyEvaluator.UnapprovedModel);
        Assert.DoesNotContain(matches, m => m.RuleId == PolicyEvaluator.UnapprovedModel && m.Message.Contains("person-detection@3.2", StringComparison.Ordinal));

        // Cameras registered without an operator are unassigned.
        Assert.Contains(matches, m => m.RuleId == PolicyEvaluator.UnassignedDevice);
        Assert.All(matches.Where(m => m.RuleId == PolicyEvaluator.UnassignedDevice), m => Assert.Equal("low", m.Severity));
    }

    [PostgresFact]
    public async Task FindingsOpenRefreshAndResolveAcrossSyncs()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.CreateContext();
        var applier = new SnapshotApplier(db, new AuditLog(db));
        var evaluator = new PolicyEvaluator(db, Options.Create(new PolicyOptions { UnassignedDevices = false }));

        var (d1i, d1l) = await DemoSnapshots.BuildAsync(day2: false);
        await applier.ApplyAsync(d1i, d1l, DemoSnapshots.Day1);
        var first = await evaluator.EvaluateAsync(DemoSnapshots.Day1);
        var again = await evaluator.EvaluateAsync(DemoSnapshots.Day1.AddHours(1));

        var (d2i, d2l) = await DemoSnapshots.BuildAsync(day2: true);
        await applier.ApplyAsync(d2i, d2l, DemoSnapshots.Day2);
        var day2 = await evaluator.EvaluateAsync(DemoSnapshots.Day2);

        Assert.NotEmpty(first.New);
        Assert.Empty(again.New);
        Assert.Equal(first.New.Count, again.StillOpen);
        // Day 2 adds three new leavers who still hold access.
        Assert.Equal(DemoSnapshots.Estate.Day2.NewLeaverEmployeeIds.Count, day2.New.Count);
        Assert.Equal(first.New.Count + day2.New.Count, await db.PolicyFindings.CountAsync(f => f.ResolvedAt == null));
    }

    [PostgresFact]
    public async Task ResolvesFindingsWhenTheRuleIsSwitchedOff()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.CreateContext();
        var (identities, links) = await DemoSnapshots.BuildAsync(day2: false);
        await new SnapshotApplier(db, new AuditLog(db)).ApplyAsync(identities, links, DemoSnapshots.Day1);
        await new PolicyEvaluator(db, Options.Create(new PolicyOptions())).EvaluateAsync(DemoSnapshots.Day1);

        var off = await new PolicyEvaluator(db, Options.Create(new PolicyOptions { LeaverAccess = false, UnassignedDevices = false }))
            .EvaluateAsync(DemoSnapshots.Day1.AddHours(1));

        Assert.True(off.Resolved > 0);
        Assert.Equal(0, await db.PolicyFindings.CountAsync(f => f.ResolvedAt == null));
    }
}
