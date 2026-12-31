using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace RadPlan.Server.Telemetry;

/// <summary>
/// First-party telemetry source for RadPlan.Server (ADR-009 / T1.5.2): one activity source and one
/// meter with a stable, documented instrument catalog. Span names and attributes are operation
/// slugs and outcome/error codes only — never patient identifiers, accession numbers or payload
/// contents. <see cref="Track{T}"/>/<see cref="TrackAsync{T}"/> record one operation span plus one
/// operation counter increment and one duration-histogram sample.
/// </summary>
public static class RadPlanTelemetry
{
    public const string ActivitySourceName = "RadPlan.Server";
    public const string MeterName = "RadPlan.Server";

    public static readonly ActivitySource ActivitySource = new(ActivitySourceName);

    public static readonly Meter Meter = new(MeterName);

    /// <summary>Operations executed by the server, by <c>operation</c> and <c>outcome</c> (ok/error).</summary>
    public static readonly Counter<long> Operations =
        Meter.CreateCounter<long>(
            "radplan.server.operations",
            unit: "{operation}",
            description: "Server operations executed, by operation slug and outcome (ok/error).");

    /// <summary>Operation duration in seconds, by <c>operation</c> and <c>outcome</c>.</summary>
    public static readonly Histogram<double> OperationDuration =
        Meter.CreateHistogram<double>(
            "radplan.server.operation.duration",
            unit: "s",
            description: "Duration of server operations in seconds, by operation slug and outcome (ok/error).");

    public const string OutcomeOk = "ok";
    public const string OutcomeError = "error";

    /// <summary>Runs a synchronous server operation, recording its span, counter and duration.</summary>
    public static T Track<T>(string operation, Func<T> action)
    {
        using var activity = ActivitySource.StartActivity(operation, ActivityKind.Internal);
        var start = Stopwatch.GetTimestamp();
        try
        {
            var result = action();
            Record(operation, OutcomeOk, start, activity);
            return result;
        }
        catch (Exception exception)
        {
            Record(operation, OutcomeError, start, activity);
            activity?.SetStatus(ActivityStatusCode.Error, exception.GetType().Name);
            activity?.AddTag("error.type", exception.GetType().Name);
            if (exception.Data.Contains("code") && exception.Data["code"] is string code)
            {
                activity?.AddTag("error.code", code);
            }

            throw;
        }
    }

    /// <summary>Runs an asynchronous server operation, recording its span, counter and duration.</summary>
    public static async Task<T> TrackAsync<T>(string operation, Func<Task<T>> action, CancellationToken cancellationToken = default)
    {
        using var activity = ActivitySource.StartActivity(operation, ActivityKind.Internal);
        var start = Stopwatch.GetTimestamp();
        try
        {
            var result = await action().ConfigureAwait(false);
            Record(operation, OutcomeOk, start, activity);
            return result;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            Record(operation, "cancelled", start, activity);
            activity?.SetStatus(ActivityStatusCode.Error, "cancelled");
            throw;
        }
        catch (Exception exception)
        {
            Record(operation, OutcomeError, start, activity);
            activity?.SetStatus(ActivityStatusCode.Error, exception.GetType().Name);
            activity?.AddTag("error.type", exception.GetType().Name);
            if (exception.Data.Contains("code") && exception.Data["code"] is string code)
            {
                activity?.AddTag("error.code", code);
            }

            throw;
        }
    }

    private static void Record(string operation, string outcome, long start, Activity? activity)
    {
        var elapsedSeconds = Stopwatch.GetElapsedTime(start).TotalSeconds;
        Operations.Add(1, new KeyValuePair<string, object?>("operation", operation), new KeyValuePair<string, object?>("outcome", outcome));
        OperationDuration.Record(elapsedSeconds, new KeyValuePair<string, object?>("operation", operation), new KeyValuePair<string, object?>("outcome", outcome));
        activity?.AddTag("radplan.operation", operation);
        activity?.AddTag("radplan.outcome", outcome);
    }
}
