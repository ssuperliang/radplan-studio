using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text.Json;

namespace RadPlan.Audit;

/// <summary>
/// Deterministic canonical JSON used for audit digests (T1.5.3). Object keys are sorted with
/// ordinal comparison, strings use standard JSON escaping, numbers must be integral (events never
/// contain floating-point values), whitespace is removed. The same convention is used by the F1.4.5
/// controlled-promotion ledger so audit ingestion can reuse one canonical form.
/// </summary>
public static class CanonicalJson
{
    /// <summary>Returns the canonical serialization of a JSON element (sorted keys, no whitespace).</summary>
    public static string Serialize(JsonElement element)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = false, SkipValidation = false }))
        {
            WriteCanonical(element, writer);
        }

        return System.Text.Encoding.UTF8.GetString(buffer.ToArray());
    }

    /// <summary>
    /// Returns the SHA-256 hex digest (lowercase) of the canonical JSON serialization of the
    /// element. Independent verification recomputes this value from the stored columns.
    /// </summary>
    public static string Sha256Of(JsonElement element) => Sha256OfText(Serialize(element));

    /// <summary>Returns the SHA-256 hex digest (lowercase) of a UTF-8 text value.</summary>
    public static string Sha256OfText(string text)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(text);
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }

    private static void WriteCanonical(JsonElement element, Utf8JsonWriter writer)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                writer.WriteStartObject();
                var properties = new List<(string Name, JsonElement Value)>();
                foreach (var property in element.EnumerateObject())
                {
                    properties.Add((property.Name, property.Value));
                }

                properties.Sort(static (left, right) => string.CompareOrdinal(left.Name, right.Name));
                foreach (var (name, value) in properties)
                {
                    writer.WritePropertyName(name);
                    WriteCanonical(value, writer);
                }

                writer.WriteEndObject();
                break;

            case JsonValueKind.Array:
                writer.WriteStartArray();
                foreach (var item in element.EnumerateArray())
                {
                    WriteCanonical(item, writer);
                }

                writer.WriteEndArray();
                break;

            case JsonValueKind.String:
                writer.WriteStringValue(element.GetString());
                break;

            case JsonValueKind.Number:
                WriteCanonicalNumber(element, writer);
                break;

            case JsonValueKind.True:
                writer.WriteBooleanValue(true);
                break;

            case JsonValueKind.False:
                writer.WriteBooleanValue(false);
                break;

            case JsonValueKind.Null:
                writer.WriteNullValue();
                break;

            default:
                throw new AuditEventValidationException($"Canonical JSON cannot represent value kind {element.ValueKind}.");
        }
    }

    private static void WriteCanonicalNumber(JsonElement element, Utf8JsonWriter writer)
    {
        var raw = element.GetRawText();
        if (Utf8Parser.TryParse(System.Text.Encoding.UTF8.GetBytes(raw), out long integer, out var consumed)
            && consumed == raw.Length)
        {
            writer.WriteNumberValue(integer);
            return;
        }

        // Review fix (T1.5.3): a floating-point payload is a draft-contract violation, not an
        // infrastructure failure. Throwing AuditEventValidationException (instead of a plain
        // InvalidOperationException) lets AppendAsync surface it to callers as a validation
        // problem (400 semantics) rather than wrapping it into AuditTrailUnavailableException
        // (503 semantics). It still derives from InvalidOperationException, so existing callers
        // that catch the base type keep working.
        throw new AuditEventValidationException(
            $"Canonical JSON supports only integral numbers; value '{raw}' cannot be canonicalized deterministically.");
    }
}
