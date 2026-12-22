using System.Globalization;

namespace Bindex.DemoEstate;

/// <summary>Settings for one generated estate. The same settings always produce the same estate.</summary>
public sealed record GeneratorOptions(int Seed = 42, int PeopleCount = 200, int CameraCount = 500)
{
    public const string EmailDomain = "bindex-demo.co.uk";
    public const string LoginDomain = "CORP";
}

/// <summary>
/// Builds a deterministic, deliberately messy estate: three systems that describe the same
/// people and devices with different keys, formats and mistakes, and no binding tables.
/// </summary>
public sealed class EstateGenerator(GeneratorOptions options)
{
    private static readonly string[] FirstNames =
    [
        "Aarav", "Amelia", "Arjun", "Ava", "Ben", "Chloe", "Daniel", "Diya", "Ella", "Ethan",
        "Fatima", "Finn", "Grace", "Hannah", "Harry", "Isla", "Jack", "James", "Kavya", "Leo",
        "Lily", "Mia", "Mohammed", "Noah", "Olivia", "Oscar", "Priya", "Rohan", "Ruby", "Sam",
        "Sara", "Sophie", "Thomas", "Zara", "Yusuf", "Emily", "George", "Anika", "Lucas", "Maya",
    ];

    private static readonly string[] LastNames =
    [
        "Smith", "Jones", "Patel", "Taylor", "Brown", "Williams", "Wilson", "Johnson", "Davies", "Shah",
        "Evans", "Thomas", "Roberts", "Khan", "Walker", "Wright", "Robinson", "Thompson", "White", "Hughes",
        "Edwards", "Green", "Hall", "Wood", "Harris", "Lewis", "Martin", "Jackson", "Clarke", "Clark",
    ];

    private static readonly string[] Departments =
        ["Site Operations", "Security Operations", "IT Platform", "Facilities", "Data Science", "People"];

    private static readonly Site[] SiteList =
    [
        new("NTG-01", "Nottingham", 11),
        new("LDN-02", "London", 12),
        new("MAN-03", "Manchester", 13),
        new("BHM-04", "Birmingham", 14),
    ];

    private static readonly ModelRelease[] ModelList =
    [
        new("person-detection", "3.2"),
        new("object-detection", "2.1"),
        new("vehicle-detection", "1.4"),
        new("ppe-detection", "1.0"),
        new("crowd-density", "2.0"),
        new("intrusion-detection", "1.3"),
    ];

    private static readonly Dictionary<string, ModelRelease> Upgrades = new()
    {
        ["person-detection"] = new("person-detection", "3.3"),
        ["object-detection"] = new("object-detection", "2.2"),
        ["ppe-detection"] = new("ppe-detection", "1.1"),
    };

    private static readonly DateOnly Epoch = new(2026, 1, 5);

    private readonly Random _random = new(options.Seed);

    public Estate Generate()
    {
        var people = GeneratePeople();
        var cameras = GenerateCameras(people);
        var deployments = GenerateDeployments(cameras, people);
        var (groups, memberships) = GenerateGroups(people);
        var grants = GenerateGrants(cameras, people);
        var day2 = GenerateDay2(cameras, people);
        var sessions = GenerateSessions(cameras, people);

        return new Estate(SiteList, ModelList, people, cameras, deployments, groups, memberships, grants, day2, sessions);
    }

    private List<Person> GeneratePeople()
    {
        var people = new List<Person>(options.PeopleCount);
        var usedEmails = new HashSet<string>(StringComparer.Ordinal);
        var usedLogins = new HashSet<string>(StringComparer.Ordinal);
        const int managerCount = 12;

        for (var i = 0; i < options.PeopleCount; i++)
        {
            var first = Pick(FirstNames);
            var last = Pick(LastNames);

            var emailLocal = $"{first}.{last}".ToLowerInvariant();
            var email = Unique($"{emailLocal}@{GeneratorOptions.EmailDomain}", usedEmails,
                n => $"{emailLocal}{n}@{GeneratorOptions.EmailDomain}");

            var loginBase = $"{first[0]}{last}".ToLowerInvariant();
            var login = Unique(loginBase, usedLogins, n => $"{loginBase}{n}");

            var employeeId = $"E{1001 + i}";
            var isManager = i < managerCount;
            var managerId = isManager ? null : $"E{1001 + _random.Next(managerCount)}";
            var department = isManager ? Departments[i % Departments.Length] : Pick(Departments);
            var start = Epoch.AddDays(-_random.Next(30, 3000));
            var isLeaver = !isManager && _random.NextDouble() < 0.07;
            DateOnly? leave = isLeaver ? Epoch.AddDays(-_random.Next(1, 25)) : null;

            people.Add(new Person(
                employeeId, first, last, email, MessEmail(email, i), $"{GeneratorOptions.LoginDomain}\\{login}",
                department, managerId, isLeaver, start, leave));
        }

        return people;
    }

