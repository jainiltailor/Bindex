using Bindex.Api.Auth;
using Bindex.Pipeline;

namespace Bindex.Api.Endpoints;

/// <summary>An alert channel as administrators see it: whether it is set up, where it sends, and what is wrong.</summary>
public sealed record AlertChannelDto(string Name, bool Configured, string? Target, IReadOnlyList<string> Problems);

public sealed record AlertTestDto(string Channel, bool Delivered, string? Error);

/// <summary>Alert channel status and test messages (Admin only).</summary>
public static class AlertEndpoints
{
    public static RouteGroupBuilder MapAlertEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        var alerts = api.MapGroup("/admin/alerts").WithTags("Admin").RequireAuthorization(BindexPolicies.Admin);

        alerts.MapGet(string.Empty, (PolicyAlerts policyAlerts) =>
            Results.Ok(policyAlerts.Channels.Select(c => new AlertChannelDto(c.Name, c.IsConfigured, c.Target, c.Problems))))
            .WithName("ListAlertChannels");

        alerts.MapPost("/{channel}/test", async (string channel, PolicyAlerts policyAlerts, TimeProvider clock, CancellationToken ct) =>
        {
            if (!policyAlerts.Channels.Any(c => string.Equals(c.Name, channel, StringComparison.OrdinalIgnoreCase)))
            {
                return Results.NotFound();
            }

            var result = await policyAlerts.SendTestAsync(channel, clock.GetUtcNow(), ct);
            return Results.Ok(new AlertTestDto(result.Channel, result.Delivered, result.Error));
        }).WithName("SendTestAlert");

        return api;
    }
}
