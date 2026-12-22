namespace Bindex.DemoEstate.Tests;

public class EstateGeneratorTests
{
    private static readonly Estate Estate = new EstateGenerator(new GeneratorOptions()).Generate();

    [Fact]
    public void SameSeedProducesIdenticalOutput()
    {
        var again = new EstateGenerator(new GeneratorOptions()).Generate();

        Assert.Equal(Writers.CameraOpsSqlServer(Estate), Writers.CameraOpsSqlServer(again));
        Assert.Equal(Writers.AccessControlPostgres(Estate), Writers.AccessControlPostgres(again));
        Assert.Equal(Writers.GroundTruthLinks(Estate), Writers.GroundTruthLinks(again));
    }

    [Fact]
    public void DifferentSeedProducesDifferentOutput()
    {
        var other = new EstateGenerator(new GeneratorOptions(Seed: 7)).Generate();

        Assert.NotEqual(Writers.HrExportCsv(Estate, day2: false), Writers.HrExportCsv(other, day2: false));
    }

    [Fact]
    public void ProducesExpectedCounts()
    {
        Assert.Equal(200, Estate.People.Count);
        Assert.Equal(507, Estate.Cameras.Count); // 500 + 4 re-registrations + 3 serial typos
        Assert.Equal(4, Estate.Sites.Count);
        Assert.Equal(6, Estate.Models.Count);
    }

    [Fact]
    public void EmailsAndLoginsAreUnique()
    {
        Assert.Equal(Estate.People.Count, Estate.People.Select(p => p.Email).Distinct().Count());
        Assert.Equal(Estate.People.Count, Estate.People.Select(p => p.AdLogin).Distinct().Count());
    }

    [Fact]
    public void ReRegistrationsShareAMacWithTheirOriginal()
    {
        var duplicates = Estate.Cameras.Where(c => c.Name.EndsWith("-OLD", StringComparison.Ordinal)).ToList();

        Assert.Equal(4, duplicates.Count);
        Assert.All(duplicates, d => Assert.Equal(2, Estate.Cameras.Count(c => c.Mac == d.Mac)));
    }

    [Fact]
    public void SerialTyposAreDifferentDevicesSharingASerial()
    {
        var clashes = Estate.Cameras
            .GroupBy(c => c.Serial)
            .Where(g => g.Select(c => c.Mac).Distinct().Count() > 1)
            .ToList();

        Assert.Equal(3, clashes.Count);
    }

    [Fact]
    public void DataIsDeliberatelyMessy()
    {
        Assert.Contains(Estate.Cameras, c => c.MacAsStored.Contains(':', StringComparison.Ordinal));
        Assert.Contains(Estate.Cameras, c => c.MacAsStored.Contains('-', StringComparison.Ordinal));
        Assert.Contains(Estate.Cameras, c => c.MacAsStored.Contains('.', StringComparison.Ordinal));
        Assert.Contains(Estate.People, p => p.HrEmail != p.Email);
        Assert.Contains(Estate.Cameras, c => c.OperatorEmailAsStored?.EndsWith(' ') == true);
        Assert.Contains(Estate.Memberships, m => !m.LoginAsStored.Any(char.IsLower));
        Assert.Contains(Estate.Memberships, m => !m.LoginAsStored.Any(char.IsUpper));
    }

    [Fact]
    public void EveryMacFormatNormalisesToTheCanonicalMac()
    {
        Assert.All(Estate.Cameras, c =>
        {
            var normalised = new string(c.MacAsStored.Where(char.IsAsciiHexDigit).ToArray()).ToLowerInvariant();
            Assert.Equal(c.Mac, normalised);
        });
    }

    [Fact]
    public void EveryGrantPrincipalAndResourceExists()
    {
        var logins = Estate.People.Select(p => p.AdLogin.ToUpperInvariant()).ToHashSet();
        var groups = Estate.Groups.Select(g => g.Name).ToHashSet();
        var serials = Estate.Cameras.Select(c => c.Serial.ToUpperInvariant()).ToHashSet();
        var sites = Estate.Sites.Select(s => s.Code).Append("*").ToHashSet();

        Assert.All(Estate.Grants, g =>
        {
            Assert.True(g.PrincipalType == "group" ? groups.Contains(g.PrincipalRef) : logins.Contains(g.PrincipalRef.ToUpperInvariant()));
            Assert.True(g.ResourceType == "site" ? sites.Contains(g.ResourceRef) : serials.Contains(g.ResourceRef.ToUpperInvariant()));
        });
    }