    private List<CameraRow> GenerateCameras(List<Person> people)
    {
        var operators = people
            .Where(p => !p.IsLeaver && p.Department is "Site Operations" or "Security Operations")
            .ToList();
        var cameras = new List<CameraRow>(options.CameraCount + 8);
        var usedSerials = new HashSet<string>(StringComparer.Ordinal);
        var usedMacs = new HashSet<string>(StringComparer.Ordinal);

        for (var i = 0; i < options.CameraCount; i++)
        {
            var site = SiteList[i % SiteList.Length];
            var serial = Unique($"VC-{_random.Next(100000, 999999)}", usedSerials, n => $"VC-{_random.Next(100000, 999999)}");
            var mac = NewMac(usedMacs);
            var model = Pick(ModelList);
            var deployed = Epoch.AddDays(-_random.Next(5, 200));
            var isActive = _random.NextDouble() > 0.04;

            var roll = _random.NextDouble();
            var op = roll < 0.03 ? null : operators[_random.Next(operators.Count)];
            string? opEmail = op?.Email;
            string? opStored = op is null ? null : MessEmail(op.Email, i + 7) + (roll > 0.95 ? " " : string.Empty);

            cameras.Add(new CameraRow(
                CameraId: i + 1,
                Serial: serial,
                Name: $"{site.Code}-CAM-{(i / SiteList.Length) + 1:000}",
                SiteCode: site.Code,
                Mac: mac,
                MacAsStored: FormatMac(mac, i),
                IpAddress: $"10.{site.Octet}.{(i / 250) + 1}.{(i % 250) + 2}",
                Model: model,
                ModelDeployedOn: deployed,
                IsActive: isActive,
                OperatorEmail: opEmail,
                OperatorEmailAsStored: opStored));
        }

        // Re-registrations: the same physical device entered a second time (same MAC, other format).
        for (var k = 0; k < 4; k++)
        {
            var original = cameras[(k * 97) + 13];
            cameras.Add(original with
            {
                CameraId = cameras.Count + 1,
                Name = original.Name + "-OLD",
                MacAsStored = FormatMac(original.Mac, original.CameraId + 1),
                IsActive = false,
                OperatorEmail = null,
                OperatorEmailAsStored = null,
            });
        }

        // Serial typos: a different physical device registered under an existing serial.
        for (var k = 0; k < 3; k++)
        {
            var clash = cameras[(k * 131) + 29];
            var site = SiteList[(k + 1) % SiteList.Length];
            var mac = NewMac(usedMacs);
            cameras.Add(clash with
            {
                CameraId = cameras.Count + 1,
                Name = $"{site.Code}-CAM-X{k + 1:00}",
                SiteCode = site.Code,
                Mac = mac,
                MacAsStored = FormatMac(mac, k),
                IpAddress = $"10.{site.Octet}.9.{k + 10}",
            });
        }

        return cameras;
    }

    private List<Deployment> GenerateDeployments(List<CameraRow> cameras, List<Person> people)
    {
        var deployers = people.Where(p => p.Department == "IT Platform").ToList();
        var deployments = new List<Deployment>();

        foreach (var camera in cameras.Where(c => !c.Name.EndsWith("-OLD", StringComparison.Ordinal)))
        {
            var history = _random.Next(0, 3);
            for (var h = history; h > 0; h--)
            {
                var earlier = ModelList[_random.Next(ModelList.Length)];
                deployments.Add(new Deployment(
                    deployments.Count + 1, camera.Serial, earlier,
                    camera.ModelDeployedOn.AddDays(-30 * h), Pick(deployers).Email));
            }

            deployments.Add(new Deployment(
                deployments.Count + 1, camera.Serial, camera.Model, camera.ModelDeployedOn, Pick(deployers).Email));
        }

        return deployments;
    }

    private (List<AccessGroup> Groups, List<Membership> Memberships) GenerateGroups(List<Person> people)
    {
        var groups = new List<AccessGroup>
        {
            new(1, "All Staff", null),
            new(2, "Operators", null),
            new(3, "Security Team", null),
            new(4, "Camera Admins", "Security Team"),
            new(5, "IT Platform", null),
        };
        foreach (var site in SiteList)
        {
            groups.Add(new AccessGroup(groups.Count + 1, $"Site {site.Code} Operators", "Operators"));
        }

        var memberships = new List<Membership>();
        foreach (var person in people)
        {
            // Leavers are often never removed from groups: stale access is part of the story.
            memberships.Add(new Membership("All Staff", MessLogin(person.AdLogin), person.Email));

            switch (person.Department)
            {
                case "Site Operations":
                    memberships.Add(new Membership($"Site {Pick(SiteList).Code} Operators", MessLogin(person.AdLogin), person.Email));
                    break;
                case "Security Operations":
                    var group = _random.NextDouble() < 0.25 ? "Camera Admins" : "Security Team";
                    memberships.Add(new Membership(group, MessLogin(person.AdLogin), person.Email));
                    break;
                case "IT Platform":
                    memberships.Add(new Membership("IT Platform", MessLogin(person.AdLogin), person.Email));
                    break;
                default:
                    break;
            }
        }

        return (groups, memberships);
    }

