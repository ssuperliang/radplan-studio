using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Net;
using System.Net.Http.Headers;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using RadPlan.Persistence;
using RadPlan.Server.Telemetry;
using Xunit;

namespace RadPlan.Server.Tests.Telemetry;

public sealed class TelemetryOptionsValidatorTests
{
    private readonly TelemetryOptionsValidator _validator = new();

    private static TelemetryOptions Valid() => new()
    {
        Otlp = new TelemetryOtlpOptions
        {
            Enabled = true,
            Endpoint = "http://collector.internal:4317",
            Protocol = "grpc",
            TimeoutSeconds = 10,
        },
    };

    [Fact]
    public void Disabled_otlp_with_defaults_passes()
    {
        Assert.True(_validator.Validate(null, new TelemetryOptions()).Succeeded);
    }

    [Fact]
    public void Valid_otlp_configuration_passes()
    {
        Assert.True(_validator.Validate(null, Valid()).Succeeded);
    }

    [Fact]
    public void Http_protobuf_protocol_passes()
    {
        var options = Valid();
        options.Otlp.Protocol = "http/protobuf";
        Assert.True(_validator.Validate(null, options).Succeeded);
    }

    [Fact]
    public void Otlp_without_endpoint_fails()
    {
        var options = Valid();
        options.Otlp.Endpoint = "";
        Assert.False(_validator.Validate(null, options).Succeeded);
        Assert.Contains("Endpoint", _validator.Validate(null, options).FailureMessage);
    }

    [Theory]
    [InlineData("not-a-uri")]
    [InlineData("/relative/path")]
    [InlineData("ftp://collector:4317")]
    public void Invalid_otlp_endpoint_fails(string endpoint)
    {
        var options = Valid();
        options.Otlp.Endpoint = endpoint;
        Assert.False(_validator.Validate(null, options).Succeeded);
        Assert.Contains("absolute HTTP(S) URI", _validator.Validate(null, options).FailureMessage);
    }

    [Theory]
    [InlineData("http/protobuff")]
    [InlineData("json")]
    public void Unsupported_protocol_fails(string protocol)
    {
        var options = Valid();
        options.Otlp.Protocol = protocol;
        Assert.False(_validator.Validate(null, options).Succeeded);
        Assert.Contains("Protocol", _validator.Validate(null, options).FailureMessage);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(301)]
    public void Out_of_range_timeout_fails(int timeoutSeconds)
    {
        var options = Valid();
        options.Otlp.TimeoutSeconds = timeoutSeconds;
        Assert.False(_validator.Validate(null, options).Succeeded);
        Assert.Contains("TimeoutSeconds", _validator.Validate(null, options).FailureMessage);
    }

    [Fact]
    public void Otlp_without_any_enabled_signal_fails()
    {
        var options = Valid();
        options.TracesEnabled = false;
        options.MetricsEnabled = false;
        Assert.False(_validator.Validate(null, options).Succeeded);
        Assert.Contains("nothing to export", _validator.Validate(null, options).FailureMessage);
    }
}

public sealed class RadPlanTelemetryTrackTests : IDisposable
{
    private sealed class FirstPartyActivityListener : IDisposable
    {
        private readonly ActivityListener _listener;

        public List<Activity> Activities { get; } = new();

        public FirstPartyActivityListener()
        {
            _listener = new ActivityListener
            {
                ActivityStarted = Activities.Add,
                ShouldListenTo = source => source.Name == RadPlanTelemetry.ActivitySourceName,
                Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            };
            ActivitySource.AddActivityListener(_listener);
        }

        public void Dispose() => _listener.Dispose();
    }

    private readonly FirstPartyActivityListener _listener = new();

    private static string? Tag(Activity activity, string key) =>
        activity.Tags.FirstOrDefault(tag => tag.Key == key).Value;

