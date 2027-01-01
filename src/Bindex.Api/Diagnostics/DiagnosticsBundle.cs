using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Bindex.Api.Auth;
using Bindex.Data;
using Bindex.Data.Store;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;

namespace Bindex.Api.Diagnostics;

/// <summary>
/// Builds a zip an administrator can send for support: versions, health, configuration with every secret
/// redacted, applied and pending migrations, source status and recent logs. It never includes data from
/// the graph, the audit log, accounts, password hashes, keys or connection strings.
/// </summary>
public sealed partial class DiagnosticsBundle(
    BindexDbContext db,
    HealthCheckService health,
    IConfiguration configuration,
    IHostEnvironment environment,
    IOptions<AuthSettings> auth,
    IOptions<OidcSettings> oidc,
    RecentLogs logs,
    TimeProvider time)
{
    public const string Redacted = "[redacted]";
    private static readonly DateTimeOffset Started = DateTimeOffset.UtcNow;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    /// <summary>Configuration keys whose values are always secret, wherever they appear.</summary>
    private static readonly string[] SecretKeyParts =
        ["password", "secret", "token", "apikey", "api_key", "connectionstring", "credential", "privatekey", "certificate", "webhook", "smtp:user"];

    public async Task<byte[]> CreateAsync(string apiVersion, CancellationToken ct)
    {
        var secrets = SecretValues();
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            Add(zip, "README.txt", Readme(), secrets);
            Add(zip, "version.json", JsonSerializer.Serialize(Version(apiVersion), Json), secrets);
            Add(zip, "health.json", JsonSerializer.Serialize(await HealthAsync(ct), Json), secrets);
            Add(zip, "configuration.json", JsonSerializer.Serialize(Configuration(), Json), secrets);
            Add(zip, "migrations.json", JsonSerializer.Serialize(await MigrationsAsync(ct), Json), secrets);
            Add(zip, "sources.json", JsonSerializer.Serialize(await SourcesAsync(ct), Json), secrets);
            Add(zip, "counts.json", JsonSerializer.Serialize(await CountsAsync(ct), Json), secrets);
            Add(zip, "logs.txt", string.Join('\n', logs.Snapshot()), secrets);
        }

        return buffer.ToArray();
    }

    /// <summary>True for configuration keys that hold secrets, such as passwords, tokens and connection strings.</summary>
    public static bool IsSecretKey(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        var lower = key.ToLowerInvariant();
        return lower.StartsWith("connectionstrings:", StringComparison.Ordinal)
            || lower.StartsWith("sources:", StringComparison.Ordinal)
            || SecretKeyParts.Any(p => lower.Contains(p, StringComparison.Ordinal));
    }

    /// <summary>Removes every known secret value, and anything shaped like a password in a connection string.</summary>
    public static string Scrub(string text, IReadOnlyCollection<string> secrets)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(secrets);
        foreach (var secret in secrets.Where(s => s.Length >= 4).OrderByDescending(s => s.Length))
        {
            text = text.Replace(secret, Redacted, StringComparison.Ordinal);
        }

        return PasswordInConnectionStringRegex().Replace(text, m => m.Groups[1].Value + Redacted);
    }

    private HashSet<string> SecretValues() =>
        configuration.AsEnumerable()
            .Where(kv => kv.Value is { Length: > 0 } && IsSecretKey(kv.Key))
            .SelectMany(kv => SecretParts(kv.Value!))
            .ToHashSet(StringComparer.Ordinal);

    /// <summary>The whole value, plus the password part of a connection string, so either form is caught.</summary>
    private static IEnumerable<string> SecretParts(string value)
    {
        yield return value;
        foreach (Match m in PasswordValueRegex().Matches(value))
        {
            yield return m.Groups[1].Value;
        }
    }

    private static void Add(ZipArchive zip, string name, string content, IReadOnlyCollection<string> secrets)
    {
        var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
        using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
        writer.Write(Scrub(content, secrets));
    }

    private string Readme() =>
        $"""
        Bindex diagnostics bundle
        Created: {time.GetUtcNow():u}

        This bundle helps diagnose an install. It contains versions, health checks, configuration with
        every secret replaced by {Redacted}, database migrations, source status, row counts and recent logs.
        It contains no graph data, no audit events, no accounts and no keys.
        Review it before sending it to anyone.
        """;

    private object Version(string apiVersion) => new
    {
        bindex = apiVersion,
        runtime = RuntimeInformation.FrameworkDescription,
        os = RuntimeInformation.OSDescription,
        architecture = RuntimeInformation.OSArchitecture.ToString(),
        environment = environment.EnvironmentName,
        startedAt = Started,
        uptimeMinutes = Math.Round((time.GetUtcNow() - Started).TotalMinutes, 1),
        authMode = auth.Value.Mode,
        singleSignOn = oidc.Value.Enabled,
    };

    private async Task<object> HealthAsync(CancellationToken ct)
    {
        var report = await health.CheckHealthAsync(ct);
        return new
        {
            status = report.Status.ToString(),
            checks = report.Entries.ToDictionary(e => e.Key, e => new
            {
                status = e.Value.Status.ToString(),
                description = e.Value.Description,
                error = e.Value.Exception?.Message,
                durationMs = Math.Round(e.Value.Duration.TotalMilliseconds),
            }),
        };
    }

    private SortedDictionary<string, string?> Configuration()
    {
        var result = new SortedDictionary<string, string?>(StringComparer.Ordinal);
        foreach (var (key, value) in configuration.AsEnumerable())
        {
            // Only Bindex, ASP.NET Core and logging settings; the rest is the host's environment.
            if (!(key.StartsWith("Bindex", StringComparison.OrdinalIgnoreCase)
                  || key.StartsWith("ConnectionStrings", StringComparison.OrdinalIgnoreCase)
                  || key.StartsWith("Sources", StringComparison.OrdinalIgnoreCase)
                  || key.StartsWith("Logging", StringComparison.OrdinalIgnoreCase)
                  || key.StartsWith("ASPNETCORE_", StringComparison.OrdinalIgnoreCase)
                  || key.Equals("AllowedHosts", StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            result[key] = value is null ? null : IsSecretKey(key) ? Redacted : value;
        }

        return result;
    }

    private async Task<object> MigrationsAsync(CancellationToken ct)
    {
        try
        {
            return new
            {
                applied = await db.Database.GetAppliedMigrationsAsync(ct),
                pending = await db.Database.GetPendingMigrationsAsync(ct),
            };
        }
        catch (Exception ex) when (ex is InvalidOperationException or Npgsql.NpgsqlException)
        {
            return new { error = ex.Message };
        }
    }

    private async Task<object> SourcesAsync(CancellationToken ct)
    {
        try
        {
            return await db.Sources.AsNoTracking()
                .Where(s => s.Kind != SourceSystem.UnregisteredKind)
                .OrderBy(s => s.Name)
                .Select(s => new
                {
                    s.Name,
                    s.Kind,
                    s.Enabled,
                    s.ScheduleMinutes,
                    s.LastSyncAt,
                    s.LastStatus,
                    s.LastError,
                    s.PausedReason,
                    HasConnectionRef = s.ConnectionRef != null,
                    MappingLength = s.MappingYaml == null ? 0 : s.MappingYaml.Length,
                })
                .ToListAsync(ct);
        }
        catch (Exception ex) when (ex is InvalidOperationException or Npgsql.NpgsqlException)
        {
            return new { error = ex.Message };
        }
    }

    private async Task<object> CountsAsync(CancellationToken ct)
    {
        try
        {
            return new
            {
                entities = await db.Entities.CountAsync(ct),
                entityVersions = await db.EntityVersions.CountAsync(ct),
                sourceRecords = await db.SourceRecords.CountAsync(ct),
                edges = await db.Edges.CountAsync(ct),
                grants = await db.Grants.CountAsync(ct),
                auditEvents = await db.AuditEvents.CountAsync(ct),
                openReviewItems = await db.ReviewItems.CountAsync(r => r.Status == ReviewStatus.Open, ct),
                openFindings = await db.PolicyFindings.CountAsync(f => f.ResolvedAt == null, ct),
                accounts = await db.PlatformUsers.CountAsync(ct),
            };
        }
        catch (Exception ex) when (ex is InvalidOperationException or Npgsql.NpgsqlException)
        {
            return new { error = ex.Message };
        }
    }

    [GeneratedRegex(@"(?i)(?:password|pwd)\s*=\s*([^;""\s]+)")]
    private static partial Regex PasswordValueRegex();

    [GeneratedRegex(@"(?i)((?:password|pwd)\s*=\s*)[^;""\s]+")]
    private static partial Regex PasswordInConnectionStringRegex();
}
