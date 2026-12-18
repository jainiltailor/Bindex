using Bindex.Core.Discovery;
using Bindex.Core.Tests.Mapping;
using Bindex.DemoEstate;

namespace Bindex.Core.Tests.Discovery;

public class InclusionDependencyFinderTests
{
    private static async Task<IReadOnlyList<LinkSuggestion>> DemoSuggestionsAsync()
    {
        var columns = new List<ColumnValues>();
        columns.AddRange(await ColumnValueCollector.CollectAsync("camera_ops", DemoRows.AsAsync(DemoRows.Cameras(DemoFiles.Estate))));
        columns.AddRange(await ColumnValueCollector.CollectAsync("hr_export", DemoRows.AsAsync(DemoRows.HrExport(DemoFiles.Estate))));
        foreach (var group in DemoRows.AccessControl(DemoFiles.Estate).GroupBy(r => r.Source))
        {
            columns.AddRange(await ColumnValueCollector.CollectAsync("access_control", DemoRows.AsAsync(group)));
        }

        return InclusionDependencyFinder.Find(columns);
    }

    private static bool Has(IReadOnlyList<LinkSuggestion> suggestions, string dependent, string referenced) =>
        suggestions.Any(s => s.Dependent.ToString() == dependent && s.Referenced.ToString() == referenced);

    [Fact]
    public async Task FindsTheHiddenLinksBetweenTheDemoSources()
    {
        var suggestions = await DemoSuggestionsAsync();

        // Across sources: the joins the demo estate deliberately leaves undeclared.
        Assert.True(Has(suggestions, "camera_ops:cam.Cameras.OperatorEmail", "hr_export:hr_export.work_email"));
        Assert.True(Has(suggestions, "access_control:ac.group_members.member_login", "hr_export:hr_export.ad_login"));
        Assert.True(Has(suggestions, "access_control:ac.grants.principal_ref", "hr_export:hr_export.ad_login"));
        // Within a source.
        Assert.True(Has(suggestions, "access_control:ac.group_members.group_name", "access_control:ac.groups.group_name"));
        Assert.True(Has(suggestions, "hr_export:hr_export.manager_id", "hr_export:hr_export.employee_id") is false); // same object: never suggested
    }

    [Fact]
    public async Task PerfectMatchesComeFirstAndPartialOnesShowWhatIsMissing()
    {
        var suggestions = await DemoSuggestionsAsync();

        var email = suggestions.Single(s => s.Dependent.Column == "OperatorEmail" && s.Referenced.Column == "work_email");
        Assert.Equal(1.0, email.Containment);
        Assert.Empty(email.UnmatchedExamples);

        var principals = suggestions.Single(s => s.Dependent.Column == "principal_ref" && s.Referenced.Column == "ad_login");
        Assert.InRange(principals.Containment, 0.8, 0.99); // group names are principals too
        Assert.NotEmpty(principals.UnmatchedExamples);
        Assert.True(suggestions.ToList().IndexOf(email) < suggestions.ToList().IndexOf(principals));
    }

    [Fact]
    public void IgnoresAccidentalOverlapOfSmallNumbers()
    {
        ColumnValues Numbers(string obj, string column, int count) =>
            new(new ColumnRef("s", obj, column), Enumerable.Range(1, count).Select(i => i.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToHashSet(), count, 0);

        var suggestions = InclusionDependencyFinder.Find([Numbers("grants", "grant_id", 57), Numbers("cameras", "CameraId", 507), Numbers("orders", "camera_id", 40)]);

        Assert.DoesNotContain(suggestions, s => s.Dependent.Column == "grant_id");
        Assert.Contains(suggestions, s => s.Dependent.Column == "camera_id" && s.Referenced.Column == "CameraId");
    }

    [Fact]
    public void OnlyUniqueColumnsCanBeReferenced()
    {
        var dependent = new ColumnValues(new ColumnRef("a", "t1", "code"), new HashSet<string> { "AAA", "BBB", "CCC", "DDD", "EEE" }, 5, 0);
        var notUnique = new ColumnValues(new ColumnRef("b", "t2", "code"), new HashSet<string> { "AAA", "BBB", "CCC", "DDD", "EEE" }, 9, 0);

        Assert.DoesNotContain(InclusionDependencyFinder.Find([dependent, notUnique]), s => s.Referenced == notUnique.Column);
    }
}
