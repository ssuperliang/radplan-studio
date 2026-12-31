using System.Diagnostics;
using System.Diagnostics.Metrics;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using RadPlan.Server.Health;
using RadPlan.Server.Telemetry;

namespace RadPlan.Server.Diagnostics;

/// <summary>
/// Publishes readiness-check outcomes as observable gauges (T1.5.4): a background poller runs the
/// `ready`-tagged health checks every 30 seconds and caches the result; the
/// <c>radplan.server.readiness</c> gauge (tag <c>check</c>, value 1 healthy / 0 degraded /
/// 0 unhealthy) reads the cache, so Prometheus scraping never triggers health checks on demand.
/// The gauge carries check names and statuses only — no dependency hostnames, credentials or PHI.
/// </summary>
public sealed class HealthMetricsCollector(
    HealthCheckService healthChecks,
    ILogger<HealthMetricsCollector> logger) : BackgroundService
{
    /// <summary>Health-check poll interval; readiness gauges lag scraping inputs by at most this period.</summary>
    public static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(30);

    private readonly Lock _gate = new();
    private Dictionary<string, (int Value, string Status)> _lastStatuses = new(StringComparer.Ordinal);

    /// <summary>Meter name shared with <see cref="RadPlanTelemetry"/> so the gauge is exported with the documented catalog.</summary>
    public const string MeterName = RadPlanTelemetry.MeterName;
    public const string GaugeName = "radplan.server.readiness";

    private readonly Meter _meter = new(MeterName);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _meter.CreateObservableGauge(
            GaugeName,
            observeValues: () =>
            {
                lock (_gate)
                {
                    return _lastStatuses
                        .Select(pair => new Measurement<int>(
                            pair.Value.Value,
                            new KeyValuePair<string, object?>("check", pair.Key),
                            new KeyValuePair<string, object?>("status", pair.Value.Status)))
                        .ToList();
                }
            },
            unit: "{check}",
            description: "Readiness check outcome per check: 1 healthy, 0 degraded or unhealthy.");

        var timer = new PeriodicTimer(PollInterval);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var report = await healthChecks.CheckHealthAsync(
                    predicate: registration => registration.Tags.Contains(HealthCheckTags.Ready),
                    stoppingToken).ConfigureAwait(false);
                var statuses = report.Entries.ToDictionary(
                    pair => pair.Key,
                    pair => (
                        pair.Value.Status == HealthStatus.Healthy ? 1 : 0,
                        pair.Value.Status.ToString()),
                    StringComparer.Ordinal);
                lock (_gate)
                {
                    _lastStatuses = statuses;
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                logger.LogWarning(exception, "Health metrics poll failed; last cached statuses remain exported");
            }

            try
            {
                await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }
}
