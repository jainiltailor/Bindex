using System.Threading.RateLimiting;
using Bindex.Api.Auth;
using Microsoft.Extensions.Options;

namespace Bindex.Api.Security;

/// <summary>Settings for request hardening (section <c>Bindex:Security</c>).</summary>
public sealed class SecuritySettings
{
    public const string SectionName = "Bindex:Security";

    /// <summary>Sign-in and setup attempts allowed per client address per minute.</summary>
    public int SignInAttemptsPerMinute { get; set; } = 20;

    /// <summary>Largest request body accepted, in bytes. Mappings and settings are small; 5 MB is generous.</summary>
    public long MaxRequestBodyBytes { get; set; } = 5 * 1024 * 1024;
}

/// <summary>
/// Defence in depth for the API: security headers on every response, a rate limit on sign-in, a size limit on
/// request bodies, and a header that cookie-authenticated changes must carry (a cross-site form cannot set it).
/// </summary>
public static class Hardening
{
    /// <summary>Header the web app sends with every change. Browsers do not let another site add it to a request.</summary>
    public const string ClientHeader = "X-Bindex-Client";

    public const string SignInPolicy = "sign-in";

    public static WebApplicationBuilder AddBindexHardening(this WebApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var section = builder.Configuration.GetSection(SecuritySettings.SectionName);
        builder.Services.Configure<SecuritySettings>(section);
        var settings = section.Get<SecuritySettings>() ?? new SecuritySettings();

        builder.WebHost.ConfigureKestrel(options => options.Limits.MaxRequestBodySize = settings.MaxRequestBodyBytes);

        builder.Services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.AddPolicy(SignInPolicy, http => RateLimitPartition.GetFixedWindowLimiter(
                http.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = Math.Max(1, settings.SignInAttemptsPerMinute),
                    Window = TimeSpan.FromMinutes(1),
                    QueueLimit = 0,
                }));
        });

        return builder;
    }

    public static WebApplication UseBindexHardening(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

        app.Use(async (http, next) =>
        {
            var headers = http.Response.Headers;
            headers["X-Content-Type-Options"] = "nosniff";
            headers["X-Frame-Options"] = "DENY";
            headers["Referrer-Policy"] = "no-referrer";
            if (http.Request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase))
            {
                // API answers are data, never pages: nothing in them may run, frame or be cached.
                headers["Content-Security-Policy"] = "default-src 'none'; frame-ancestors 'none'";
                headers.CacheControl = "no-store";
            }

            await next();
        });

        var auth = app.Services.GetRequiredService<IOptions<AuthSettings>>().Value;
        if (!auth.IsDisabled)
        {
            app.Use(async (http, next) =>
            {
                if (IsChange(http.Request.Method)
                    && http.GetEndpoint() is not null
                    && http.Request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase)
                    && !http.Request.Headers.ContainsKey(ClientHeader))
                {
                    http.Response.StatusCode = StatusCodes.Status403Forbidden;
                    await http.Response.WriteAsJsonAsync(new { error = $"Changes must send the {ClientHeader} header." });
                    return;
                }

                await next();
            });
        }

        app.UseRateLimiter();
        return app;
    }

    private static bool IsChange(string method) =>
        !(HttpMethods.IsGet(method) || HttpMethods.IsHead(method) || HttpMethods.IsOptions(method));
}
