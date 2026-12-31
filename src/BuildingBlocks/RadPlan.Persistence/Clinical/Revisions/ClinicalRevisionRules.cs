using System.Security.Cryptography;
using System.Text;

namespace RadPlan.Persistence.Clinical;

/// <summary>
/// Pure rules for the clinical revision state machine, hashing and manifest computation
/// (T2.1.3, ADR-007). Specification-based oracle: exercised by always-running unit tests and
/// applied by <see cref="ClinicalRevisionService"/> so the database paths cannot drift.
/// </summary>
public static class ClinicalRevisionRules
{
    /// <summary>True when the requested status transition is allowed by the revision lifecycle.</summary>
    /// <remarks>Lifecycle: <c>draft → in_review → approved</c>. Terminal approved state; editing an
    /// approved object creates a new draft revision instead of mutating the approved one.</remarks>
    public static bool CanTransition(ClinicalRevisionStatus from, ClinicalRevisionStatus to) => (from, to) switch
    {
        (ClinicalRevisionStatus.Draft, ClinicalRevisionStatus.InReview) => true,
        (ClinicalRevisionStatus.Draft, ClinicalRevisionStatus.Approved) => true,
        (ClinicalRevisionStatus.InReview, ClinicalRevisionStatus.Approved) => true,
        _ => false,
    };

    /// <summary>Actionable refusal message for an illegal transition.</summary>
    public static string DescribeIllegalTransition(ClinicalRevisionStatus from, ClinicalRevisionStatus to) =>
        $"Revision status cannot change from {from} to {to}: the lifecycle is draft → in_review → approved and " +
        "approved revisions are immutable; editing an approved object creates a new draft revision instead.";

    /// <summary>Validates a SHA-256 content hash (64 lowercase/uppercase hex characters).</summary>
    public static string RequireContentHash(string hash, string parameterName)
    {
        var normalized = hash?.Trim();
        if (normalized is null || normalized.Length != 64 || !IsHex(normalized))
        {
            throw new ArgumentException(
                $"'{hash}' is not a valid SHA-256 content hash (64 hexadecimal characters).",
                parameterName);
        }

        return normalized.ToLowerInvariant();
    }

    private static bool IsHex(string value)
    {
        foreach (var ch in value)
        {
            if (!char.IsAsciiHexDigit(ch))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Stable revision token for optimistic concurrency: a short, immutable, collision-resistant
    /// projection of (revision number, content hash). Full ETag/If-Match semantics land with
    /// F2.1 T2.1.5 and reuse this token.
    /// </summary>
    public static string ComputeRevisionToken(int revisionNo, string contentHash) =>
        $"{revisionNo}:{contentHash[..16]}";

    /// <summary>
    /// Computes the provenance manifest hash: SHA-256 over the canonical projection of all
    /// manifest entries (sorted for order-independence). The hash binds provenance to the
    /// revision, so later provenance rewrites are detectable.
    /// </summary>
    public static string ComputeProvenanceManifestHash(IReadOnlyList<RevisionProvenanceRecord> entries)
    {
        var lines = entries
            .OrderBy(entry => entry.ProvenanceNo)
            .Select(entry => string.Join('|',
                entry.EntryType.ToString(),
                entry.ExternalReference ?? string.Empty,
                entry.ReferencedRevisionId?.ToString() ?? string.Empty,
                entry.ArtifactSha256 ?? string.Empty,
                entry.Detail ?? string.Empty));
        var payload = string.Join('\n', lines);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload))).ToLowerInvariant();
    }
}
