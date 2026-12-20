using System.Globalization;
using Bindex.Data.Reports;

namespace Bindex.Api.Endpoints;

/// <summary>Ready-made reports as CSV (for spreadsheets) or JSON.</summary>
public static class ReportEndpoints
{
    public static RouteGroupBuilder MapReportEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        var reports = api.MapGroup("/reports").WithTags("Reports");

        reports.MapGet("/", () => Results.Ok(ReportBuilder.Definitions)).WithName("ListReports");

        reports.MapGet("/{name}", async (string name, string? format, ReportBuilder builder, TimeProvider clock, CancellationToken ct) =>
        {
            if (ReportBuilder.Find(name) is not { } definition)
            {
                return Results.NotFound();
            }

            if (format is not (null or "csv" or "json"))
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["format"] = ["Use 'csv' or 'json'."] });
            }

            var table = await builder.RunAsync(definition, clock.GetUtcNow(), ct);
            if (format == "json")
            {
                return Results.Ok(new
                {
                    table.Definition.Name,
                    table.Definition.Title,
                    table.GeneratedAt,
                    table.Definition.Columns,
                    Rows = table.Rows.Select(r => table.Definition.Columns.Zip(r).ToDictionary(p => p.First, p => p.Second)),
                });
            }

            var stamp = table.GeneratedAt.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
            return Results.File(System.Text.Encoding.UTF8.GetBytes(ReportBuilder.ToCsv(table)), "text/csv", $"bindex-{definition.Name}-{stamp}.csv");
        }).WithName("RunReport");

        return api;
    }
}
