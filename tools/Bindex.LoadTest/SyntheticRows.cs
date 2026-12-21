using System.Globalization;
using Bindex.Connectors;

namespace Bindex.LoadTest;

/// <summary>
/// Rows shaped exactly like the demo camera operations table and HR export, at any size. Unlike the demo
/// generator, keys are derived from the row number, so millions of rows stay unique and generate instantly.
/// </summary>
public static class SyntheticRows
{
    private static readonly string[] Sites = ["NTG-01", "LDN-02", "MAN-03", "BHM-04"];
    private static readonly (string Name, string Version)[] Models =
    [
        ("person-detection", "3.2"), ("object-detection", "2.1"), ("vehicle-detection", "1.4"),
        ("ppe-detection", "1.0"), ("crowd-density", "2.0"), ("intrusion-detection", "1.3"),
    ];

    private static readonly DateTime Deployed = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    public static string Email(int person) => $"user{person:D7}@load.example";

    public static IEnumerable<SourceRow> Cameras(int count, int people)
    {
        var source = new SourceObjectRef("cam", "Cameras");
        for (var i = 1; i <= count; i++)
        {
            var mac = (0x00163e000000L + i).ToString("x12", CultureInfo.InvariantCulture);
            var model = Models[i % Models.Length];
            var values = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["CameraId"] = i,
                ["CameraSerial"] = $"VC-{i:D8}",
                ["Name"] = $"{Sites[i % Sites.Length]}-CAM-{i:D7}",
                ["SiteCode"] = Sites[i % Sites.Length],
                ["MacAddr"] = i % 2 == 0 ? mac.ToUpperInvariant() : string.Join('-', Enumerable.Range(0, 6).Select(p => mac.Substring(p * 2, 2))),
                ["IpAddr"] = $"10.{i >> 16 & 255}.{i >> 8 & 255}.{i & 255}",
                ["ModelName"] = model.Name,
                ["ModelVer"] = model.Version,
                ["ModelDeployedOn"] = Deployed,
                ["IsActive"] = i % 25 != 0,
                ["OperatorEmail"] = i % 33 == 0 ? null : Email((i % people) + 1).ToUpperInvariant(),
                ["UpdatedAt"] = Deployed,
            };
            yield return new SourceRow(source, new Dictionary<string, object?> { ["CameraId"] = i }, values);
        }
    }

    public static IEnumerable<SourceRow> People(int count)
    {
        var source = new SourceObjectRef(null, "hr_export");
        for (var p = 1; p <= count; p++)
        {
            var id = $"E{p:D7}";
            var values = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["employee_id"] = id,
                ["first_name"] = "User",
                ["last_name"] = p.ToString(CultureInfo.InvariantCulture),
                ["work_email"] = Email(p),
                ["department"] = "Site Operations",
                ["manager_id"] = null,
                ["status"] = p % 40 == 0 ? "Leaver" : "Active",
                ["start_date"] = "2024-01-01",
                ["leave_date"] = null,
                ["ad_login"] = $"CORP\\user{p:D7}",
            };
            yield return new SourceRow(source, new Dictionary<string, object?> { ["employee_id"] = id }, values);
        }
    }
}
