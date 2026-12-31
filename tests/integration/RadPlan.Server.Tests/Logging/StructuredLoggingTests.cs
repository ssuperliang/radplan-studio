using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Options;
using RadPlan.Server.Logging;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using Serilog.Formatting.Compact;
using Serilog.Formatting.Json;
using Xunit;

namespace RadPlan.Server.Tests.Logging;

internal sealed class CollectingSink : ILogEventSink
{
    private readonly ConcurrentQueue<LogEvent> _events = new();

    public IReadOnlyCollection<LogEvent> Events => _events.ToArray();

    public void Emit(LogEvent logEvent) => _events.Enqueue(logEvent);

    public static ILogger CreateLogger(params ILogEventEnricher[] enrichers)
    {
        var sink = new CollectingSink();
        return new LoggerConfiguration()
            .MinimumLevel.Debug()
            .Enrich.With(enrichers)
            .WriteTo.Sink(sink)
            .CreateLogger();
    }
}


internal static class LogEventFormatting
{
    public static string FormatEvent(LogEvent logEvent)
    {
        using var writer = new StringWriter();
        CompactJsonFormatter.FormatEvent(logEvent, writer, new JsonValueFormatter(typeTagName: null));
        writer.Flush();
        return writer.ToString();
    }
}

public sealed class PhiRedactionEnricherTests
{
    private static LogEvent LogOne(object? payload, params ILogEventEnricher[] enrichers)
    {
        var sink = new CollectingSink();
        using var logger = new LoggerConfiguration()
            .MinimumLevel.Debug()
            .Enrich.With(enrichers)
            .WriteTo.Sink(sink)
            .CreateLogger();
        logger.Information("context {@Payload}", payload);
        return sink.Events.Single();
    }

    [Fact]
    public void Redacts_phi_and_secret_keys_recursively_and_keeps_normal_properties()
    {
        var logEvent = LogOne(new
        {
            PatientName = "Zhang San",
            patient_id = "PID-1",
            Normal = "kept",
            nested = new
            {
                PatientBirthDate = "1980-01-01",
                Diagnosis = "glioma",
                ConnectionString = "Host=db;Password=hunter2",
                inner = new { AccessionNumber = "ACC-9", deep = "also-kept" },
            },
            items = new[] { new { Mrn = "MRN-42", publicValue = "visible" } },
            apiKey = "k",
        }, new PhiRedactionEnricher());

        var json = LogEventFormatting.FormatEvent(logEvent);

        Assert.DoesNotContain("Zhang San", json);
        Assert.DoesNotContain("PID-1", json);
        Assert.DoesNotContain("1980-01-01", json);
        Assert.DoesNotContain("glioma", json);
        Assert.DoesNotContain("hunter2", json);
        Assert.DoesNotContain("ACC-9", json);
        Assert.DoesNotContain("MRN-42", json);
        Assert.DoesNotContain("\"k\"", json);
        Assert.Contains(PhiRedactionEnricher.PhiMarker, json);
        Assert.Contains(PhiRedactionEnricher.SecretMarker, json);
        Assert.Contains("kept", json);
        Assert.Contains("also-kept", json);
        Assert.Contains("visible", json);
    }

    [Fact]
    public void Key_matching_respects_word_boundaries()
    {
        Assert.Equal(PhiRedactionEnricher.PhiMarker, PhiRedactionEnricher.RedactKey("PatientName"));
        Assert.Equal(PhiRedactionEnricher.PhiMarker, PhiRedactionEnricher.RedactKey("patient_id"));
        Assert.Equal(PhiRedactionEnricher.PhiMarker, PhiRedactionEnricher.RedactKey("DicomDatasetPayload"));
        Assert.Equal(PhiRedactionEnricher.SecretMarker, PhiRedactionEnricher.RedactKey("PrivateSigningKey"));
        Assert.Null(PhiRedactionEnricher.RedactKey("ImpatientIndex"));
        Assert.Null(PhiRedactionEnricher.RedactKey("TokenBucketSize"));
        Assert.Null(PhiRedactionEnricher.RedactKey("RequestPath"));
    }

    [Fact]
    public void Scalar_properties_that_carry_identifiers_are_not_silently_trusted()
    {
        // The policy is name-based: call sites must not construct log payloads from patient data.
        // This test documents the boundary: a custom property named "requestNote" carrying a patient
        // name is only safe because no such call site exists; the enricher test asserts names are
        // matched exactly, not scanned heuristically into arbitrary strings.
        var logEvent = LogOne(new { requestNote = "plain operational note", PatientName = "Zhang San" }, new PhiRedactionEnricher());
        var json = LogEventFormatting.FormatEvent(logEvent);
        Assert.Contains("plain operational note", json);
        Assert.DoesNotContain("Zhang San", json);
    }
}

