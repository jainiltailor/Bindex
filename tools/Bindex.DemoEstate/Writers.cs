using System.Globalization;
using System.Text;

namespace Bindex.DemoEstate;

/// <summary>Renders an <see cref="Estate"/> as the files each source system would hold.</summary>
public static class Writers
{
    private const int InsertBatchSize = 100;
    private static readonly DateOnly Day2 = new(2026, 1, 6);

    public static string CameraOpsSqlServer(Estate estate)
    {
        var sql = new StringBuilder();
        sql.AppendLine("-- Camera operations database (SQL Server). Generated demo data; do not edit by hand.");
        sql.AppendLine("IF DB_ID(N'CameraOps') IS NULL CREATE DATABASE CameraOps;");
        sql.AppendLine("GO");
        sql.AppendLine("USE CameraOps;");
        sql.AppendLine("GO");
        sql.AppendLine("IF SCHEMA_ID(N'cam') IS NULL EXEC(N'CREATE SCHEMA cam');");
        sql.AppendLine("GO");
        sql.AppendLine("DROP TABLE IF EXISTS cam.ConsoleSessions;");
        sql.AppendLine("DROP TABLE IF EXISTS cam.ModelDeployments;");
        sql.AppendLine("DROP TABLE IF EXISTS cam.Cameras;");
        sql.AppendLine("CREATE TABLE cam.Cameras (");
        sql.AppendLine("    CameraId        int            NOT NULL PRIMARY KEY,");
        sql.AppendLine("    CameraSerial    nvarchar(20)   NOT NULL,");
        sql.AppendLine("    Name            nvarchar(50)   NOT NULL,");
        sql.AppendLine("    SiteCode        nvarchar(10)   NOT NULL,");
        sql.AppendLine("    MacAddr         nvarchar(20)   NOT NULL,");
        sql.AppendLine("    IpAddr          varchar(15)    NOT NULL,");
        sql.AppendLine("    ModelName       nvarchar(50)   NOT NULL,");
        sql.AppendLine("    ModelVer        nvarchar(10)   NOT NULL,");
        sql.AppendLine("    ModelDeployedOn date           NOT NULL,");
        sql.AppendLine("    IsActive        bit            NOT NULL,");
        sql.AppendLine("    OperatorEmail   nvarchar(200)  NULL,");
        sql.AppendLine("    UpdatedAt       datetime2(0)   NOT NULL");
        sql.AppendLine(");");
        sql.AppendLine("CREATE TABLE cam.ModelDeployments (");
        sql.AppendLine("    DeploymentId    int            NOT NULL PRIMARY KEY,");
        sql.AppendLine("    CameraSerial    nvarchar(20)   NOT NULL,");
        sql.AppendLine("    ModelName       nvarchar(50)   NOT NULL,");
        sql.AppendLine("    ModelVer        nvarchar(10)   NOT NULL,");
        sql.AppendLine("    DeployedOn      date           NOT NULL,");
        sql.AppendLine("    DeployedBy      nvarchar(200)  NOT NULL");
        sql.AppendLine(");");
        sql.AppendLine("CREATE TABLE cam.ConsoleSessions (");
        sql.AppendLine("    SessionId       int            NOT NULL PRIMARY KEY,");
        sql.AppendLine("    CameraSerial    nvarchar(20)   NOT NULL,");
        sql.AppendLine("    OperatorEmail   nvarchar(200)  NOT NULL,");
        sql.AppendLine("    StartedAt       datetime2(0)   NOT NULL");
        sql.AppendLine(");");
        sql.AppendLine("GO");

        AppendInserts(sql, "cam.Cameras",
            "CameraId, CameraSerial, Name, SiteCode, MacAddr, IpAddr, ModelName, ModelVer, ModelDeployedOn, IsActive, OperatorEmail, UpdatedAt",
            estate.Cameras.Select(c => string.Join(", ",
                Int(c.CameraId), NStr(c.Serial), NStr(c.Name), NStr(c.SiteCode), NStr(c.MacAsStored), Str(c.IpAddress),
                NStr(c.Model.Name), NStr(c.Model.Version), Date(c.ModelDeployedOn), c.IsActive ? "1" : "0",
                c.OperatorEmailAsStored is null ? "NULL" : NStr(c.OperatorEmailAsStored), DateTime(c.ModelDeployedOn))),
            sqlServer: true);

        AppendInserts(sql, "cam.ModelDeployments",
            "DeploymentId, CameraSerial, ModelName, ModelVer, DeployedOn, DeployedBy",
            estate.Deployments.Select(d => string.Join(", ",
                Int(d.DeploymentId), NStr(d.Serial), NStr(d.Model.Name), NStr(d.Model.Version), Date(d.DeployedOn), NStr(d.DeployedByEmail))),
            sqlServer: true);

        AppendInserts(sql, "cam.ConsoleSessions",
            "SessionId, CameraSerial, OperatorEmail, StartedAt",
            estate.Sessions.Select(s => string.Join(", ",
                Int(s.SessionId), NStr(s.Serial), NStr(s.OperatorEmailAsStored), Timestamp(s.StartedAt))),
            sqlServer: true);

        return sql.ToString();
    }

