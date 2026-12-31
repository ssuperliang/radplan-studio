using System.Security.Cryptography;
using System.Text.Json;
using RadPlan.Audit;
using RadPlan.Contracts.Audit;
using RadPlan.Persistence;
using Xunit;

namespace RadPlan.Audit.Tests;

/// <summary>
/// Canonical JSON and digest-chain oracle tests (T1.5.3): digests are recomputed independently
/// with hand-written SHA-256 over hand-built canonical forms, so the tests do not reuse the
/// production digest code path.
/// </summary>
public sealed class CanonicalJsonTests
{
    [Fact]
    public void Object_keys_are_sorted_ordinal_without_whitespace()
    {
        var element = JsonDocument.Parse("""{"b":1,"a":"x","B":2}""").RootElement;

        var canonical = CanonicalJson.Serialize(element);

        // Ordinal sort puts uppercase "B" (0x42) before lowercase "a" (0x61).
        Assert.Equal("""{"B":2,"a":"x","b":1}""", canonical);
    }

    [Fact]
    public void Nested_objects_and_arrays_keep_order_and_remove_whitespace()
    {
        var element = JsonDocument.Parse("""{ "list": [3, 1, 2], "obj": { "y": true, "x": null } }""").RootElement;

        Assert.Equal("""{"list":[3,1,2],"obj":{"x":null,"y":true}}""", CanonicalJson.Serialize(element));
    }

    [Fact]
    public void Sha256_matches_independent_hash_of_canonical_text()
    {
        var element = JsonDocument.Parse("""{"action":"audit.read"}""").RootElement;

        var expected = Convert.ToHexStringLower(
            SHA256.HashData(System.Text.Encoding.UTF8.GetBytes("""{"action":"audit.read"}""")));

        Assert.Equal(expected, CanonicalJson.Sha256Of(element));
    }

    [Theory]
    [InlineData("1.5")]
    [InlineData("1e10")]
    [InlineData("-0.25")]
    public void Non_integral_numbers_are_rejected(string raw)
    {
        var element = JsonDocument.Parse($$"""{"value":{{raw}}}""").RootElement;

        // Review fix (T1.5.3): non-integral numbers are a draft-contract violation, so the
        // canonicalizer now throws the dedicated validation exception (a subclass of
        // InvalidOperationException) instead of the plain base type; AppendAsync surfaces it as
        // a validation problem (400 semantics) rather than wrapping it as an infrastructure
        // failure (503 semantics). Assert the exact type so the contract stays pinned.
        Assert.Throws<AuditEventValidationException>(() => CanonicalJson.Serialize(element));
    }
}

public sealed class AuditChainTests
{
    private static AuditEventRecord MakeRecord(
        string? previousDigest,
        string action = "audit.read",
        string payloadDigest = "aa") => new()
    {
        Sequence = 1,
        EventId = Guid.Parse("00000000-0000-0000-0000-000000000001"),
        Timestamp = DateTimeOffset.Parse("2026-12-31T00:00:00.0000000+00:00"),
        ActorIdentity = "issuer|subject",
        ActorRole = "planner",
        Action = action,
        TargetObjectId = "user-1",
        Outcome = "ok",
        Justification = "review",
        CorrelationId = "corr-1",
        TraceId = "trace-1",
        PayloadDigest = payloadDigest,
        PreviousEventDigest = previousDigest,
    };

    [Fact]
    public void Event_digest_binds_previous_digest()
    {
        var withoutPrevious = AuditChain.ComputeEventDigest(MakeRecord(null));
        var withPrevious = AuditChain.ComputeEventDigest(MakeRecord("ff".PadRight(64, 'f')));

        Assert.NotEqual(withoutPrevious, withPrevious);
    }