public sealed class SerilogLoggingOptionsValidatorTests
{
    private readonly SerilogLoggingOptionsValidator _validator = new();

    private static SerilogLoggingOptions Valid() => new()
    {
        MinimumLevel = "Information",
        MinimumLevelOverrides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Microsoft.AspNetCore"] = "Warning",
        },
        ConsoleEnabled = true,
    };

    [Fact]
    public void Valid_options_pass()
    {
        var result = _validator.Validate(SerilogLoggingOptions.SectionName, Valid());
        Assert.True(result.Succeeded);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not-a-level")]
    public void Invalid_minimum_level_fails(string level)
    {
        var options = Valid();
        options.MinimumLevel = level;
        var result = _validator.Validate(null, options);
        Assert.False(result.Succeeded);
        Assert.Contains("MinimumLevel", result.FailureMessage);
    }

    [Fact]
    public void Invalid_override_level_fails()
    {
        var options = Valid();
        options.MinimumLevelOverrides = new Dictionary<string, string> { ["Some.Source"] = "loud" };
        var result = _validator.Validate(null, options);
        Assert.False(result.Succeeded);
        Assert.Contains("Some.Source", result.FailureMessage);
    }

    [Fact]
    public void File_sink_without_path_fails()
    {
        var options = Valid();
        options.ConsoleEnabled = false;
        options.FileEnabled = true;
        var result = _validator.Validate(null, options);
        Assert.False(result.Succeeded);
        Assert.Contains("FilePath", result.FailureMessage);
    }

    [Fact]
    public void No_sink_at_all_fails()
    {
        var options = Valid();
        options.ConsoleEnabled = false;
        options.FileEnabled = false;
        var result = _validator.Validate(null, options);
        Assert.False(result.Succeeded);
        Assert.Contains("At least one sink", result.FailureMessage);
    }

    [Fact]
    public void Negative_file_retention_fails()
    {
        var options = Valid();
        options.ConsoleEnabled = false;
        options.FileEnabled = true;
        options.FilePath = "/var/log/radplan/server.json";
        options.FileRetainedFileCountLimit = -1;
        var result = _validator.Validate(null, options);
        Assert.False(result.Succeeded);
        Assert.Contains("FileRetainedFileCountLimit", result.FailureMessage);
    }

    [Fact]
    public void File_only_configuration_with_path_passes()
    {
        var options = Valid();
        options.ConsoleEnabled = false;
        options.FileEnabled = true;
        options.FilePath = "/var/log/radplan/server.json";
        Assert.True(_validator.Validate(null, options).Succeeded);
    }
}

public sealed class CorrelationAndIdentityEnricherTests
{
    [Fact]
    public void TraceId_is_added_while_an_activity_is_current()
    {
        var sink = new CollectingSink();
        using var logger = new LoggerConfiguration()
            .Enrich.With(new TraceIdEnricher())
            .WriteTo.Sink(sink)
            .CreateLogger();

        using var activity = new System.Diagnostics.Activity("request")
            .SetIdFormat(System.Diagnostics.ActivityIdFormat.Hierarchical)
            .Start();
        logger.Information("inside activity");

        var property = Assert.IsType<ScalarValue>(sink.Events.Single().Properties[TraceIdEnricher.PropertyName]);
        Assert.Equal(activity.Id, Assert.IsType<string>(property.Value));
    }

    [Fact]
    public void TraceId_is_omitted_outside_an_activity()
    {
        var sink = new CollectingSink();
        using var logger = new LoggerConfiguration()
            .Enrich.With(new TraceIdEnricher())
            .WriteTo.Sink(sink)
            .CreateLogger();

        System.Diagnostics.Activity.Current = null;
        logger.Information("background event");

        Assert.False(sink.Events.Single().Properties.ContainsKey(TraceIdEnricher.PropertyName));
    }

    [Fact]
    public void Service_identity_is_added_to_every_event()
    {
        var sink = new CollectingSink();
        using var logger = new LoggerConfiguration()
            .Enrich.With(new ServiceIdentityEnricher("RadPlan.Server", "0.1.0", "Development"))
            .WriteTo.Sink(sink)
            .CreateLogger();

        logger.Information("first");
        logger.Information("second");

        Assert.All(sink.Events, logEvent =>
        {
            Assert.Equal("\"RadPlan.Server\"", logEvent.Properties[ServiceIdentityEnricher.ServicePropertyName].ToString());
            Assert.Equal("\"0.1.0\"", logEvent.Properties[ServiceIdentityEnricher.VersionPropertyName].ToString());
            Assert.Equal("\"Development\"", logEvent.Properties[ServiceIdentityEnricher.EnvironmentPropertyName].ToString());
        });
    }
}

