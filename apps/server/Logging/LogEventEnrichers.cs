using System.Diagnostics;
using Serilog.Core;
using Serilog.Events;

namespace RadPlan.Server.Logging;

/// <summary>
/// Adds the current activity/trace identifier to every log event so requests, logs, ProblemDetails
/// <c>traceId</c> extensions and (later, T1.5.3) audit events reference one operation with a single
/// correlation ID. Events emitted outside an activity (background work) keep no TraceId property
/// rather than inventing a value.
/// </summary>
public sealed class TraceIdEnricher : ILogEventEnricher
{
    public const string PropertyName = "TraceId";

    public void Enrich(LogEvent logEvent, ILogEventPropertyFactory propertyFactory)
    {
        var traceId = Activity.Current?.Id;
        if (!string.IsNullOrEmpty(traceId))
        {
            logEvent.AddOrUpdateProperty(propertyFactory.CreateProperty(PropertyName, traceId));
        }
    }
}

/// <summary>
/// Adds service identity properties (service name, version, hosting environment) to every event so
/// centralized collection can separate environments and versions without payload inspection.
/// </summary>
public sealed class ServiceIdentityEnricher : ILogEventEnricher
{
    public const string ServicePropertyName = "Service";
    public const string VersionPropertyName = "ServiceVersion";
    public const string EnvironmentPropertyName = "Environment";

    private readonly LogEventProperty _service;
    private readonly LogEventProperty _version;
    private readonly LogEventProperty _environment;

    public ServiceIdentityEnricher(string serviceName, string version, string environment)
    {
        var factory = new PropertyValueFactory();
        _service = factory.CreateProperty(ServicePropertyName, serviceName);
        _version = factory.CreateProperty(VersionPropertyName, version);
        _environment = factory.CreateProperty(EnvironmentPropertyName, environment);
    }

    public void Enrich(LogEvent logEvent, ILogEventPropertyFactory propertyFactory)
    {
        logEvent.AddOrUpdateProperty(_service);
        logEvent.AddOrUpdateProperty(_version);
        logEvent.AddOrUpdateProperty(_environment);
    }

    private sealed class PropertyValueFactory : ILogEventPropertyFactory
    {
        public LogEventProperty CreateProperty(string name, object? value, bool destructureObjects = false) =>
            new(name, new ScalarValue(value));
    }
}

/// <summary>
/// PHI/secret redaction enforced at the logging pipeline (ADR-009 / T1.5.1). Every log event's
/// property tree is walked and any property whose name matches a PHI-like or secret-like pattern is
/// replaced by a redaction marker — including inside nested structures, arrays and destructured
/// objects. This is a safety net for diagnostic context; call sites must still never construct log
/// payloads from patient data, raw DICOM payloads or revealed secret values.
/// </summary>
public sealed class PhiRedactionEnricher : ILogEventEnricher
{
    public const string PhiMarker = "[redacted:phi]";
    public const string SecretMarker = "[redacted]";

    // PHI-like property names: patient identifiers, names, dates of birth, accession numbers,
    // diagnoses/clinical notes and DICOM payload containers.
    private static readonly System.Text.RegularExpressions.Regex PhiKeyPattern =
        new(
            "^(patient[\\w.\\-]*|dob|birth[_]?date|date_of_birth|accession[\\w.\\-]*|mrn|medical_record_number|diagnosis[\\w.\\-]*|clinical[_]?note|dicom\\w*(dataset|payload|bytes|file)|phi[\\w.\\-]*)$",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    // Secret-like property names: credentials, tokens, keys and connection strings. Values of this
    // shape must be wrapped in SecretValue anyway; the pattern is the second line of defence.
    private static readonly System.Text.RegularExpressions.Regex SecretKeyPattern =
        new(
            "^([\\w.\\-]*(secret|token|credential|password|passwd|pwd)|api[_]?key|private[\\w.\\-]*key|authorization|connection[_]?string)$",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    public void Enrich(LogEvent logEvent, ILogEventPropertyFactory propertyFactory)
    {
        foreach (var key in logEvent.Properties.Keys.ToList())
        {
            var replacement = RedactKey(key);
            if (replacement is not null)
            {
                logEvent.AddOrUpdateProperty(new LogEventProperty(key, new ScalarValue(replacement)));
                continue;
            }

            var transformed = TransformValue(logEvent.Properties[key]);
            if (transformed is not null)
            {
                logEvent.AddOrUpdateProperty(new LogEventProperty(key, transformed));
            }
        }
    }

    public static string? RedactKey(string key)
    {
        if (PhiKeyPattern.IsMatch(key)) return PhiMarker;
        if (SecretKeyPattern.IsMatch(key)) return SecretMarker;
        return null;
    }

    /// <summary>Returns a replacement value when the subtree contains redacted keys, otherwise null.</summary>
    private static LogEventPropertyValue? TransformValue(LogEventPropertyValue value)
    {
        switch (value)
        {
            case StructureValue structure:
                var properties = new List<LogEventProperty>(structure.Properties.Count);
                var changed = false;
                foreach (var property in structure.Properties)
                {
                    var replacement = RedactKey(property.Name);
                    if (replacement is not null)
                    {
                        properties.Add(new LogEventProperty(property.Name, new ScalarValue(replacement)));
                        changed = true;
                        continue;
                    }

                    var transformed = TransformValue(property.Value);
                    if (transformed is not null)
                    {
                        properties.Add(new LogEventProperty(property.Name, transformed));
                        changed = true;
                    }
                    else
                    {
                        properties.Add(property);
                    }
                }

                return changed ? new StructureValue(properties, structure.TypeTag) : null;

            case SequenceValue sequence:
                var elements = new List<LogEventPropertyValue>(sequence.Elements.Count);
                var sequenceChanged = false;
                foreach (var element in sequence.Elements)
                {
                    var transformed = TransformValue(element);
                    if (transformed is not null)
                    {
                        elements.Add(transformed);
                        sequenceChanged = true;
                    }
                    else
                    {
                        elements.Add(element);
                    }
                }

                return sequenceChanged ? new SequenceValue(elements) : null;

            case DictionaryValue dictionary:
                var entries = new List<KeyValuePair<ScalarValue, LogEventPropertyValue>>();
                var dictionaryChanged = false;
                foreach (var entry in dictionary.Elements)
                {
                    var keyText = entry.Key.Value?.ToString() ?? string.Empty;
                    var keyReplacement = RedactKey(keyText);
                    if (keyReplacement is not null)
                    {
                        entries.Add(KeyValuePair.Create(new ScalarValue(keyText), (LogEventPropertyValue)new ScalarValue(keyReplacement)));
                        dictionaryChanged = true;
                        continue;
                    }

                    var transformed = TransformValue(entry.Value);
                    if (transformed is not null)
                    {
                        entries.Add(KeyValuePair.Create(entry.Key, transformed));
                        dictionaryChanged = true;
                    }
                    else
                    {
                        entries.Add(entry);
                    }
                }

                return dictionaryChanged ? new DictionaryValue(entries) : null;

            default:
                return null;
        }
    }
}