    private List<AccessGrant> GenerateGrants(List<CameraRow> cameras, List<Person> people)
    {
        var grants = new List<AccessGrant>();

        void Add(string principalType, string principalRef, string privilege, string resourceType, string resourceRef) =>
            grants.Add(new AccessGrant(
                grants.Count + 1, principalType, principalRef, privilege, resourceType, resourceRef,
                Epoch.AddDays(-_random.Next(1, 400))));

        foreach (var site in SiteList)
        {
            Add("group", $"Site {site.Code} Operators", "configure", "site", site.Code);
            Add("group", "Camera Admins", "admin", "site", site.Code);
            Add("group", "Security Team", "view", "site", site.Code);
        }

        Add("group", "IT Platform", "deploy", "site", "*");

        // Direct grants on individual cameras, keyed by lower-case serial (a different format again).
        var candidates = people.Where(p => p.Department is "Site Operations" or "Facilities").ToList();
        for (var k = 0; k < 40; k++)
        {
            var camera = cameras[_random.Next(options.CameraCount)];
            var person = candidates[_random.Next(candidates.Count)];
            Add("user", MessLogin(person.AdLogin), k % 3 == 0 ? "configure" : "view", "camera", camera.Serial.ToLowerInvariant());
        }

        // A few grants still held by leavers.
        foreach (var leaver in people.Where(p => p.IsLeaver).Take(4))
        {
            Add("user", MessLogin(leaver.AdLogin), "configure", "camera", cameras[_random.Next(options.CameraCount)].Serial.ToLowerInvariant());
        }

        return grants;
    }

    private Day2Changes GenerateDay2(List<CameraRow> cameras, List<Person> people)
    {
        // Day-2 changes only touch cameras with a single, unambiguous registration, so each change
        // has exactly one expected outcome in the ground truth.
        var shared = cameras.GroupBy(c => c.Mac).Where(g => g.Count() > 1).SelectMany(g => g)
            .Concat(cameras.GroupBy(c => c.Serial).Where(g => g.Count() > 1).SelectMany(g => g))
            .Select(c => c.CameraId)
            .ToHashSet();
        var simple = cameras.Take(options.CameraCount).Where(c => !shared.Contains(c.CameraId)).ToList();

        var upgrades = simple
            .Where(c => c.IsActive && Upgrades.ContainsKey(c.Model.Name))
            .Where((_, index) => index % 9 == 0)
            .Take(25)
            .Select(c => (c.CameraId, Upgrades[c.Model.Name]))
            .ToList();

        var upgraded = upgrades.Select(u => u.CameraId).ToHashSet();
        var deleted = simple
            .Where(c => !upgraded.Contains(c.CameraId))
            .Where((_, index) => index % 83 == 41)
            .Take(5)
            .Select(c => c.CameraId)
            .ToList();

        var newLeavers = people
            .Where(p => !p.IsLeaver && p.ManagerId is not null)
            .Where((_, index) => index % 61 == 17)
            .Take(3)
            .Select(p => p.EmployeeId)
            .ToList();

        var hires = new List<Person>
        {
            NewHire(people.Count, "Ishaan", "Mehta", "Site Operations"),
            NewHire(people.Count + 1, "Freya", "Collins", "Security Operations"),
        };

        return new Day2Changes(upgrades, deleted, newLeavers, hires);
    }