    public static string CameraOpsDay2SqlServer(Estate estate)
    {
        var sql = new StringBuilder();
        sql.AppendLine("-- Day 2 changes to the camera operations database: model upgrades and removed cameras.");
        sql.AppendLine("USE CameraOps;");
        sql.AppendLine("GO");

        var byId = estate.Cameras.ToDictionary(c => c.CameraId);
        var nextDeployment = estate.Deployments.Count + 1;
        foreach (var (cameraId, model) in estate.Day2.ModelUpgrades)
        {
            var camera = byId[cameraId];
            sql.AppendLine(CultureInfo.InvariantCulture,
                $"UPDATE cam.Cameras SET ModelVer = {NStr(model.Version)}, ModelDeployedOn = {Date(Day2)}, UpdatedAt = {DateTime(Day2)} WHERE CameraId = {cameraId};");
            sql.AppendLine(CultureInfo.InvariantCulture,
                $"INSERT INTO cam.ModelDeployments (DeploymentId, CameraSerial, ModelName, ModelVer, DeployedOn, DeployedBy) VALUES ({nextDeployment++}, {NStr(camera.Serial)}, {NStr(model.Name)}, {NStr(model.Version)}, {Date(Day2)}, N'release.pipeline@{GeneratorOptions.EmailDomain}');");
        }

        sql.AppendLine(CultureInfo.InvariantCulture,
            $"DELETE FROM cam.Cameras WHERE CameraId IN ({string.Join(", ", estate.Day2.DeletedCameraIds)});");
        sql.AppendLine("GO");
        return sql.ToString();
    }

    public static string AccessControlPostgres(Estate estate)
    {
        var sql = new StringBuilder();
        sql.AppendLine("-- Access control database (PostgreSQL). Generated demo data; do not edit by hand.");
        sql.AppendLine("-- Groups nest by name and grants reference principals and resources by text: there are no foreign keys.");
        sql.AppendLine("CREATE SCHEMA IF NOT EXISTS ac;");
        sql.AppendLine("DROP TABLE IF EXISTS ac.grants, ac.group_members, ac.groups;");
        sql.AppendLine("CREATE TABLE ac.groups (");
        sql.AppendLine("    group_id          integer PRIMARY KEY,");
        sql.AppendLine("    group_name        text    NOT NULL UNIQUE,");
        sql.AppendLine("    parent_group_name text    NULL");
        sql.AppendLine(");");
        sql.AppendLine("CREATE TABLE ac.group_members (");
        sql.AppendLine("    group_name   text NOT NULL,");
        sql.AppendLine("    member_login text NOT NULL");
        sql.AppendLine(");");
        sql.AppendLine("CREATE TABLE ac.grants (");
        sql.AppendLine("    grant_id       integer PRIMARY KEY,");
        sql.AppendLine("    principal_type text    NOT NULL,");
        sql.AppendLine("    principal_ref  text    NOT NULL,");
        sql.AppendLine("    privilege      text    NOT NULL,");
        sql.AppendLine("    resource_type  text    NOT NULL,");
        sql.AppendLine("    resource_ref   text    NOT NULL,");
        sql.AppendLine("    granted_at     date    NOT NULL");
        sql.AppendLine(");");

        AppendInserts(sql, "ac.groups", "group_id, group_name, parent_group_name",
            estate.Groups.Select(g => string.Join(", ", Int(g.GroupId), Str(g.Name), g.ParentName is null ? "NULL" : Str(g.ParentName))),
            sqlServer: false);

        AppendInserts(sql, "ac.group_members", "group_name, member_login",
            estate.Memberships.Select(m => string.Join(", ", Str(m.GroupName), Str(m.LoginAsStored))),
            sqlServer: false);

        AppendInserts(sql, "ac.grants", "grant_id, principal_type, principal_ref, privilege, resource_type, resource_ref, granted_at",
            estate.Grants.Select(g => string.Join(", ",
                Int(g.GrantId), Str(g.PrincipalType), Str(g.PrincipalRef), Str(g.Privilege), Str(g.ResourceType), Str(g.ResourceRef), Date(g.GrantedAt))),
            sqlServer: false);

        return sql.ToString();
    }

