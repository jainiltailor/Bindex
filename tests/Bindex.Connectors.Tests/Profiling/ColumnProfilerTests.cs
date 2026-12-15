using Bindex.Connectors.Csv;
using Bindex.Connectors.Profiling;

namespace Bindex.Connectors.Tests.Profiling;

public class ColumnProfilerTests
{
    [Theory]
    [InlineData("Ava.Shah@Example.co.uk", ValuePattern.Email)]
    [InlineData("00:16:3E:AB:CD:EF", ValuePattern.MacAddress)]
    [InlineData("00-16-3e-ab-cd-ef", ValuePattern.MacAddress)]
    [InlineData("0016.3eab.cdef", ValuePattern.MacAddress)]
    [InlineData("10.11.1.2", ValuePattern.IPv4)]
    [InlineData("3f2a9c1e-5b7d-4e8a-9c21-7d4e5f6a8b90", ValuePattern.Uuid)]
    [InlineData("VC-123456", ValuePattern.SerialNumber)]
    [InlineData("vc-123456", ValuePattern.SerialNumber)]
    [InlineData("CORP\\jsmith", ValuePattern.DirectoryLogin)]
    [InlineData("2026-01-05", ValuePattern.Date)]
    [InlineData("42", ValuePattern.WholeNumber)]
    public void RecognisesPatterns(string value, ValuePattern expected)
    {
        Assert.Contains(expected, ColumnProfiler.Match(value));
    }

    [Theory]
    [InlineData("not an email")]
    [InlineData("10.11.1.300")]
    [InlineData("00:16:3E:AB:CD")]
    public void RejectsLookalikes(string value)
    {
        var patterns = ColumnProfiler.Match(value).ToList();

        Assert.DoesNotContain(ValuePattern.Email, patterns);
        Assert.DoesNotContain(ValuePattern.IPv4, patterns);
        Assert.DoesNotContain(ValuePattern.MacAddress, patterns);
    }

    [Fact]
    public void CountsNullsAndDistinctValuesIgnoringCaseAndSpaces()
    {
        var profile = ColumnProfiler.ProfileValues("email", ["a@x.com", "A@X.com ", null, "", "b@x.com"]);

        Assert.Equal(5, profile.RowCount);
        Assert.Equal(2, profile.NullCount);
        Assert.Equal(2, profile.DistinctCount);
        Assert.Equal(0.4, profile.NullRate, 3);
        Assert.Equal(ValuePattern.Email, profile.DominantPattern);
        Assert.False(profile.IsCandidateKey);
    }

    [Fact]
    public void FlagsCandidateKeys()
    {
        var profile = ColumnProfiler.ProfileValues("id", ["1", "2", "3"]);

        Assert.True(profile.IsCandidateKey);
        Assert.Equal(1.0, profile.DistinctRatio);
    }

    [Fact]
    public async Task ProfilesTheDemoHrExport()
    {
        var connector = new CsvConnector(new CsvConnectorOptions(TestData.PathOf("hr_export.csv"), ["employee_id"]));

        var profiles = await ColumnProfiler.ProfileAsync(
            connector.ExtractSnapshotAsync(connector.ObjectRef, new ExtractOptions(), CancellationToken.None));
        var byName = profiles.ToDictionary(p => p.Column);

        Assert.Equal(ValuePattern.Email, byName["work_email"].DominantPattern);
        Assert.Equal(1.0, byName["work_email"].DistinctRatio);
        Assert.True(byName["employee_id"].IsCandidateKey);
        Assert.Equal(ValuePattern.DirectoryLogin, byName["ad_login"].DominantPattern);
        Assert.True(byName["leave_date"].NullRate > 0.5);
        Assert.True(byName["department"].DistinctRatio < 0.1);
    }

    [Fact]
    public async Task StopsAtTheRowLimit()
    {
        var connector = new CsvConnector(new CsvConnectorOptions(TestData.PathOf("hr_export.csv")));

        var profiles = await ColumnProfiler.ProfileAsync(
            connector.ExtractSnapshotAsync(connector.ObjectRef, new ExtractOptions(), CancellationToken.None), maxRows: 25);

        Assert.All(profiles, p => Assert.Equal(25, p.RowCount));
    }
}
