using System.Globalization;
using System.Text.RegularExpressions;
using Bindex.Connectors;
using Bindex.Connectors.Profiling;
using Bindex.Core.Model;

namespace Bindex.Core.Mapping;

/// <summary>One column proposed for a role in an entity rule, with the expression to use and why.</summary>
public sealed record ColumnChoice(string Role, string Column, string Expression, double Confidence, string Reason);

/// <summary>A proposed way to read a source object as one entity type.</summary>
public sealed record EntityTypeSuggestion(
    EntityType Type,
    double Confidence,
    IReadOnlyList<string> Reasons,
    ColumnChoice Key,
    IReadOnlyList<ColumnChoice> MatchKeys,
    ColumnChoice? DisplayName,
    ColumnChoice? Status,
    IReadOnlyList<ColumnChoice> Attributes)
{
    /// <summary>The suggestion as an entity rule, ready to write into a mapping file.</summary>
    public EntityRule ToRule(SourceObjectRef from) => new()
    {
        Type = Type.ToString(),
        From = from.ToString(),
        Key = Key.Expression,
        Match = MatchKeys.ToDictionary(m => m.Role, m => m.Expression, StringComparer.Ordinal),
        DisplayName = DisplayName?.Expression,
        Status = Status?.Expression,
        Attributes = Attributes.ToDictionary(a => a.Role, a => a.Expression, StringComparer.Ordinal),
    };
}

/// <summary>Every entity type a source object could plausibly hold, best first.</summary>
public sealed record ObjectSuggestion(SourceObjectRef SourceObject, long RowsProfiled, IReadOnlyList<EntityTypeSuggestion> Suggestions);

/// <summary>
/// Proposes mapping rules from column profiles: which entity type an object holds, which column is its
/// canonical key, which columns are match keys, and which are display name, status and attributes.
/// Suggestions are a starting point for a person to confirm, never applied on their own.
/// </summary>
public static partial class MappingSuggester
{
    private const double MinimumConfidence = 0.3;
    private const int MaxAttributes = 12;

    public static ObjectSuggestion Suggest(SourceObject sourceObject, IReadOnlyList<ColumnProfile> profiles)
    {
        ArgumentNullException.ThrowIfNull(sourceObject);
        ArgumentNullException.ThrowIfNull(profiles);

        var columns = profiles.Where(p => p.RowCount > 0).ToList();
        var rows = profiles.Count == 0 ? 0 : profiles.Max(p => p.RowCount);
        var objectName = sourceObject.Ref.Name;

        var suggestions = new[]
            {
                SuggestUser(columns, objectName),
                SuggestDevice(columns, objectName),
                SuggestApplication(columns, objectName),
                SuggestGroup(columns, objectName),
            }
            .OfType<EntityTypeSuggestion>()
            .Where(s => s.Confidence >= MinimumConfidence)
            .OrderByDescending(s => s.Confidence)
            .ThenBy(s => s.Type)
            .ToList();

        return new ObjectSuggestion(sourceObject.Ref, rows, suggestions);
    }

    /// <summary>Writes an expression that reads one column, bracketing names that are not plain identifiers.</summary>
    public static string Column(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return IdentifierRegex().IsMatch(name) ? name : $"[{name}]";
    }

    private static EntityTypeSuggestion? SuggestUser(List<ColumnProfile> columns, string objectName)
    {
        var email = Best(columns, ValuePattern.Email);
        if (email is null)
        {
            return null;
        }

        var reasons = new List<string> { Share(email, ValuePattern.Email, "look like email addresses") };
        var keyConfidence = Strength(email, ValuePattern.Email);
        var key = new ColumnChoice("key", email.Column, $"norm_email({Column(email.Column)})", keyConfidence,
            "Email addresses identify people across systems; normalised to lower case.");

        var used = new HashSet<string>(StringComparer.Ordinal) { email.Column };
        var matches = new List<ColumnChoice>();
        if (Best(columns, ValuePattern.DirectoryLogin, used) is { } login)
        {
            used.Add(login.Column);
            matches.Add(new ColumnChoice("login", login.Column, $"norm_login({Column(login.Column)})", Strength(login, ValuePattern.DirectoryLogin),
                "Directory logins (DOMAIN\\user) let other systems that only store logins find this person."));
            reasons.Add(Share(login, ValuePattern.DirectoryLogin, "look like directory logins"));
        }

        if (FindByName(columns, used, "employee_id", "employee_number", "staff_id", "person_id", "emp_id", "user_id") is { } employee
            && employee.DistinctRatio >= 0.95)
        {
            used.Add(employee.Column);
            matches.Add(new ColumnChoice("employee_id", employee.Column, Column(employee.Column), employee.DistinctRatio,
                "A unique person identifier other systems may reference."));
        }

        var display = DisplayName(columns, used,
            ["display_name", "full_name", "name", "user_name"], ["first_name", "given_name", "firstname"], ["last_name", "surname", "family_name", "lastname"]);
        var status = Status(columns, used);

        var nameBonus = NameHints(objectName, "user", "people", "person", "employee", "staff", "hr", "member") ? 0.1 : 0;
        var confidence = Math.Min(1, (keyConfidence * 0.8) + (matches.Count > 0 ? 0.1 : 0) + nameBonus);
        if (nameBonus > 0)
        {
            reasons.Add($"The object name '{objectName}' suggests people.");
        }

        return new EntityTypeSuggestion(EntityType.User, Round(confidence), reasons, key, matches, display, status, Attributes(columns, used));
    }

