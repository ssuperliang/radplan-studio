using System.Text.Json;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using RadPlan.Server.Configuration;

namespace RadPlan.Server.Health;

/// <summary>Writes health reports as a small, stable JSON payload for probes and operators.</summary>
public static class HealthResponseWriter
{
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);

    public static async Task WriteAsync(HttpContext context, HealthReport report)
    {
        var server = context.RequestServices.GetRequiredService<IOptions<ServerOptions>>().Value;

        var payload = new HealthResponse(
            Status: report.Status.ToString(),
            Service: server.Name,
            Checks: report.Entries.Select(entry => new HealthCheckEntry(
                Name: entry.Key,
                Status: entry.Value.Status.ToString(),
                Description: entry.Value.Description,
                DurationMilliseconds: Math.Round(entry.Value.Duration.TotalMilliseconds, 2))).ToArray(),
            TotalDurationMilliseconds: Math.Round(report.TotalDuration.TotalMilliseconds, 2));

        context.Response.ContentType = "application/json; charset=utf-8";
        await context.Response.WriteAsync(
            JsonSerializer.Serialize(payload, SerializerOptions),
            context.RequestAborted);
    }

    private sealed record HealthResponse(
        string Status,
        string Service,
        HealthCheckEntry[] Checks,
        double TotalDurationMilliseconds);

    private sealed record HealthCheckEntry(
        string Name,
        string Status,
        string? Description,
        double DurationMilliseconds);
}