    [Fact]
    public void SomeLeaversStillHoldAccess()
    {
        var leaverLogins = Estate.People.Where(p => p.IsLeaver).Select(p => p.AdLogin.ToUpperInvariant()).ToHashSet();

        Assert.Contains(Estate.Grants, g => g.PrincipalType == "user" && leaverLogins.Contains(g.PrincipalRef.ToUpperInvariant()));
    }

    [Fact]
    public void Day2ChangesAreConsistent()
    {
        var ids = Estate.Cameras.Select(c => c.CameraId).ToHashSet();

        Assert.NotEmpty(Estate.Day2.ModelUpgrades);
        Assert.Equal(5, Estate.Day2.DeletedCameraIds.Count);
        Assert.All(Estate.Day2.DeletedCameraIds, id => Assert.Contains(id, ids));
        Assert.Empty(Estate.Day2.ModelUpgrades.Select(u => u.CameraId).Intersect(Estate.Day2.DeletedCameraIds));
        Assert.Equal(2, Estate.Day2.NewHires.Count);
    }

    [Fact]
    public void GroundTruthLinksCoverEveryRelationshipType()
    {
        var types = Writers.GroundTruthLinks(Estate)
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Skip(1)
            .Select(line => line.Split(',')[0])
            .ToHashSet();

        Assert.Equal(["ASSIGNED_TO", "GRANT", "LOCATED_AT", "MEMBER_OF", "RUNS"], types.Order());
    }

    [Fact]
    public void CsvFieldsWithTrailingSpacesAreQuoted()
    {
        var hr = Writers.HrExportCsv(Estate, day2: false);
        var lines = hr.Split('\n', StringSplitOptions.RemoveEmptyEntries);

        Assert.Equal(201, lines.Length);
        Assert.All(lines.Skip(1), line => Assert.Equal(10, line.Split(',').Length));
    }

    [Fact]
    public void ConsoleSessionsAreDeterministicAndReferenceKnownPeopleAndCameras()
    {
        var again = new EstateGenerator(new GeneratorOptions()).Generate();
        var emails = Estate.People.Select(p => p.Email).ToHashSet(StringComparer.Ordinal);
        var serials = Estate.Cameras.Select(c => c.Serial).ToHashSet(StringComparer.Ordinal);

        Assert.NotEmpty(Estate.Sessions);
        Assert.Equal(Estate.Sessions, again.Sessions);
        Assert.All(Estate.Sessions, s =>
        {
            Assert.Contains(s.OperatorEmail, emails);
            Assert.Contains(s.Serial, serials);
            Assert.Equal(s.OperatorEmail, s.OperatorEmailAsStored.ToLowerInvariant());
        });
        Assert.Equal(Enumerable.Range(1, Estate.Sessions.Count), Estate.Sessions.Select(s => s.SessionId));
    }

    [Fact]
    public void SomeLeaversStillSignInAfterTheyLeft()
    {
        var leaveDates = Estate.People.Where(p => p.LeaveDate is not null).ToDictionary(p => p.Email, p => p.LeaveDate!.Value, StringComparer.Ordinal);

        var lateSignIns = Estate.Sessions.Count(s => leaveDates.TryGetValue(s.OperatorEmail, out var left) && DateOnly.FromDateTime(s.StartedAt) > left);

        Assert.True(lateSignIns >= 3, $"expected sign-ins after a leave date, found {lateSignIns}");
    }

    [Fact]
    public void ConsoleSessionsDoNotChangeTheRestOfTheEstate()
    {
        // Sessions use their own random stream: the cameras, people and grants match the original seed output.
        Assert.Contains("cam.ConsoleSessions", Writers.CameraOpsSqlServer(Estate), StringComparison.Ordinal);
        Assert.Equal(507, Estate.Cameras.Count);
        Assert.Equal(200, Estate.People.Count);
    }
}
