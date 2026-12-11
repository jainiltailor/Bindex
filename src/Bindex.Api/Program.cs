using System.Reflection;
using Bindex.Api.Contracts;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddOpenApi();
builder.Services.AddProblemDetails();
builder.Services.AddHealthChecks();

var app = builder.Build();

app.UseExceptionHandler();
app.UseStatusCodePages();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

var api = app.MapGroup("/api");

// Liveness: the process is up. Runs no dependency checks.
api.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false });

// Readiness: every registered dependency check (database, sources) passes.
api.MapHealthChecks("/health/ready");

api.MapGet("/info", (IHostEnvironment environment) =>
        new ApiInfo("Bindex", ApiVersion.Current, environment.EnvironmentName))
    .WithName("GetInfo");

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
