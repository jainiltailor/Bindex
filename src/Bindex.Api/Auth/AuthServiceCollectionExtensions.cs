using Bindex.Data;
using Bindex.Data.Store;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Identity;

namespace Bindex.Api.Auth;

public static partial class AuthServiceCollectionExtensions
{
    /// <summary>Cookie sign-in with Bindex's own accounts, or (only when configured) no sign-in at all.</summary>
    public static IServiceCollection AddBindexAuth(this IServiceCollection services, IConfiguration configuration)
    {
        var section = configuration.GetSection(AuthSettings.SectionName);
        services.Configure<AuthSettings>(section);
        var settings = section.Get<AuthSettings>() ?? new AuthSettings();
        var oidcSection = configuration.GetSection(OidcSettings.SectionName);
        services.Configure<OidcSettings>(oidcSection);
        var oidc = oidcSection.Get<OidcSettings>() ?? new OidcSettings();

        services.AddDataProtection().SetApplicationName("Bindex").PersistKeysToDbContext<BindexDbContext>();
        services.AddScoped<IPasswordHasher<PlatformUser>, PasswordHasher<PlatformUser>>();
        services.AddScoped<AccountService>();
        services.AddAuthorization(BindexPolicies.Register);

        if (settings.IsDisabled)
        {
            services.AddAuthentication(DisabledAuthHandler.SchemeName)
                .AddScheme<AuthenticationSchemeOptions, DisabledAuthHandler>(DisabledAuthHandler.SchemeName, _ => { });
            return services;
        }

        var authentication = services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
            .AddCookie(options =>
            {
                options.Cookie.Name = "bindex.session";
                options.Cookie.HttpOnly = true;
                options.Cookie.SameSite = SameSiteMode.Strict;
                options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
                options.ExpireTimeSpan = TimeSpan.FromHours(Math.Max(1, settings.SessionHours));
                options.SlidingExpiration = true;

                // An API answers with status codes; the web app shows its own sign-in page.
                options.Events.OnRedirectToLogin = context =>
                {
                    context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                    return Task.CompletedTask;
                };
                options.Events.OnRedirectToAccessDenied = context =>
                {
                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                    return Task.CompletedTask;
                };

                // Disabled accounts, and accounts whose password or role changed, are signed out on their next request.
                options.Events.OnValidatePrincipal = async context =>
                {
                    // Identity-provider sign-ins have no local account: the cookie's lifetime bounds them.
                    if (context.Principal?.FindFirst(OidcSettings.AuthSourceClaim)?.Value == OidcSettings.AuthSourceValue)
                    {
                        return;
                    }

                    var accounts = context.HttpContext.RequestServices.GetRequiredService<AccountService>();
                    if (context.Principal is null || !await accounts.IsStillValidAsync(context.Principal, context.HttpContext.RequestAborted))
                    {
                        context.RejectPrincipal();
                        await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
                    }
                };
            });

        if (oidc.Enabled)
        {
            AddOidc(authentication, oidc);
        }

        return services;
    }

    private static void AddOidc(AuthenticationBuilder authentication, OidcSettings oidc)
    {
        var problems = oidc.Validate();
        if (problems.Count > 0)
        {
            throw new InvalidOperationException("Single sign-on (Bindex:Auth:Oidc) is enabled but not usable:\n- " + string.Join("\n- ", problems));
        }

        authentication.AddOpenIdConnect(OidcSettings.SchemeName, options =>
        {
            options.SignInScheme = CookieAuthenticationDefaults.AuthenticationScheme;
            options.Authority = oidc.Authority;
            options.ClientId = oidc.ClientId;
            options.ClientSecret = oidc.ClientSecret;
            options.ResponseType = "code";
            options.UsePkce = true;
            options.SaveTokens = false;
            options.MapInboundClaims = false;
            options.CallbackPath = oidc.CallbackPath;
            options.RequireHttpsMetadata = oidc.RequireHttpsMetadata;
            options.Scope.Clear();
            foreach (var scope in oidc.Scopes.Distinct(StringComparer.Ordinal))
            {
                options.Scope.Add(scope);
            }

            options.Events.OnTokenValidated = context =>
            {
                var role = OidcRoleMapper.Map(context.Principal?.Claims ?? [], oidc);
                if (role is null)
                {
                    context.HandleResponse();
                    context.Response.Redirect("/?signin=no-role");
                    return Task.CompletedTask;
                }

                context.Principal = OidcRoleMapper.CreatePrincipal(context.Principal!, role.Value);
                return Task.CompletedTask;
            };
            options.Events.OnRemoteFailure = context =>
            {
                context.HandleResponse();
                context.Response.Redirect("/?signin=failed");
                return Task.CompletedTask;
            };
        });
    }

    /// <summary>Warns loudly when sign-in is off, and creates the bootstrap administrator when configured.</summary>
    public static async Task InitialiseBindexAuthAsync(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);
        var settings = app.Configuration.GetSection(AuthSettings.SectionName).Get<AuthSettings>() ?? new AuthSettings();
        if (settings.IsDisabled)
        {
            LogAuthDisabled(app.Logger);
            return;
        }

        await using var scope = app.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<AccountService>().EnsureBootstrapAdminAsync(CancellationToken.None);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Sign-in is DISABLED (Bindex:Auth:Mode=Disabled): every request acts as an administrator. Never use this outside local development.")]
    private static partial void LogAuthDisabled(ILogger logger);
}
