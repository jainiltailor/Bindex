using Bindex.Connectors;
using Bindex.Connectors.Profiling;
using Bindex.Core.Mapping;
using Bindex.Core.Model;
using Bindex.DemoEstate;

namespace Bindex.Core.Tests.Mapping;

public class MappingSuggesterTests
{
    private static async Task<ObjectSuggestion> SuggestFor(IEnumerable<SourceRow> rows, SourceObjectRef target)
    {
        var selected = rows.Where(r => r.Source == target).ToList();
        var profiles = await ColumnProfiler.ProfileAsync(DemoRows.AsAsync(selected));
        var sourceObject = new SourceObject(target, [], [], [], selected.Count);
        return MappingSuggester.Suggest(sourceObject, profiles);
    }

    [Fact]
    public async Task SuggestsUsersKeyedByEmailForTheHrExport()
    {
        var result = await SuggestFor(DemoRows.HrExport(DemoFiles.Estate), new SourceObjectRef(null, "hr_export"));

        var best = result.Suggestions[0];
        Assert.Equal(EntityType.User, best.Type);
        Assert.True(best.Confidence >= 0.8, $"confidence {best.Confidence}");
        Assert.Equal("norm_email(work_email)", best.Key.Expression);
        Assert.Contains(best.MatchKeys, m => m.Role == "login" && m.Expression == "norm_login(ad_login)");
        Assert.Contains(best.MatchKeys, m => m.Role == "employee_id" && m.Column == "employee_id");
        Assert.Equal("first_name + ' ' + last_name", best.DisplayName?.Expression);
        Assert.Equal("status", best.Status?.Column);
        Assert.Contains(best.Attributes, a => a.Column == "department");
        Assert.NotEmpty(best.Reasons);
    }

    [Fact]
    public async Task SuggestsDevicesKeyedByMacWithSerialAsMatchKeyForCameras()
    {
        var result = await SuggestFor(DemoRows.Cameras(DemoFiles.Estate), new SourceObjectRef("cam", "Cameras"));

        var best = result.Suggestions[0];
        Assert.Equal(EntityType.Device, best.Type);
        Assert.Equal("norm_mac(MacAddr)", best.Key.Expression);
        Assert.Contains(best.MatchKeys, m => m.Role == "serial" && m.Column == "CameraSerial");
        Assert.Contains(result.Suggestions, s => s.Type == EntityType.Application && s.Key.Expression.Contains("ModelVer", StringComparison.Ordinal));
    }

    [Fact]
    public async Task SuggestsGroupsForTheGroupsTable()
    {
        var result = await SuggestFor(DemoRows.AccessControl(DemoFiles.Estate), new SourceObjectRef("ac", "groups"));

        var best = result.Suggestions[0];
        Assert.Equal(EntityType.Group, best.Type);
        Assert.Equal("trim(group_name)", best.Key.Expression);
    }

    [Fact]
    public void SuggestsNothingForAColumnSetWithNoIdentifiers()
    {
        var profiles = new[]
        {
            ColumnProfiler.ProfileValues("comment", ["fine", "ok", "broken lens", "fine"]),
            ColumnProfiler.ProfileValues("score", ["1", "2", "3", "4"]),
        };

        var result = MappingSuggester.Suggest(new SourceObject(new SourceObjectRef(null, "notes"), [], [], [], 4), profiles);

        Assert.Empty(result.Suggestions);
    }

    [Fact]
    public void BracketsColumnNamesThatAreNotPlainIdentifiers()
    {
        Assert.Equal("work_email", MappingSuggester.Column("work_email"));
        Assert.Equal("[Work Email]", MappingSuggester.Column("Work Email"));
    }

    [Fact]
    public async Task DraftWrittenFromSuggestionsLoadsAndMatchesTheHandWrittenMapping()
    {
        var result = await SuggestFor(DemoRows.HrExport(DemoFiles.Estate), new SourceObjectRef(null, "hr_export"));
        var yaml = MappingDraftWriter.Write(
            MappingDraftWriter.ForEntities("hr_export", [result.Suggestions[0].ToRule(result.SourceObject)]), "Draft\nfor tests");

        Assert.StartsWith("# Draft\n# for tests\n", yaml, StringComparison.Ordinal);
        var loaded = MappingLoader.Load(yaml);
        Assert.True(loaded.Succeeded, string.Join("\n", loaded.Errors));

        // Applied to the same rows, the drafted mapping finds the same people as the hand-written one.
        var manual = DemoFiles.Load("hr_export.yaml");
        var rows = DemoRows.HrExport(DemoFiles.Estate).ToList();
        var draftedKeys = rows.SelectMany(r => MappingEngine.Apply(loaded.Mapping!, r).Entities).Select(e => e.Key).ToHashSet();
        var manualKeys = rows.SelectMany(r => MappingEngine.Apply(manual, r).Entities).Select(e => e.Key).ToHashSet();
        Assert.Equal(manualKeys, draftedKeys);
    }
}
