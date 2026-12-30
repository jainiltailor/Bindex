using Bindex.Connectors;
using Bindex.Core.Mapping;
using Bindex.Core.Model;
using Bindex.Core.Resolution;

namespace Bindex.Core.Tests.Resolution;

public class IdentityResolverTests
{
    private static readonly SurvivorshipPolicy HrFirst = new() { SourcePriority = ["hr", "cameras"] };

    [Fact]
    public void TrustedSourceWinsWhenBothHaveAValue()
    {
        var result = IdentityResolver.Resolve(
        [
            Record("cameras", "Site Ops (old)"),
            Record("hr", "Site Operations"),
        ], HrFirst);

        Assert.Equal("Site Operations", Assert.Single(result.Entities).Attributes["department"]);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void BlankValueFromTrustedSourceFallsBackToAnotherSource(string? blank)
    {
        var result = IdentityResolver.Resolve(
        [
            Record("hr", blank),
            Record("cameras", "Site Operations"),
        ], HrFirst);

        Assert.Equal("Site Operations", Assert.Single(result.Entities).Attributes["department"]);
    }

    [Fact]
    public void RecordsWithDifferentKeysAreNeverMerged()
    {
        var result = IdentityResolver.Resolve(
        [
            Record("hr", "A", key: "ann@x.co"),
            Record("hr", "A", key: "anne@x.co"),
        ]);

        Assert.Equal(2, result.Entities.Count);
    }

    private static MappedEntity Record(string source, string? department, string key = "priya.patel@bindex-demo.co.uk") =>
        new(
            EntityType.User,
            key,
            new Dictionary<string, string>(),
            key,
            "active",
            new Dictionary<string, string?> { ["department"] = department },
            new SourceRowRef(source, new SourceObjectRef(null, "people"), key));
}