    private static EntityTypeSuggestion? SuggestDevice(List<ColumnProfile> columns, string objectName)
    {
        var mac = Best(columns, ValuePattern.MacAddress);
        var serial = Best(columns, ValuePattern.SerialNumber) ?? FindByName(columns, [], "serial", "serial_number", "camera_serial", "asset_tag");
        if (mac is null && serial is null)
        {
            return null;
        }

        var reasons = new List<string>();
        var used = new HashSet<string>(StringComparer.Ordinal);
        var matches = new List<ColumnChoice>();
        ColumnChoice key;
        double keyConfidence;

        if (mac is not null)
        {
            keyConfidence = Strength(mac, ValuePattern.MacAddress);
            key = new ColumnChoice("key", mac.Column, $"norm_mac({Column(mac.Column)})", keyConfidence,
                "A MAC address identifies one physical device, whatever format each system stores it in.");
            used.Add(mac.Column);
            reasons.Add(Share(mac, ValuePattern.MacAddress, "look like MAC addresses"));
            if (serial is not null && serial.Column != mac.Column)
            {
                used.Add(serial.Column);
                matches.Add(new ColumnChoice("serial", serial.Column, $"upper(trim({Column(serial.Column)}))", serial.DistinctRatio,
                    "Serial numbers are how other systems often refer to the device. Not used as the key because they can be mistyped."));
            }
        }
        else
        {
            keyConfidence = serial!.DistinctRatio * (1 - serial.NullRate) * 0.85;
            key = new ColumnChoice("key", serial.Column, $"upper(trim({Column(serial.Column)}))", keyConfidence,
                "No MAC address column was found, so the serial number is the best available key.");
            used.Add(serial.Column);
            reasons.Add($"Column '{serial.Column}' holds serial-like values; no MAC column found.");
        }

        var display = DisplayName(columns, used, ["display_name", "hostname", "host_name", "device_name", "name", "computer_name"], [], []);
        var status = Status(columns, used);

        var nameBonus = NameHints(objectName, "device", "camera", "asset", "computer", "machine", "host", "endpoint") ? 0.1 : 0;
        if (nameBonus > 0)
        {
            reasons.Add($"The object name '{objectName}' suggests devices.");
        }

        var confidence = Math.Min(1, (keyConfidence * 0.85) + nameBonus + (matches.Count > 0 ? 0.05 : 0));
        return new EntityTypeSuggestion(EntityType.Device, Round(confidence), reasons, key, matches, display, status, Attributes(columns, used));
    }

    private static EntityTypeSuggestion? SuggestApplication(List<ColumnProfile> columns, string objectName)
    {
        var name = FindByName(columns, [], "application", "application_name", "app", "app_name", "software", "product", "model_name", "model");
        if (name is null)
        {
            return null;
        }

        var used = new HashSet<string>(StringComparer.Ordinal) { name.Column };
        var version = FindByName(columns, used, "version", "app_version", "model_ver", "model_version", "release");
        string expression;
        var reasons = new List<string> { $"Column '{name.Column}' names an application or model." };
        if (version is not null)
        {
            used.Add(version.Column);
            expression = $"lower(trim({Column(name.Column)})) + '@' + trim({Column(version.Column)})";
            reasons.Add($"Column '{version.Column}' gives its version, so each release is its own application.");
        }
        else
        {
            expression = $"lower(trim({Column(name.Column)}))";
        }

        var key = new ColumnChoice("key", name.Column, expression, 0.7, "An application is identified by its name (and version, where there is one).");
        var nameBonus = NameHints(objectName, "app", "application", "software", "model", "product") ? 0.15 : 0;

        // Many rows sharing a few applications (a device table that lists what each runs) still read well as applications.
        var confidence = Math.Min(1, 0.45 + nameBonus + (version is not null ? 0.1 : 0));
        var display = new ColumnChoice("display_name", name.Column, Column(name.Column), 0.7, "The application name.");
        var attributes = version is null ? new List<ColumnChoice>() :
            [new ColumnChoice("version", version.Column, Column(version.Column), 0.7, "The release.")];

        return new EntityTypeSuggestion(EntityType.Application, Round(confidence), reasons, key, [], display, null, attributes);
    }