    /// <summary>
    /// Console sign-ins over the two weeks before day 1. Uses its own random stream so the rest of the
    /// estate stays exactly as it was. Assigned operators use their cameras most days; colleagues drop in
    /// now and then; a few operators use a camera they are not assigned to; a few leavers still sign in
    /// after their leave date.
    /// </summary>
    private List<ConsoleSession> GenerateSessions(List<CameraRow> cameras, List<Person> people)
    {
        var random = new Random(options.Seed + 1);
        var sessions = new List<ConsoleSession>();
        var serialCounts = cameras.GroupBy(c => c.Serial, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        var candidates = cameras
            .Where(c => c.CameraId <= options.CameraCount && c.IsActive && serialCounts[c.Serial] == 1)
            .Take(Math.Min(80, options.CameraCount))
            .ToList();
        var operators = people
            .Where(p => !p.IsLeaver && p.Department is "Site Operations" or "Security Operations")
            .ToList();
        if (candidates.Count == 0 || operators.Count == 0)
        {
            return sessions;
        }

        void Add(CameraRow camera, Person person, DateOnly day, int variant)
        {
            var started = day.ToDateTime(new TimeOnly(7 + random.Next(12), random.Next(60)));
            sessions.Add(new ConsoleSession(sessions.Count + 1, camera.Serial, person.Email, MessEmail(person.Email, variant), started));
        }

        IEnumerable<DateOnly> Days(int count) => Enumerable.Range(1, 14).OrderBy(_ => random.Next()).Take(count).Select(d => Epoch.AddDays(-d));

        var byEmail = people.ToDictionary(p => p.Email, StringComparer.Ordinal);
        foreach (var camera in candidates)
        {
            if (camera.OperatorEmail is { } email && byEmail.TryGetValue(email, out var owner))
            {
                foreach (var day in Days(random.Next(6, 11)))
                {
                    Add(camera, owner, day, sessions.Count);
                }
            }

            for (var k = random.Next(3); k > 0; k--)
            {
                var visitor = operators[random.Next(operators.Count)];
                foreach (var day in Days(random.Next(1, 4)))
                {
                    Add(camera, visitor, day, sessions.Count);
                }
            }
        }

        // Regular use without an assignment: Bindex should infer USES for these.
        for (var k = 0; k < 5; k++)
        {
            var camera = candidates[((k * 13) + 5) % candidates.Count];
            var user = operators[(k * 7) % operators.Count];
            if (user.Email == camera.OperatorEmail)
            {
                user = operators[((k * 7) + 1) % operators.Count];
            }

            foreach (var day in Days(7))
            {
                Add(camera, user, day, sessions.Count);
            }
        }

        // Leavers who still sign in after they left.
        foreach (var leaver in people.Where(p => p.LeaveDate is not null).Take(3))
        {
            var camera = candidates[random.Next(candidates.Count)];
            for (var d = 0; d < 2; d++)
            {
                var day = leaver.LeaveDate!.Value.AddDays(1 + random.Next(Math.Max(1, Epoch.DayNumber - leaver.LeaveDate.Value.DayNumber - 1)));
                Add(camera, leaver, day < Epoch ? day : Epoch.AddDays(-1), sessions.Count);
            }
        }

        return sessions.OrderBy(s => s.StartedAt).Select((s, i) => s with { SessionId = i + 1 }).ToList();
    }

    private static Person NewHire(int index, string first, string last, string department)
    {
        var email = $"{first}.{last}@{GeneratorOptions.EmailDomain}".ToLowerInvariant();
        var login = $"{GeneratorOptions.LoginDomain}\\{char.ToLowerInvariant(first[0])}{last.ToLowerInvariant()}";
        return new Person($"E{1001 + index}", first, last, email, email, login, department, "E1001", false, Epoch.AddDays(1), null);
    }

    private T Pick<T>(IReadOnlyList<T> items) => items[_random.Next(items.Count)];

    private static string Unique(string candidate, HashSet<string> used, Func<int, string> retry)
    {
        var value = candidate;
        var attempt = 2;
        while (!used.Add(value))
        {
            value = retry(attempt++);
        }

        return value;
    }

    private string NewMac(HashSet<string> used)
    {
        string mac;
        do
        {
            mac = "00163e" + _random.Next(0, 0xFFFFFF).ToString("x6", CultureInfo.InvariantCulture);
        }
        while (!used.Add(mac));

        return mac;
    }

    /// <summary>Stores a MAC in one of three real-world formats.</summary>
    public static string FormatMac(string mac, int variant)
    {
        var pairs = Enumerable.Range(0, 6).Select(i => mac.Substring(i * 2, 2)).ToArray();
        return (variant % 3) switch
        {
            0 => string.Join(':', pairs).ToUpperInvariant(),
            1 => string.Join('-', pairs),
            _ => $"{mac[..4]}.{mac[4..8]}.{mac[8..]}",
        };
    }

    /// <summary>Returns the email with inconsistent letter case, as typed by different people.</summary>
    private static string MessEmail(string email, int variant) => (variant % 4) switch
    {
        0 => email,
        1 => CultureInfo.InvariantCulture.TextInfo.ToTitleCase(email),
        2 => email.ToUpperInvariant(),
        _ => char.ToUpperInvariant(email[0]) + email[1..],
    };

    private string MessLogin(string login) => _random.Next(3) switch
    {
        0 => login,
        1 => login.ToLowerInvariant(),
        _ => login.ToUpperInvariant(),
    };
}