    public static string HrExportCsv(Estate estate, bool day2)
    {
        var leavers = day2 ? estate.Day2.NewLeaverEmployeeIds.ToHashSet(StringComparer.Ordinal) : [];
        var people = day2 ? estate.People.Concat(estate.Day2.NewHires) : estate.People;

        var csv = new StringBuilder();
        csv.AppendLine("employee_id,first_name,last_name,work_email,department,manager_id,status,start_date,leave_date,ad_login");
        foreach (var p in people)
        {
            var isLeaver = p.IsLeaver || leavers.Contains(p.EmployeeId);
            DateOnly? leave = p.LeaveDate ?? (isLeaver ? Day2 : null);
            AppendCsvRow(csv,
                p.EmployeeId, p.FirstName, p.LastName, p.HrEmail, p.Department, p.ManagerId ?? string.Empty,
                isLeaver ? "Leaver" : "Active", Iso(p.StartDate), leave is null ? string.Empty : Iso(leave.Value), p.AdLogin);
        }

        return csv.ToString();
    }

    /// <summary>Which source records describe the same real-world entity.</summary>
    public static string GroundTruthIdentities(Estate estate)
    {
        var csv = new StringBuilder();
        csv.AppendLine("entity_type,canonical_key,source,source_object,source_key");

        foreach (var p in estate.People)
        {
            AppendCsvRow(csv, "User", p.Email, "hr_export", "hr_export.csv", p.EmployeeId);
        }

        foreach (var m in estate.Memberships.DistinctBy(m => (m.Email, m.LoginAsStored)))
        {
            AppendCsvRow(csv, "User", m.Email, "access_control", "ac.group_members", m.LoginAsStored);
        }

        foreach (var c in estate.Cameras)
        {
            AppendCsvRow(csv, "Device", c.Mac, "camera_ops", "cam.Cameras", c.CameraId.ToString(CultureInfo.InvariantCulture));
        }

        foreach (var g in estate.Groups)
        {
            AppendCsvRow(csv, "Group", g.Name, "access_control", "ac.groups", g.GroupId.ToString(CultureInfo.InvariantCulture));
        }

        return csv.ToString();
    }

