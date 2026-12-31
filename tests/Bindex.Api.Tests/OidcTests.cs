using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Bindex.Api.Auth;
using Bindex.Data.Store;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

namespace Bindex.Api.Tests;

public class OidcSettingsTests
{
    private static OidcSettings Valid() => new()
    {
        Enabled = true,
        Authority = "https://login.example.test/tenant/v2.0",
        ClientId = "bindex",
        ClientSecret = "secret",
        RoleMappings = new(StringComparer.Ordinal) { ["Bindex.Admins"] = "Admin", ["Bindex.Mappers"] = "Mapper" },
    };

    [Fact]
    public void DisabledSettingsNeedNothing() => Assert.Empty(new OidcSettings().Validate());

    [Fact]
    public void ValidSettingsHaveNoProblems() => Assert.Empty(Valid().Validate());

    [Fact]
    public void ExplainsEveryMissingOrWrongSetting()
    {
        var settings = new OidcSettings
        {
            Enabled = true,
            Authority = "http://login.example.test",
            RoleMappings = new(StringComparer.Ordinal) { ["x"] = "Superuser" },
            CallbackPath = "callback",
        };

        var problems = settings.Validate();

        Assert.Contains(problems, p => p.Contains("https://", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.Contains("ClientId", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.Contains("ClientSecret", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.Contains("Superuser", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.Contains("CallbackPath", StringComparison.Ordinal));
    }

    [Fact]
    public void RequiresSomeWayToGiveARole()
    {
        var settings = Valid();
        settings.RoleMappings.Clear();
        Assert.Contains(settings.Validate(), p => p.Contains("RoleMappings or DefaultRole", StringComparison.Ordinal));
    }

    [Fact]
    public void HighestMappedRoleWins()
    {
        var claims = new[] { new Claim("roles", "Bindex.Mappers"), new Claim("roles", "Bindex.Admins"), new Claim("roles", "Other") };
        Assert.Equal(PlatformRole.Admin, OidcRoleMapper.Map(claims, Valid()));
    }

    [Fact]
    public void FallsBackToTheDefaultRoleOrRefuses()
    {
        var unmapped = new[] { new Claim("roles", "Somebody.Else") };
        Assert.Null(OidcRoleMapper.Map(unmapped, Valid()));

        var withDefault = Valid();
        withDefault.DefaultRole = "viewer";
        Assert.Equal(PlatformRole.Viewer, OidcRoleMapper.Map(unmapped, withDefault));
    }

    [Fact]
    public void UsesTheConfiguredClaim()
    {
        var settings = Valid();
        settings.RoleClaim = "groups";
        Assert.Null(OidcRoleMapper.Map([new Claim("roles", "Bindex.Admins")], settings));
        Assert.Equal(PlatformRole.Admin, OidcRoleMapper.Map([new Claim("groups", "Bindex.Admins")], settings));
    }

    [Fact]
    public void BuildsAPrincipalWithoutALocalAccount()
    {
        var external = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim("sub", "abc-123"), new Claim("preferred_username", "priya@example.test"), new Claim("name", "Priya Shah")], "oidc"));

        var principal = OidcRoleMapper.CreatePrincipal(external, PlatformRole.Mapper);

        Assert.Equal("priya@example.test", principal.Identity?.Name);
        Assert.Equal("Mapper", principal.FindFirstValue(ClaimTypes.Role));
        Assert.Equal("Priya Shah", principal.FindFirstValue(AccountService.DisplayNameClaim));
        Assert.Equal(OidcSettings.AuthSourceValue, principal.FindFirstValue(OidcSettings.AuthSourceClaim));
    }
}

/// <summary>Local sign-in plus single sign-on against a provider whose discovery document is set in memory.</summary>
public sealed class OidcApiFactory : DemoApiFactory
{
    protected override string AuthMode => "Local";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        base.ConfigureWebHost(builder);
        builder.UseSetting("Bindex:Auth:Oidc:Enabled", "true");
        builder.UseSetting("Bindex:Auth:Oidc:Authority", "https://idp.example.test");
        builder.UseSetting("Bindex:Auth:Oidc:ClientId", "bindex-web");
        builder.UseSetting("Bindex:Auth:Oidc:ClientSecret", "test-secret");
        builder.UseSetting("Bindex:Auth:Oidc:ButtonText", "Sign in with Example");
        builder.UseSetting("Bindex:Auth:Oidc:RoleMappings:Bindex.Admins", "Admin");
        builder.ConfigureTestServices(services =>
            services.PostConfigure<OpenIdConnectOptions>(OidcSettings.SchemeName, options =>
            {
                options.Configuration = new OpenIdConnectConfiguration
                {
                    Issuer = "https://idp.example.test",
                    AuthorizationEndpoint = "https://idp.example.test/authorize",
                    TokenEndpoint = "https://idp.example.test/token",
                };
                options.ConfigurationManager = new StaticConfigurationManager<OpenIdConnectConfiguration>(options.Configuration);
            }));
    }
}

public class OidcApiTests(OidcApiFactory factory) : IClassFixture<OidcApiFactory>
{
    [PostgresFact]
    public async Task SignInPageOffersSingleSignOn()
    {
        var status = await factory.CreateClient().GetFromJsonAsync<JsonElement>(new Uri("/api/auth/status", UriKind.Relative));

        Assert.True(status.GetProperty("singleSignOn").GetBoolean());
        Assert.Equal("Sign in with Example", status.GetProperty("singleSignOnText").GetString());
    }

    [PostgresFact]
    public async Task SignInRedirectsToTheProviderWithAuthorizationCodeAndPkce()
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        var response = await client.GetAsync(new Uri("/api/auth/oidc/login?returnUrl=/entities", UriKind.Relative));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var location = response.Headers.Location!.ToString();
        Assert.StartsWith("https://idp.example.test/authorize?", location, StringComparison.Ordinal);
        Assert.Contains("client_id=bindex-web", location, StringComparison.Ordinal);
        Assert.Contains("response_type=code", location, StringComparison.Ordinal);
        Assert.Contains("code_challenge=", location, StringComparison.Ordinal);
        Assert.Contains("code_challenge_method=S256", location, StringComparison.Ordinal);
        Assert.DoesNotContain("test-secret", location, StringComparison.Ordinal);
    }

    [PostgresFact]
    public async Task LocalAccountsStillWork()
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        client.DefaultRequestHeaders.Add("X-Bindex-Client", "tests");
        var setup = await client.PostAsJsonAsync(new Uri("/api/auth/setup", UriKind.Relative),
            new { userName = "admin", displayName = "Admin", password = "admin-password-123" });
        Assert.Equal(HttpStatusCode.OK, setup.StatusCode);

        var me = await client.GetFromJsonAsync<JsonElement>(new Uri("/api/auth/me", UriKind.Relative));
        Assert.Equal("admin", me.GetProperty("userName").GetString());
        Assert.Equal("Admin", me.GetProperty("role").GetString());
    }
}

public class OidcStartupTests
{
    [Fact]
    public void RefusesToStartWithUnusableSingleSignOnSettings()
    {
        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseSetting("Bindex:Auth:Mode", "Local");
            b.UseSetting("Bindex:Auth:Oidc:Enabled", "true");
            b.UseSetting("Bindex:Auth:Oidc:Authority", "https://idp.example.test");
        });

        var error = Assert.ThrowsAny<Exception>(() => factory.CreateClient());
        Assert.Contains("ClientId is required", error.ToString(), StringComparison.Ordinal);
    }
}
