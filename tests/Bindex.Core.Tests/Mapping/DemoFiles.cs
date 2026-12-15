using Bindex.Connectors;
using Bindex.Core.Mapping;
using Bindex.DemoEstate;

namespace Bindex.Core.Tests.Mapping;

/// <summary>The demo mapping files and the demo estate rows they apply to.</summary>
internal static class DemoFiles
{
    public static readonly Estate Estate = new EstateGenerator(new GeneratorOptions()).Generate();

    public static string Read(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "TestData", "mappings", name));

    public static CompiledMapping Load(string name)
    {
        var result = MappingLoader.Load(Read(name));
        Assert.True(result.Succeeded, string.Join("\n", result.Errors));
        return result.Mapping!;
    }

    public static string HrExportPath => Path.Combine(AppContext.BaseDirectory, "TestData", "hr_export.csv");

    /// <summary>Camera rows shaped exactly as the SQL Server connector returns them.</summary>
    public static IEnumerable<SourceRow> CameraRows()
    {
        var source = new SourceObjectRef("cam", "Cameras");
        foreach (var c in Estate.Cameras)
        {
            var values = new Dictionary<string, object?>
            {
                ["CameraId"] = c.CameraId,
                ["CameraSerial"] = c.Serial,
                ["Name"] = c.Name,
                ["SiteCode"] = c.SiteCode,
                ["MacAddr"] = c.MacAsStored,
                ["IpAddr"] = c.IpAddress,
                ["ModelName"] = c.Model.Name,
                ["ModelVer"] = c.Model.Version,
                ["ModelDeployedOn"] = c.ModelDeployedOn.ToDateTime(TimeOnly.MinValue),
                ["IsActive"] = c.IsActive,
                ["OperatorEmail"] = c.OperatorEmailAsStored,
                ["UpdatedAt"] = c.ModelDeployedOn.ToDateTime(new TimeOnly(9, 0)),
            };
            yield return new SourceRow(source, new Dictionary<string, object?> { ["CameraId"] = c.CameraId }, values);
        }
    }

    /// <summary>Access control rows shaped as the PostgreSQL connector returns them.</summary>
    public static IEnumerable<SourceRow> AccessControlRows()
    {
        foreach (var g in Estate.Groups)
        {
            yield return new SourceRow(new SourceObjectRef("ac", "groups"),
                new Dictionary<string, object?> { ["group_id"] = g.GroupId },
                new Dictionary<string, object?> { ["group_id"] = g.GroupId, ["group_name"] = g.Name, ["parent_group_name"] = g.ParentName });
        }

        foreach (var m in Estate.Memberships)
        {
            yield return new SourceRow(new SourceObjectRef("ac", "group_members"),
                new Dictionary<string, object?>(),
                new Dictionary<string, object?> { ["group_name"] = m.GroupName, ["member_login"] = m.LoginAsStored });
        }

        foreach (var g in Estate.Grants)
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

    public static async IAsyncEnumerable<SourceRow> AsAsync(IEnumerable<SourceRow> rows)
    {
        foreach (var row in rows)
        {
            yield return row;
        }

        await Task.CompletedTask;
    }
}