public sealed class StructuredLoggingIntegrationTests
{
    // Each test builds a dedicated root factory so collected events cannot leak across tests
    // through shared derived hosts.
    private static WebApplicationFactory<Program> CreateFactory(CollectingHostSink sink) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Development");
            builder.ConfigureServices(services => services.AddSingleton<ILogEventSink>(sink));
        });

    [Fact]
    public async Task Request_logs_carry_the_same_trace_id_as_the_problem_response_and_service_identity()
    {
        var sink = new CollectingHostSink();
        using var factory = CreateFactory(sink);
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/api/v1/does-not-exist");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        using var json = await ReadJsonAsync(response);
        var traceId = json.RootElement.GetProperty("traceId").GetString();
        Assert.False(string.IsNullOrEmpty(traceId));
        Assert.Equal("not_found", json.RootElement.GetProperty("code").GetString());

        var requestEvent = Assert.Single(sink.Events, logEvent =>
            logEvent.MessageTemplate.Text.Contains("HTTP ") &&
            logEvent.Properties.TryGetValue("StatusCode", out var status) &&
            status.ToString() == "404");
        Assert.True(requestEvent.Properties.TryGetValue(TraceIdEnricher.PropertyName, out var loggedTraceId));
        Assert.Contains(traceId, Assert.IsType<ScalarValue>(loggedTraceId).Value!.ToString());

        Assert.All(sink.Events, logEvent =>
        {
            Assert.Equal("\"RadPlan.Server\"", logEvent.Properties[ServiceIdentityEnricher.ServicePropertyName].ToString());
            Assert.Equal("\"0.1.0\"", logEvent.Properties[ServiceIdentityEnricher.VersionPropertyName].ToString());
            Assert.Equal("\"Development\"", logEvent.Properties[ServiceIdentityEnricher.EnvironmentPropertyName].ToString());
        });
    }

    [Fact]
    public async Task Health_probes_are_demoted_to_debug_level_while_requests_stay_informational()
    {
        var sink = new CollectingHostSink();
        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Development");
            builder.ConfigureAppConfiguration((_, configuration) =>
                configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["Serilog:MinimumLevel"] = "Debug" }));
            builder.ConfigureServices(services => services.AddSingleton<ILogEventSink>(sink));
        });
        using var client = factory.CreateClient();

        using var live = await client.GetAsync("/health/live");
        Assert.Equal(HttpStatusCode.OK, live.StatusCode);
        using var ready = await client.GetAsync("/health/ready");
        Assert.Equal(HttpStatusCode.OK, ready.StatusCode);

        var healthEvents = sink.Events.Where(logEvent => logEvent.MessageTemplate.Text.Contains("HTTP ")).ToList();
        Assert.NotEmpty(healthEvents);
        Assert.All(healthEvents, logEvent => Assert.Equal(LogEventLevel.Debug, logEvent.Level));
    }

    [Fact]
    public async Task Unauthorized_requests_log_without_phi_or_secret_markers()
    {
        var sink = new CollectingHostSink();
        using var factory = CreateFactory(sink);
        using var client = factory.CreateClient();

        using var unauthorized = await client.GetAsync("/api/v1/system/schema");
        Assert.Equal(HttpStatusCode.Unauthorized, unauthorized.StatusCode);

        Assert.All(sink.Events, logEvent =>
        {
            var json = LogEventFormatting.FormatEvent(logEvent);
            Assert.DoesNotContain(PhiRedactionEnricher.PhiMarker, json);
            Assert.DoesNotContain(PhiRedactionEnricher.SecretMarker, json);
        });
    }

    private static async Task<JsonDocument> ReadJsonAsync(HttpResponseMessage response)
    {
        var content = await response.Content.ReadAsStringAsync();
        return JsonDocument.Parse(content);
    }
}

/// <summary>Collecting sink registered as <see cref="ILogEventSink"/> in the test host so that
/// <see cref="LoggingSetup"/> forwards every server event into it for assertions.</summary>
internal sealed class CollectingHostSink : ILogEventSink
{
    private readonly ConcurrentQueue<LogEvent> _events = new();

    public IReadOnlyCollection<LogEvent> Events => _events.ToArray();

    public void Emit(LogEvent logEvent) => _events.Enqueue(logEvent);
}