    [Fact]
    public void Event_digest_is_independent_recomputation_over_documented_fields()
    {
        var record = MakeRecord("ab".PadRight(64, 'a'));
        record.EventDigest = AuditChain.ComputeEventDigest(record);

        // Independent canonical form built from the documented field list (clinical-audit.md):
        // ordinal-sorted keys, comma-separated members, no whitespace, strings JSON-escaped with
        // Utf8JsonWriter's default behavior of escaping '+' as \u002B.
        var fields = new Dictionary<string, string?>
        {
            ["action"] = record.Action,
            ["actor_identity"] = record.ActorIdentity,
            ["actor_role"] = record.ActorRole,
            ["correlation_id"] = record.CorrelationId,
            ["event_id"] = record.EventId.ToString("D"),
            ["justification"] = record.Justification,
            ["outcome"] = record.Outcome,
            ["payload_digest"] = record.PayloadDigest,
            ["previous_event_digest"] = record.PreviousEventDigest,
            ["target_object_id"] = record.TargetObjectId,
            ["target_revision"] = record.TargetRevision,
            ["timestamp"] = AuditChain.FormatTimestamp(record.Timestamp),
            ["trace_id"] = record.TraceId,
        };
        var members = fields.OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => pair.Value is null
                ? $"\"{pair.Key}\":null"
                : $"\"{pair.Key}\":\"{EscapeJson(pair.Value)}\"");
        var json = "{" + string.Join(",", members) + "}";
        var expected = Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(json)));

        Assert.Equal(expected, record.EventDigest);
    }

    private static string EscapeJson(string value) =>
        value.Replace("+", "\\u002B");

    [Fact]
    public void Digest_is_deterministic_and_tamper_sensitive()
    {
        var record = MakeRecord(null);
        var first = AuditChain.ComputeEventDigest(record);

        record.Outcome = "denied";
        var altered = AuditChain.ComputeEventDigest(record);

        Assert.Equal(first, AuditChain.ComputeEventDigest(MakeRecord(null)));
        Assert.NotEqual(first, altered);
    }

    [Fact]
    public void Format_timestamp_is_utc_iso_o()
    {
        var formatted = AuditChain.FormatTimestamp(DateTimeOffset.Parse("2026-12-31T08:30:00+08:00"));

        Assert.Equal("2026-12-31T00:30:00.0000000+00:00", formatted);
    }
}

public sealed class AuditTaxonomyTests
{
    [Fact]
    public void Known_slugs_are_accepted()
    {
        Assert.True(AuditActions.IsKnown(AuditActions.UserProvisioned));
        Assert.True(AuditActions.IsKnown(AuditActions.ArtifactQuarantined));
    }

    [Fact]
    public void Unknown_or_patient_like_slugs_are_rejected()
    {
        Assert.False(AuditActions.IsKnown("user.deleted"));
        Assert.False(AuditActions.IsKnown("patient.record_viewed"));
        Assert.False(AuditActions.IsKnown(""));
    }

    [Fact]
    public void Taxonomy_slugs_carry_no_patient_namespace()
    {
        Assert.All(AuditActions.All, action => Assert.DoesNotContain("patient", action, StringComparison.OrdinalIgnoreCase));
    }
}

public sealed class AuditTrailOptionsValidatorTests
{
    private readonly AuditTrailOptionsValidator _validator = new();

    [Fact]
    public void Defaults_pass()
    {
        Assert.True(_validator.Validate(null, new AuditTrailOptions()).Succeeded);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(513)]
    public void Invalid_justification_length_fails(int length)
    {
        var result = _validator.Validate(null, new AuditTrailOptions { MaxJustificationLength = length });

        Assert.False(result.Succeeded);
        Assert.Contains("MaxJustificationLength", result.FailureMessage);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(36501)]
    public void Invalid_retention_fails(int days)
    {
        var result = _validator.Validate(null, new AuditTrailOptions { RetentionDays = days });

        Assert.False(result.Succeeded);
        Assert.Contains("RetentionDays", result.FailureMessage);
    }
}
