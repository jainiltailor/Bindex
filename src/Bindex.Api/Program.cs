using System.Reflection;
using System.Text.Json.Serialization;
using Bindex.Api.Auth;
using Bindex.Api.Contracts;
using Bindex.Api.Demo;
using Bindex.Api.Endpoints;
using Bindex.Api.Security;
using Bindex.Api.Sources;
using Bindex.Data;
using Bindex.Pipeline;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

builder.AddBindexHardening();
builder.Services.AddOpenApi();
builder.Services.ConfigureHttpJsonOptions(options =>
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddProblemDetails();
builder.Services.AddBindexData(
    builder.Configuration.GetConnectionString("Bindex")
        ?? throw new InvalidOperationException("Connection string 'Bindex' is missing."));
builder.Services.AddBindexPipeline();
builder.Services.Configure<Bindex.Data.Policies.PolicyOptions>(
    builder.Configuration.GetSection(Bindex.Data.Policies.PolicyOptions.SectionName));
builder.Services.Configure<Bindex.Data.Sync.AuditRetentionOptions>(
    builder.Configuration.GetSection(Bindex.Data.Sync.AuditRetentionOptions.SectionName));
builder.Services.AddBindexAuth(builder.Configuration);
builder.Services.AddHealthChecks().AddDbContextCheck<BindexDbContext>("database");
builder.Services.AddSingleton<Bindex.Api.Diagnostics.RecentLogs>();
builder.Services.AddSingleton<ILoggerProvider, Bindex.Api.Diagnostics.RecentLogsProvider>();
builder.Services.AddScoped<Bindex.Api.Diagnostics.DiagnosticsBundle>();

var app = builder.Build();

// Self-hosted installs apply database migrations on start-up (set Bindex:Database:MigrateOnStartup).
if (app.Configuration.GetValue<bool>("Bindex:Database:MigrateOnStartup"))
{
    await using var scope = app.Services.CreateAsyncScope();
    await scope.ServiceProvider.GetRequiredService<BindexDbContext>().Database.MigrateAsync();
}

await app.InitialiseBindexAuthAsync();

app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseBindexHardening();
app.UseAuthentication();
app.UseAuthorization();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

var api = app.MapGroup("/api");

// Liveness: the process is up. Runs no dependency checks.
api.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false });

// Readiness: every registered dependency check (the database, later the sources) passes.
api.MapHealthChecks("/health/ready");

api.MapGet("/info", (IHostEnvironment environment) =>
        new ApiInfo("Bindex", ApiVersion.Current, environment.EnvironmentName))
    .WithName("GetInfo");

api.MapAuthEndpoints();

// Everything below needs a signed-in user; anything that changes data also needs the Mapper or Admin role.
var secured = api.MapGroup(string.Empty).RequireReadAndMapperForWrites();
secured.MapEntityEndpoints();
secured.MapAuditEndpoints();
secured.MapSourceEndpoints();
secured.MapMappingEndpoints();
secured.MapReviewEndpoints();
secured.MapPolicyEndpoints();
secured.MapReportEndpoints();
secured.MapOverviewEndpoints();
secured.MapAlertEndpoints();
secured.MapGet("/admin/diagnostics", async (Bindex.Api.Diagnostics.DiagnosticsBundle bundle, TimeProvider clock, CancellationToken ct) =>
        Results.File(await bundle.CreateAsync(ApiVersion.Current, ct), "application/zip",
            $"bindex-diagnostics-{clock.GetUtcNow():yyyyMMdd-HHmmss}.zip"))
    .RequireAuthorization(BindexPolicies.Admin)
    .WithTags("Admin")
    .WithName("DownloadDiagnostics");

if (app.Configuration.GetValue<bool>("Bindex:Demo:Enabled"))
{
    secured.MapDemoEndpoints();
}

await app.RunAsync();

/// <summary>Entry point, exposed so integration tests can host the API in memory.</summary>
public partial class Program;

internal static class ApiVersion
{
    public static string Current { get; } = Read();

    private static string Read()
    {
        var informational = typeof(ApiVersion).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
            .InformationalVersion ?? "0.0.0";

        // Strip build metadata such as "+3f2a9c1" so only the release version is shown.
        var plus = informational.IndexOf('+', StringComparison.Ordinal);
        return plus >= 0 ? informational[..plus] : informational;
    }
}
