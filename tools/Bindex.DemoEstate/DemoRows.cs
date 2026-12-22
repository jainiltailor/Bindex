using Bindex.Connectors;

namespace Bindex.DemoEstate;

/// <summary>
/// The demo estate as connector rows, shaped exactly as the SQL Server and PostgreSQL connectors return
/// them. Lets tests run the whole pipeline without starting either database.
/// </summary>
public static class DemoRows
{
    private static readonly DateOnly Day2 = new(2026, 1, 6);

    /// <summary>Rows of cam.Cameras, on day 1 or after the day-2 changes.</summary>
    public static IEnumerable<SourceRow> Cameras(Estate estate, bool day2 = false)
    {
        ArgumentNullException.ThrowIfNull(estate);
        var source = new SourceObjectRef("cam", "Cameras");
        var upgrades = day2 ? estate.Day2.ModelUpgrades.ToDictionary(u => u.CameraId, u => u.NewModel) : [];
        var deleted = day2 ? estate.Day2.DeletedCameraIds.ToHashSet() : [];

        foreach (var c in estate.Cameras.Where(c => !deleted.Contains(c.CameraId)))
        {
            var upgraded = upgrades.TryGetValue(c.CameraId, out var newModel);
            var model = upgraded ? newModel! : c.Model;
            var deployedOn = upgraded ? Day2 : c.ModelDeployedOn;
            var values = new Dictionary<string, object?>
            {
                ["CameraId"] = c.CameraId,
                ["CameraSerial"] = c.Serial,
                ["Name"] = c.Name,
                ["SiteCode"] = c.SiteCode,
                ["MacAddr"] = c.MacAsStored,
                ["IpAddr"] = c.IpAddress,
                ["ModelName"] = model.Name,
                ["ModelVer"] = model.Version,
                ["ModelDeployedOn"] = deployedOn.ToDateTime(TimeOnly.MinValue),
                ["IsActive"] = c.IsActive,
                ["OperatorEmail"] = c.OperatorEmailAsStored,
                ["UpdatedAt"] = deployedOn.ToDateTime(new TimeOnly(9, 0)),
            };
            yield return new SourceRow(source, new Dictionary<string, object?> { ["CameraId"] = c.CameraId }, values);
        }
    }

    /// <summary>Rows of cam.ConsoleSessions: operator sign-ins to camera live views.</summary>
    public static IEnumerable<SourceRow> ConsoleSessions(Estate estate)
    {
        ArgumentNullException.ThrowIfNull(estate);
        var source = new SourceObjectRef("cam", "ConsoleSessions");
        foreach (var s in estate.Sessions)
        {
            yield return new SourceRow(source, new Dictionary<string, object?> { ["SessionId"] = s.SessionId }, new Dictionary<string, object?>
            {
                ["SessionId"] = s.SessionId,
                ["CameraSerial"] = s.Serial,
                ["OperatorEmail"] = s.OperatorEmailAsStored,
                ["StartedAt"] = s.StartedAt,
            });
        }
    }

    /// <summary>Everything the camera operations source returns: cameras and console sessions.</summary>
    public static IEnumerable<SourceRow> CameraOps(Estate estate, bool day2 = false) =>
        Cameras(estate, day2).Concat(ConsoleSessions(estate));

    /// <summary>Rows of ac.groups, ac.group_members and ac.grants.</summary>
    public static IEnumerable<SourceRow> AccessControl(Estate estate)
    {
        ArgumentNullException.ThrowIfNull(estate);
        foreach (var g in estate.Groups)
        {
            yield return new SourceRow(new SourceObjectRef("ac", "groups"),
                new Dictionary<string, object?> { ["group_id"] = g.GroupId },
                new Dictionary<string, object?> { ["group_id"] = g.GroupId, ["group_name"] = g.Name, ["parent_group_name"] = g.ParentName });
        }

        foreach (var m in estate.Memberships)
        {
            yield return new SourceRow(new SourceObjectRef("ac", "group_members"),
                new Dictionary<string, object?>(),
                new Dictionary<string, object?> { ["group_name"] = m.GroupName, ["member_login"] = m.LoginAsStored });
        }

        foreach (var g in estate.Grants)
        {
            yield return new SourceRow(new SourceObjectRef("ac", "grants"),
                new Dictionary<string, object?> { ["grant_id"] = g.GrantId },
                new Dictionary<string, object?>
                {
                    ["grant_id"] = g.GrantId,
                    ["principal_type"] = g.PrincipalType,
                    ["principal_ref"] = g.PrincipalRef,
                    ["privilege"] = g.Privilege,
                    ["resource_type"] = g.ResourceType,
                    ["resource_ref"] = g.ResourceRef,
                    ["granted_at"] = g.GrantedAt.ToDateTime(TimeOnly.MinValue),
                });
        }
    }

    /// <summary>Rows of the HR export (object "hr_export", keyed by employee_id), as the CSV connector returns them.</summary>
    public static IEnumerable<SourceRow> HrExport(Estate estate, bool day2 = false)
    {
        ArgumentNullException.ThrowIfNull(estate);
        var csv = Writers.HrExportCsv(estate, day2);
        var lines = csv.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var header = lines[0].Split(',');
        foreach (var line in lines.Skip(1))
        {
            var fields = line.Split(',');
            var values = new Dictionary<string, object?>(StringComparer.Ordinal);
            for (var i = 0; i < header.Length; i++)
            {
                values[header[i]] = fields[i].Length == 0 ? null : fields[i];
            }

            yield return new SourceRow(new SourceObjectRef(null, "hr_export"),
                new Dictionary<string, object?> { ["employee_id"] = values["employee_id"] }, values);
        }
    }

    /// <summary>The text of one demo mapping file: camera_ops.yaml, hr_export.yaml or access_control.yaml.</summary>
    public static string MappingYaml(string fileName)
    {
        using var stream = typeof(DemoRows).Assembly.GetManifestResourceStream($"Bindex.DemoEstate.Mappings.{fileName}")
            ?? throw new ArgumentException($"No demo mapping named '{fileName}'.", nameof(fileName));
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    public static async IAsyncEnumerable<SourceRow> AsAsync(IEnumerable<SourceRow> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        foreach (var row in rows)
        {
            yield return row;
        }

        await Task.CompletedTask;
    }
}
