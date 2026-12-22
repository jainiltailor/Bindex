namespace Bindex.DemoEstate;

/// <summary>A person in the HR export. <see cref="Email"/> is the canonical (lower-case) address.</summary>
public sealed record Person(
    string EmployeeId,
    string FirstName,
    string LastName,
    string Email,
    string HrEmail,
    string AdLogin,
    string Department,
    string? ManagerId,
    bool IsLeaver,
    DateOnly StartDate,
    DateOnly? LeaveDate);

/// <summary>A site that hosts cameras.</summary>
public sealed record Site(string Code, string Name, int Octet);

/// <summary>A detection model release that cameras run.</summary>
public sealed record ModelRelease(string Name, string Version)
{
    public string Key => $"{Name}@{Version}";
}

/// <summary>
/// One row of the camera operations table. Several rows can describe the same physical
/// device (re-registrations); <see cref="Mac"/> (canonical, 12 lower-case hex digits) identifies it.
/// </summary>
public sealed record CameraRow(
    int CameraId,
    string Serial,
    string Name,
    string SiteCode,
    string Mac,
    string MacAsStored,
    string IpAddress,
    ModelRelease Model,
    DateOnly ModelDeployedOn,
    bool IsActive,
    string? OperatorEmail,
    string? OperatorEmailAsStored);

/// <summary>One historical model deployment on a camera.</summary>
public sealed record Deployment(int DeploymentId, string Serial, ModelRelease Model, DateOnly DeployedOn, string DeployedByEmail);

/// <summary>A directory group. <see cref="ParentName"/> makes groups nest.</summary>
public sealed record AccessGroup(int GroupId, string Name, string? ParentName);

/// <summary>A user's membership of a group, keyed by directory login as the access system stores it.</summary>
public sealed record Membership(string GroupName, string LoginAsStored, string Email);

/// <summary>A permission grant as stored in the access control system.</summary>
public sealed record AccessGrant(
    int GrantId,
    string PrincipalType,
    string PrincipalRef,
    string Privilege,
    string ResourceType,
    string ResourceRef,
    DateOnly GrantedAt);

/// <summary>
/// One operator sign-in to a camera's live view, as the camera console logs it. The operator is
/// recorded by e-mail exactly as typed; the camera by serial.
/// </summary>
public sealed record ConsoleSession(int SessionId, string Serial, string OperatorEmail, string OperatorEmailAsStored, DateTime StartedAt);

/// <summary>Everything the generator produces, kept in memory so writers and tests can share it.</summary>
public sealed record Estate(
    IReadOnlyList<Site> Sites,
    IReadOnlyList<ModelRelease> Models,
    IReadOnlyList<Person> People,
    IReadOnlyList<CameraRow> Cameras,
    IReadOnlyList<Deployment> Deployments,
    IReadOnlyList<AccessGroup> Groups,
    IReadOnlyList<Membership> Memberships,
    IReadOnlyList<AccessGrant> Grants,
    Day2Changes Day2,
    IReadOnlyList<ConsoleSession> Sessions);

/// <summary>Changes applied on the second day, used to test change detection and the audit log.</summary>
public sealed record Day2Changes(
    IReadOnlyList<(int CameraId, ModelRelease NewModel)> ModelUpgrades,
    IReadOnlyList<int> DeletedCameraIds,
    IReadOnlyList<string> NewLeaverEmployeeIds,
    IReadOnlyList<Person> NewHires);
