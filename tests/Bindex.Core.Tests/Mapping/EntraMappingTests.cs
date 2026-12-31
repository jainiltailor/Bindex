using Bindex.Connectors;
using Bindex.Core.Mapping;
using Bindex.Core.Model;

namespace Bindex.Core.Tests.Mapping;

public class EntraMappingTests
{
    private static SourceRow Row(string obj, Dictionary<string, object?> values, params string[] key) =>
        new(new SourceObjectRef(null, obj), key.ToDictionary(k => k, k => values[k], StringComparer.Ordinal), values);

    [Fact]
    public void MapsGraphUsersGroupsMembershipsAssignmentsAndSignIns()
    {
        var mapping = DemoFiles.Load("entra_id.yaml");

        var user = MappingEngine.Apply(mapping, Row("users", new()
        {
            ["id"] = "u1", ["userPrincipalName"] = "Ann@Contoso.example", ["mail"] = null, ["displayName"] = "Ann",
            ["accountEnabled"] = false, ["department"] = "Security", ["jobTitle"] = null,
        }, "id"));
        var group = MappingEngine.Apply(mapping, Row("groups", new() { ["id"] = "g1", ["displayName"] = " Camera Admins ", ["securityEnabled"] = true }, "id"));
        var member = MappingEngine.Apply(mapping, Row("group_members", new()
        {
            ["parent.id"] = "g1", ["parent.displayName"] = "Camera Admins", ["id"] = "u1", ["userPrincipalName"] = "ann@contoso.example",
        }, "parent.id", "id"));
        var deviceMember = MappingEngine.Apply(mapping, Row("group_members", new()
        {
            ["parent.id"] = "g1", ["parent.displayName"] = "Camera Admins", ["id"] = "d1", ["userPrincipalName"] = null,
        }, "parent.id", "id"));
        var assignment = MappingEngine.Apply(mapping, Row("app_role_assignments", new()
        {
            ["id"] = "a1", ["principalId"] = "u1", ["resourceDisplayName"] = "Camera Console", ["appRoleId"] = "r1",
            ["parent.id"] = "u1", ["parent.userPrincipalName"] = "ann@contoso.example",
        }, "id"));
        var signIn = MappingEngine.Apply(mapping, Row("sign_ins", new()
        {
            ["id"] = "s1", ["createdDateTime"] = "2026-12-20T09:15:00Z", ["userPrincipalName"] = "ANN@contoso.example",
            ["status.errorCode"] = 50126L, ["appDisplayName"] = "Camera Console", ["ipAddress"] = "10.0.0.5", ["clientAppUsed"] = "Browser",
        }, "id"));

        var person = Assert.Single(user.Entities);
        Assert.Equal(EntityType.User, person.Type);
        Assert.Equal("ann@contoso.example", person.Key);
        Assert.Equal("u1", person.MatchKeys["entra_id"]);
        Assert.Equal("Disabled", person.Status);
        Assert.Equal("Camera Admins", Assert.Single(group.Entities).Key);

        var membership = Assert.Single(member.Relationships);
        Assert.Equal("MEMBER_OF", membership.Type);
        Assert.Equal("u1", membership.From.Value);
        Assert.Equal("g1", membership.To.Value);
        Assert.Empty(deviceMember.Relationships);

        Assert.Equal("camera console", Assert.Single(assignment.Entities).Key);
        var grant = Assert.Single(assignment.Grants);
        Assert.Equal("app-role:r1", grant.Privilege);

        var activity = Assert.Single(signIn.AllActivities);
        Assert.Equal("sign_in_failed", activity.EventType);
        Assert.Empty(user.Issues.Concat(group.Issues).Concat(member.Issues).Concat(assignment.Issues).Concat(signIn.Issues));
    }
}