    /// <summary>Every true relationship and grant, keyed by canonical keys.</summary>
    public static string GroundTruthLinks(Estate estate)
    {
        var csv = new StringBuilder();
        csv.AppendLine("link_type,from_type,from_key,to_type,to_key,privilege,evidence");

        var emailByLogin = estate.People.ToDictionary(p => p.AdLogin.ToUpperInvariant(), p => p.Email);
        var serialMacs = estate.Cameras
            .GroupBy(c => c.Serial, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Select(c => c.Mac).Distinct().ToList(), StringComparer.OrdinalIgnoreCase);

        foreach (var c in estate.Cameras.Where(c => c.OperatorEmail is not null).DistinctBy(c => c.Mac))
        {
            AppendCsvRow(csv, "ASSIGNED_TO", "Device", c.Mac, "User", c.OperatorEmail!, string.Empty, "same-row");
        }

        foreach (var c in estate.Cameras.DistinctBy(c => c.Mac))
        {
            AppendCsvRow(csv, "RUNS", "Device", c.Mac, "Application", c.Model.Key, string.Empty, "same-row");
        }

        foreach (var c in estate.Cameras.DistinctBy(c => c.Mac))
        {
            AppendCsvRow(csv, "LOCATED_AT", "Device", c.Mac, "Resource", $"site:{c.SiteCode}", string.Empty, "same-row");
        }

        foreach (var m in estate.Memberships.DistinctBy(m => (m.Email, m.GroupName)))
        {
            AppendCsvRow(csv, "MEMBER_OF", "User", m.Email, "Group", m.GroupName, string.Empty, "via-ad-login");
        }

        foreach (var g in estate.Groups.Where(g => g.ParentName is not null))
        {
            AppendCsvRow(csv, "MEMBER_OF", "Group", g.Name, "Group", g.ParentName!, string.Empty, "explicit-column");
        }

        foreach (var grant in estate.Grants)
        {
            var (fromType, fromKey) = grant.PrincipalType == "group"
                ? ("Group", grant.PrincipalRef)
                : ("User", emailByLogin[grant.PrincipalRef.ToUpperInvariant()]);

            string toType, toKey, evidence;
            if (grant.ResourceType == "site")
            {
                (toType, toKey, evidence) = ("Resource", $"site:{grant.ResourceRef}", "explicit-column");
            }
            else
            {
                var macs = serialMacs[grant.ResourceRef];
                (toType, toKey, evidence) = ("Device", macs[0], macs.Count > 1 ? "ambiguous-serial" : "serial-lookup");
            }

            AppendCsvRow(csv, "GRANT", fromType, fromKey, toType, toKey, grant.Privilege, evidence);
        }

        return csv.ToString();
    }

    /// <summary>The changes a sync on day 2 must detect and record in the audit log.</summary>
    public static string GroundTruthDay2Changes(Estate estate)
    {
        var csv = new StringBuilder();
        csv.AppendLine("change_type,entity_type,key,before,after");

        var byId = estate.Cameras.ToDictionary(c => c.CameraId);
        foreach (var (cameraId, model) in estate.Day2.ModelUpgrades)
        {
            var camera = byId[cameraId];
            AppendCsvRow(csv, "edge_changed", "Device", camera.Mac, camera.Model.Key, model.Key);
        }

        foreach (var cameraId in estate.Day2.DeletedCameraIds)
        {
            AppendCsvRow(csv, "entity_removed", "Device", byId[cameraId].Mac, "present", "absent");
        }

        var people = estate.People.ToDictionary(p => p.EmployeeId);
        foreach (var id in estate.Day2.NewLeaverEmployeeIds)
        {
            AppendCsvRow(csv, "attribute_changed", "User", people[id].Email, "Active", "Leaver");
        }

        foreach (var hire in estate.Day2.NewHires)
        {
            AppendCsvRow(csv, "entity_added", "User", hire.Email, "absent", "present");
        }

        return csv.ToString();
    }

    private static void AppendInserts(StringBuilder sql, string table, string columns, IEnumerable<string> rows, bool sqlServer)
    {
        foreach (var batch in rows.Chunk(InsertBatchSize))
        {
            sql.AppendLine(CultureInfo.InvariantCulture, $"INSERT INTO {table} ({columns}) VALUES");
            for (var i = 0; i < batch.Length; i++)
            {
                sql.Append("    (").Append(batch[i]).Append(')').AppendLine(i == batch.Length - 1 ? ";" : ",");
            }

            if (sqlServer)
            {
                sql.AppendLine("GO");
            }
        }
    }

    private static void AppendCsvRow(StringBuilder csv, params string[] values)
    {
        csv.AppendLine(string.Join(',', values.Select(CsvField)));
    }

    private static string CsvField(string value) =>
        value.IndexOfAny([',', '"', '\n', '\r']) >= 0 || value.StartsWith(' ') || value.EndsWith(' ')
            ? $"\"{value.Replace("\"", "\"\"", StringComparison.Ordinal)}\""
            : value;

    private static string Int(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static string Str(string value) => $"'{value.Replace("'", "''", StringComparison.Ordinal)}'";

    private static string NStr(string value) => "N" + Str(value);

    private static string Iso(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string Date(DateOnly date) => $"'{Iso(date)}'";

    private static string DateTime(DateOnly date) => $"'{Iso(date)}T09:00:00'";

    private static string Timestamp(DateTime value) => $"'{value.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture)}'";
}
