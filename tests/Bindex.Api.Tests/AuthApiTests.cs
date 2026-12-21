using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Bindex.Api.Tests;

/// <summary>Hosts the API with Bindex's own sign-in turned on.</summary>
public sealed class AuthApiFactory : DemoApiFactory
{
    protected override string AuthMode => "Local";
}

public class AuthApiTests(AuthApiFactory factory) : IClassFixture<AuthApiFactory>
{
    private const string AdminPassword = "admin-password-123";

    [PostgresFact]
    public async Task FirstRunSetupThenRolesDecideWhatEachAccountCanDo()
    {
        var admin = await AdminAsync();

        // Anonymous callers see only the public endpoints.
        var anonymous = NewClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(Url("/api/entities"))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(Url("/api/auth/me"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await anonymous.GetAsync(Url("/api/info"))).StatusCode);
        Assert.False((await Json(await anonymous.GetAsync(Url("/api/auth/status")))).GetProperty("setupRequired").GetBoolean());

        // Setup can only happen once.
        var again = await anonymous.PostAsJsonAsync(Url("/api/auth/setup"), new { userName = "intruder", displayName = "X", password = "another-password-1" });
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);

        var viewer = await AccountAsync(admin, "vera", "Viewer");
        var auditor = await AccountAsync(admin, "aud", "Auditor");
        var mapper = await AccountAsync(admin, "max", "Mapper");

        // Mapper can change data; viewer and auditor cannot.
        Assert.Equal(HttpStatusCode.OK, (await mapper.PostAsync(Url("/api/demo/sync?day=1"), null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.PostAsync(Url("/api/demo/sync?day=1"), null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await auditor.PostAsync(Url("/api/sync"), null)).StatusCode);

        // Everyone can read.
        Assert.Equal(HttpStatusCode.OK, (await viewer.GetAsync(Url("/api/entities?q=priya"))).StatusCode);

        // Audit export is for auditors and administrators.
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.GetAsync(Url("/api/audit/export"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await mapper.GetAsync(Url("/api/audit/report"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await auditor.GetAsync(Url("/api/audit/report"))).StatusCode);

        // Only administrators manage accounts.
        Assert.Equal(HttpStatusCode.Forbidden, (await mapper.GetAsync(Url("/api/users"))).StatusCode);
        var list = await Json(await admin.GetAsync(Url("/api/users")));
        Assert.True(list.GetArrayLength() >= 4);

        var me = await Json(await auditor.GetAsync(Url("/api/auth/me")));
        Assert.Equal("Auditor", me.GetProperty("role").GetString());
        Assert.False(me.GetProperty("authDisabled").GetBoolean());

        // Signing out ends the session.
        Assert.Equal(HttpStatusCode.NoContent, (await viewer.PostAsync(Url("/api/auth/logout"), null)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await viewer.GetAsync(Url("/api/entities"))).StatusCode);
    }

    [PostgresFact]
    public async Task LockoutResetDisableAndTheLastAdministrator()
    {
        var admin = await AdminAsync();
        var lena = await AccountAsync(admin, "lena", "Viewer");
        var lenaId = (await Json(await lena.GetAsync(Url("/api/auth/me")))).GetProperty("id").GetString();

        // Five wrong passwords lock the account; then even the right one is refused, with the same message.
        var client = NewClient();
        for (var i = 0; i < 5; i++)
        {
            var wrong = await client.PostAsJsonAsync(Url("/api/auth/login"), new { userName = "lena", password = "not-the-password" });
            Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        }

        var locked = await client.PostAsJsonAsync(Url("/api/auth/login"), new { userName = "lena", password = Password("lena") });
        Assert.Equal(HttpStatusCode.Unauthorized, locked.StatusCode);
        var unknown = await client.PostAsJsonAsync(Url("/api/auth/login"), new { userName = "nobody", password = "whatever-password" });
        Assert.Equal((await Json(locked)).GetProperty("detail").GetString(), (await Json(unknown)).GetProperty("detail").GetString());

        // An administrator resets the password: the lock clears and old sessions end.
        var reset = await admin.PostAsJsonAsync(Url($"/api/users/{lenaId}/password"), new { password = "brand-new-password-9" });
        Assert.Equal(HttpStatusCode.OK, reset.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await lena.GetAsync(Url("/api/entities"))).StatusCode);
        var fresh = NewClient();
        Assert.Equal(HttpStatusCode.OK, (await fresh.PostAsJsonAsync(Url("/api/auth/login"), new { userName = "LENA", password = "brand-new-password-9" })).StatusCode);

        // Disabling the account ends that session on its next request.
        Assert.Equal(HttpStatusCode.OK, (await admin.PatchAsJsonAsync(Url($"/api/users/{lenaId}"), new { isDisabled = true })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await fresh.GetAsync(Url("/api/entities"))).StatusCode);

        // Weak passwords and duplicate names are refused.
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync(Url("/api/users"), new { userName = "short", displayName = "S", password = "short", role = "Viewer" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync(Url("/api/users"), new { userName = "Lena", displayName = "L", password = "long-enough-password", role = "Viewer" })).StatusCode);

        // The last active administrator cannot be demoted or disabled.
        var adminId = (await Json(await admin.GetAsync(Url("/api/auth/me")))).GetProperty("id").GetString();
        var demote = await admin.PatchAsJsonAsync(Url($"/api/users/{adminId}"), new { role = "Viewer" });
        Assert.Equal(HttpStatusCode.BadRequest, demote.StatusCode);
        Assert.Contains("last active administrator", (await Json(demote)).GetProperty("detail").GetString(), StringComparison.Ordinal);
    }

    private HttpClient NewClient()
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        client.DefaultRequestHeaders.Add("X-Bindex-Client", "tests");
        return client;
    }

    /// <summary>Completes first-run setup if nobody has yet, otherwise signs in as that administrator.</summary>
    private async Task<HttpClient> AdminAsync()
    {
        var client = NewClient();
        var setup = await client.PostAsJsonAsync(Url("/api/auth/setup"), new { userName = "root", displayName = "Root", password = AdminPassword });
        if (setup.StatusCode == HttpStatusCode.Conflict)
        {
            (await client.PostAsJsonAsync(Url("/api/auth/login"), new { userName = "root", password = AdminPassword })).EnsureSuccessStatusCode();
        }
        else
        {
            Assert.Equal(HttpStatusCode.OK, setup.StatusCode);
            Assert.Equal("Admin", (await Json(setup)).GetProperty("role").GetString());
        }

        return client;
    }

    private async Task<HttpClient> AccountAsync(HttpClient admin, string userName, string role)
    {
        var created = await admin.PostAsJsonAsync(Url("/api/users"), new { userName, displayName = userName, password = Password(userName), role });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var client = NewClient();
        (await client.PostAsJsonAsync(Url("/api/auth/login"), new { userName, password = Password(userName) })).EnsureSuccessStatusCode();
        return client;
    }

    private static string Password(string userName) => $"{userName}-password-123";

    private static Uri Url(string path) => new(path, UriKind.Relative);

    private static async Task<JsonElement> Json(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
}