    [Fact]
    public void Track_records_ok_span_counter_and_duration()
    {
        using var counterCollector = new TestMetricCollector(RadPlanTelemetry.MeterName, "radplan.server.operations");
        using var durationCollector = new TestMetricCollector(RadPlanTelemetry.MeterName, "radplan.server.operation.duration");

        var result = RadPlanTelemetry.Track("unit_operation", () => "value");

        Assert.Equal("value", result);
        var activity = Assert.Single(_listener.Activities, a => a.OperationName == "unit_operation");
        Assert.Equal("ok", Tag(activity, "radplan.outcome"));
        Assert.Equal("unit_operation", Tag(activity, "radplan.operation"));

        var counter = Assert.Single(counterCollector.GetMeasurementSnapshot(), m =>
            m.Tags["operation"]!.ToString() == "unit_operation" && m.Tags["outcome"]!.ToString() == "ok");
        Assert.Equal(1, counter.Value);

        var duration = Assert.Single(durationCollector.GetMeasurementSnapshot(), m =>
            m.Tags["operation"]!.ToString() == "unit_operation" && m.Tags["outcome"]!.ToString() == "ok");
        Assert.True(duration.Value >= 0);
    }

    [Fact]
    public void Track_records_error_outcome_and_activity_status_then_rethrows()
    {
        using var counterCollector = new TestMetricCollector(RadPlanTelemetry.MeterName, "radplan.server.operations");

        Assert.Throws<InvalidOperationException>(() => RadPlanTelemetry.Track<object>("unit_operation", () => throw new InvalidOperationException("boom")));

        var activity = Assert.Single(_listener.Activities, a => a.OperationName == "unit_operation");
        Assert.Equal("error", Tag(activity, "radplan.outcome"));
        Assert.Equal(ActivityStatusCode.Error, activity.Status);
        Assert.Equal("InvalidOperationException", Tag(activity, "error.type"));
        Assert.Single(counterCollector.GetMeasurementSnapshot(), m =>
            m.Tags["operation"]!.ToString() == "unit_operation" && m.Tags["outcome"]!.ToString() == "error");
    }

    [Fact]
    public async Task TrackAsync_records_ok_outcome_and_propagates_result()
    {
        using var durationCollector = new TestMetricCollector(RadPlanTelemetry.MeterName, "radplan.server.operation.duration");

        var result = await RadPlanTelemetry.TrackAsync("unit_operation", () => Task.FromResult(42));

        Assert.Equal(42, result);
        Assert.Single(_listener.Activities, a => a.OperationName == "unit_operation");
        Assert.Single(durationCollector.GetMeasurementSnapshot(), m =>
            m.Tags["operation"]!.ToString() == "unit_operation" && m.Tags["outcome"]!.ToString() == "ok");
    }

    [Fact]
    public async Task TrackAsync_records_error_outcome_and_rethrows()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            RadPlanTelemetry.TrackAsync<int>("unit_operation", () => throw new InvalidOperationException("boom")));

        var activity = Assert.Single(_listener.Activities, a => a.OperationName == "unit_operation");
        Assert.Equal("error", Tag(activity, "radplan.outcome"));
        Assert.Equal(ActivityStatusCode.Error, activity.Status);
    }

    public void Dispose() => _listener.Dispose();
}

public sealed class TelemetryIntegrationTests : IDisposable
{
    private sealed class RequestActivityListener : IDisposable
    {
        private readonly ActivityListener _listener;

        public List<Activity> Activities { get; } = new();

        public RequestActivityListener()
        {
            _listener = new ActivityListener
            {
                ActivityStarted = Activities.Add,
                ShouldListenTo = source =>
                    source.Name == RadPlanTelemetry.ActivitySourceName ||
                    source.Name.StartsWith("Microsoft.AspNetCore", StringComparison.Ordinal),
                Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            };
            ActivitySource.AddActivityListener(_listener);
        }

        public void Dispose() => _listener.Dispose();
    }

    private readonly RequestActivityListener _listener = new();

    [Fact]
    public async Task Session_operation_records_counter_and_duration()
    {
        using var counterCollector = new TestMetricCollector(RadPlanTelemetry.MeterName, "radplan.server.operations");
        using var durationCollector = new TestMetricCollector(RadPlanTelemetry.MeterName, "radplan.server.operation.duration");
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var factory = TestAuthentication.CreateFactory(connectionString: database.ConnectionString);
        using (var scope = factory.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<DatabaseSchemaService>().ApplyMigrationsAsync();
        }

        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", TestAuthentication.CreateToken(subject: "telemetry-user", roles: ["planner"]));

        using var response = await client.GetAsync("/api/v1/session");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains(counterCollector.GetMeasurementSnapshot(), m =>
            m.Tags["operation"]!.ToString() == "session_read" && m.Tags["outcome"]!.ToString() == "ok");
        Assert.Contains(durationCollector.GetMeasurementSnapshot(), m =>
            m.Tags["operation"]!.ToString() == "session_read" && m.Tags["outcome"]!.ToString() == "ok");
    }

