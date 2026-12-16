using Bindex.Core.Model;
using Bindex.Core.Tests.Mapping;

namespace Bindex.Core.Tests.Resolution;

public class DemoResolutionTests
{
    [Fact]
    public async Task ResolvesTheExpectedNumberOfEntities()
    {
        var (identities, _, _) = await DemoPipeline.GetAsync();

        int Count(EntityType type) => identities.Entities.Count(e => e.Type == type);
        Assert.Equal(200, Count(EntityType.User));
        Assert.Equal(503, Count(EntityType.Device));
        Assert.Equal(6, Count(EntityType.Application));
        Assert.Equal(9, Count(EntityType.Group));
        Assert.Equal(5, Count(EntityType.Resource)); // 4 sites plus "all sites"
    }

    [Fact]
    public async Task ReportsEverySerialTypoAsAConflict()
    {
        var (identities, _, _) = await DemoPipeline.GetAsync();

        Assert.Equal(3, identities.Conflicts.Count);
        Assert.All(identities.Conflicts, c =>
        {
            Assert.Equal(EntityType.Device, c.Type);
            Assert.Equal("serial", c.MatchName);
            Assert.Equal(2, c.Keys.Count);
        });
    }

    [Fact]
    public async Task ReRegistrationsMergeIntoTheLiveDevice()
    {
        var (identities, _, _) = await DemoPipeline.GetAsync();
        var duplicate = DemoFiles.Estate.Cameras.First(c => c.Name.EndsWith("-OLD", StringComparison.Ordinal));
        var original = DemoFiles.Estate.Cameras.First(c => c.Mac == duplicate.Mac && c.CameraId != duplicate.CameraId);

        var device = identities.Find(EntityType.Device, duplicate.Mac)!;

        Assert.Equal(2, device.Origins.Count);
        Assert.Equal(original.Name, device.DisplayName);
        Assert.Equal(original.IsActive ? "active" : "retired", device.Status);
    }

    [Fact]
    public async Task SitesNamedByTwoSourcesBecomeOneEntity()
    {
        var (identities, _, _) = await DemoPipeline.GetAsync();

        var site = identities.Find(EntityType.Resource, "site:NTG-01")!;

        Assert.Equal(["access_control", "camera_ops"], site.Origins.Select(o => o.Source).Distinct().Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task ResolvedLinksMatchTheGroundTruthExactly()
    {
        var (_, links, _) = await DemoPipeline.GetAsync();
        var truth = Bindex.DemoEstate.Writers.GroundTruthLinks(DemoFiles.Estate)
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Skip(1)
            .Select(l => l.Split(','))
            .Select(p => p[0] == "GRANT" ? $"GRANT|{p[2]}|{p[5]}|{p[4]}" : $"{p[0]}|{p[2]}|{p[4]}")
            .ToHashSet();

        var resolved = links.Relationships.Select(r => $"{r.Type}|{r.From.Key}|{r.To.Key}")
            .Concat(links.Grants.Select(g => $"GRANT|{g.Principal.Key}|{g.Privilege}|{g.Resource.Key}"))
            .ToHashSet();

        Assert.Empty(truth.Except(resolved));
        Assert.Empty(resolved.Except(truth));
        Assert.Empty(links.Review);
    }

    [Fact]
    public async Task LinksFoundThroughMatchKeysCarryLowerConfidence()
    {
        var (_, links, _) = await DemoPipeline.GetAsync();

        Assert.All(links.Relationships.Where(r => r.Type == "RUNS"), r => Assert.Equal(Confidence.Certain, r.Confidence));
        Assert.All(links.Relationships.Where(r => r.Type == "MEMBER_OF" && r.From.Type == EntityType.User),
            r => Assert.Equal(new Confidence(0.95), r.Confidence));
        Assert.All(links.Grants, g => Assert.Equal(LinkDerivation.Explicit, g.Derivation));
    }

    [Fact]
    public async Task EveryLinkKeepsItsEvidence()
    {
        var (_, links, _) = await DemoPipeline.GetAsync();

        Assert.All(links.Relationships, r => Assert.NotEmpty(r.Evidence));
        var reRegistered = links.Relationships.Where(r => r.Type == "RUNS" && r.Evidence.Count == 2).ToList();
        Assert.Equal(4, reRegistered.Count);
    }
}