    private static EntityTypeSuggestion? SuggestGroup(List<ColumnProfile> columns, string objectName)
    {
        var name = FindByName(columns, [], "group_name", "group", "team", "role_name", "role");
        if (name is null || name.DistinctRatio < 0.95 || name.NullRate > 0.05)
        {
            return null;
        }

        var used = new HashSet<string>(StringComparer.Ordinal) { name.Column };
        var nameBonus = NameHints(objectName, "group", "team", "role") ? 0.25 : 0;
        var reasons = new List<string> { $"Column '{name.Column}' holds unique group names." };
        if (nameBonus > 0)
        {
            reasons.Add($"The object name '{objectName}' suggests groups.");
        }

        var key = new ColumnChoice("key", name.Column, $"trim({Column(name.Column)})", name.DistinctRatio, "Groups are referred to by name.");
        var display = new ColumnChoice("display_name", name.Column, Column(name.Column), name.DistinctRatio, "The group name.");
        var confidence = Math.Min(1, 0.4 + nameBonus);
        return new EntityTypeSuggestion(EntityType.Group, Round(confidence), reasons, key, [], display, null, Attributes(columns, used));
    }

    private static ColumnProfile? Best(List<ColumnProfile> columns, ValuePattern pattern, HashSet<string>? exclude = null) =>
        columns
            .Where(c => exclude is null || !exclude.Contains(c.Column))
            .Where(c => c.PatternShares.GetValueOrDefault(pattern) >= 0.8)
            .OrderByDescending(c => Strength(c, pattern))
            .ThenBy(c => c.Column, StringComparer.Ordinal)
            .FirstOrDefault();

    /// <summary>How well a column serves as a key of this pattern: share matching × uniqueness × presence.</summary>
    private static double Strength(ColumnProfile column, ValuePattern pattern) =>
        Round(column.PatternShares.GetValueOrDefault(pattern) * Math.Min(1, column.DistinctRatio) * (1 - column.NullRate));

    private static ColumnProfile? FindByName(List<ColumnProfile> columns, HashSet<string> exclude, params string[] names)
    {
        foreach (var wanted in names)
        {
            var hit = columns.FirstOrDefault(c => !exclude.Contains(c.Column) && Normal(c.Column) == wanted);
            if (hit is not null)
            {
                return hit;
            }
        }

        return null;
    }

    private static ColumnChoice? DisplayName(List<ColumnProfile> columns, HashSet<string> used, string[] whole, string[] first, string[] last)
    {
        if (FindByName(columns, used, whole) is { } single)
        {
            used.Add(single.Column);
            return new ColumnChoice("display_name", single.Column, Column(single.Column), 0.8, "A readable name for people browsing the graph.");
        }

        if (FindByName(columns, used, first) is { } given && FindByName(columns, used, last) is { } family)
        {
            used.Add(given.Column);
            used.Add(family.Column);
            return new ColumnChoice("display_name", $"{given.Column}, {family.Column}",
                $"{Column(given.Column)} + ' ' + {Column(family.Column)}", 0.8, "First and last name joined.");
        }

        return null;
    }

    private static ColumnChoice? Status(List<ColumnProfile> columns, HashSet<string> used)
    {
        var status = FindByName(columns, used, "status", "state", "is_active", "active", "enabled", "account_status");
        if (status is null)
        {
            return null;
        }

        used.Add(status.Column);
        return new ColumnChoice("status", status.Column, Column(status.Column), 0.7, "Shown as the entity's status and used by policy rules.");
    }

    private static List<ColumnChoice> Attributes(List<ColumnProfile> columns, HashSet<string> used) =>
        columns
            .Where(c => !used.Contains(c.Column) && c.NullRate < 1)
            .Take(MaxAttributes)
            .Select(c => new ColumnChoice(AttributeName(c.Column), c.Column, Column(c.Column), Round(1 - c.NullRate),
                c.DominantPattern is { } p ? $"Kept as an attribute ({p})." : "Kept as an attribute."))
            .ToList();

    private static string AttributeName(string column)
    {
        var name = Normal(column);
        return string.IsNullOrEmpty(name) ? "value" : name;
    }

    /// <summary>Lower-case snake_case: "CameraSerial" and "camera serial" both become camera_serial.</summary>
    private static string Normal(string column)
    {
        var snake = CamelBoundaryRegex().Replace(column.Trim(), "$1_$2");
        snake = NonWordRegex().Replace(snake, "_").Trim('_');
        return snake.ToLowerInvariant();
    }

    private static bool NameHints(string objectName, params string[] hints)
    {
        var name = objectName.ToLowerInvariant();
        return hints.Any(h => name.Contains(h, StringComparison.Ordinal));
    }

    private static string Share(ColumnProfile column, ValuePattern pattern, string what) =>
        string.Create(CultureInfo.InvariantCulture,
            $"{column.PatternShares.GetValueOrDefault(pattern):P0} of values in '{column.Column}' {what}; {Math.Min(1, column.DistinctRatio):P0} are distinct.");

    private static double Round(double value) => Math.Round(value, 2);

    [GeneratedRegex("^[A-Za-z_][A-Za-z0-9_]*$")]
    private static partial Regex IdentifierRegex();

    [GeneratedRegex("([a-z0-9])([A-Z])")]
    private static partial Regex CamelBoundaryRegex();

    [GeneratedRegex("[^A-Za-z0-9]+")]
    private static partial Regex NonWordRegex();
}