    [Fact]
    public async Task Server_spans_share_the_request_trace_and_carry_no_phi_attributes()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var factory = TestAuthentication.CreateFactory(connectionString: database.ConnectionString);
        using (var scope = factory.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<DatabaseSchemaService>().ApplyMigrationsAsync();
        }

        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", TestAuthentication.CreateToken(subject: "telemetry-user", roles: ["planner"]));

        using var response = await client.GetAsync("/api/v1/session");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var root = Assert.Single(_listener.Activities, activity =>
            activity.Parent is null && activity.OperationName.StartsWith("Microsoft.AspNetCore", StringComparison.Ordinal));
        var operationSpan = Assert.Single(_listener.Activities, activity => activity.OperationName == "session_read");

        Assert.Same(root, operationSpan.Parent);
        Assert.Equal(root.TraceId, operationSpan.TraceId);
        Assert.Equal("ok", operationSpan.Tags.FirstOrDefault(tag => tag.Key == "radplan.outcome").Value);

        // No PHI-bearing attribute names on any captured activity.
        Assert.All(_listener.Activities, activity =>
            Assert.All(activity.Tags, tag =>
                Assert.DoesNotMatch(
                    new Regex("patient|accession|mrn|diagnosis|birthdate|date_of_birth", RegexOptions.IgnoreCase),
                    tag.Key)));
    }

    [Fact]
    public async Task Unauthenticated_request_is_not_recorded_as_a_first_party_operation()
    {
        using var counterCollector = new TestMetricCollector(RadPlanTelemetry.MeterName, "radplan.server.operations");
        using var factory = TestAuthentication.CreateFactory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/api/v1/session");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.DoesNotContain(counterCollector.GetMeasurementSnapshot(), m => m.Tags["operation"]!.ToString() == "session_read");
    }

    public void Dispose() => _listener.Dispose();
}

/// <summary>
/// Minimal metric collector built on the BCL <see cref="MeterListener"/>; captures counter and
/// histogram measurements for one instrument so tests can assert first-party telemetry without
/// pulling an external test package.
/// </summary>
public sealed record CollectedMetric(double Value, IReadOnlyDictionary<string, object?> Tags);

public sealed class TestMetricCollector : IDisposable
{
    private readonly MeterListener _listener;
    private readonly List<CollectedMetric> _measurements = new();
    private readonly object _gate = new();

    public TestMetricCollector(string meterName, string instrumentName)
    {
        _listener = new MeterListener
        {
            InstrumentPublished = (instrument, listener) =>
            {
                if (instrument.Meter.Name != meterName || instrument.Name != instrumentName)
                {
                    return;
                }

                listener.EnableMeasurementEvents(instrument, state: null);
            },
        };

        // .NET 10: EnableMeasurementEvents(instrument, state) only subscribes the instrument;
        // the typed callback is registered once per measurement type on the listener itself.
        _listener.SetMeasurementEventCallback<long>(RecordMeasurement);
        _listener.SetMeasurementEventCallback<double>(RecordMeasurement);
        _listener.Start();
    }

    public IReadOnlyList<CollectedMetric> GetMeasurementSnapshot()
    {
        lock (_gate)
        {
            return _measurements.ToArray();
        }
    }

    private void RecordMeasurement<T>(Instrument instrument, T measurement, ReadOnlySpan<KeyValuePair<string, object?>> tags, object? state)
        where T : struct
    {
        var snapshot = new Dictionary<string, object?>();
        foreach (var tag in tags)
        {
            snapshot[tag.Key] = tag.Value;
        }

        lock (_gate)
        {
            _measurements.Add(new CollectedMetric(Convert.ToDouble(measurement), snapshot));
        }
    }

    public void Dispose() => _listener.Dispose();
}
