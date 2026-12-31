using RadPlan.Persistence.Clinical;
using Xunit;

namespace RadPlan.Persistence.Tests;

/// <summary>
/// Specification-based oracle for the clinical revision lifecycle (T2.1.3, ADR-007). Pure
/// rule-engine tests that always run without a database.
/// </summary>
public sealed class ClinicalRevisionRulesTests
{
    [Theory]
    [InlineData(ClinicalRevisionStatus.Draft, ClinicalRevisionStatus.InReview, true)]
    [InlineData(ClinicalRevisionStatus.Draft, ClinicalRevisionStatus.Approved, true)]
    [InlineData(ClinicalRevisionStatus.InReview, ClinicalRevisionStatus.Approved, true)]
    [InlineData(ClinicalRevisionStatus.Draft, ClinicalRevisionStatus.Draft, false)]
    [InlineData(ClinicalRevisionStatus.InReview, ClinicalRevisionStatus.Draft, false)]
    [InlineData(ClinicalRevisionStatus.Approved, ClinicalRevisionStatus.Draft, false)]
    [InlineData(ClinicalRevisionStatus.Approved, ClinicalRevisionStatus.InReview, false)]
    [InlineData(ClinicalRevisionStatus.Approved, ClinicalRevisionStatus.Approved, false)]
    public void The_lifecycle_is_draft_then_in_review_then_approved(
        ClinicalRevisionStatus from,
        ClinicalRevisionStatus to,
        bool allowed)
    {
        Assert.Equal(allowed, ClinicalRevisionRules.CanTransition(from, to));
    }

    [Fact]
    public void Illegal_transitions_are_explained_actionably()
    {
        var message = ClinicalRevisionRules.DescribeIllegalTransition(ClinicalRevisionStatus.Approved, ClinicalRevisionStatus.Draft);

        Assert.Contains("immutable", message, StringComparison.Ordinal);
        Assert.Contains("new draft revision", message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not-a-hash")]
    [InlineData("abc123")]
    [InlineData("fffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffff")] // 63 chars
    [InlineData("ffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffff0")] // 65 chars
    public void Malformed_content_hashes_are_rejected(string hash)
    {
        Assert.Throws<ArgumentException>(() => ClinicalRevisionRules.RequireContentHash(hash, "hash"));
    }

    [Fact]
    public void Content_hashes_are_normalized_to_lowercase_hex()
    {
        const string hash = "ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789";

        Assert.Equal(hash.ToLowerInvariant(), ClinicalRevisionRules.RequireContentHash(hash, "hash"));
    }

    [Fact]
    public void Revision_tokens_bind_revision_number_and_content_hash()
    {
        const string hash = "abcdef0123456789abcdef0123456789abcdef0123456789abcdef0123456789";

        var token = ClinicalRevisionRules.ComputeRevisionToken(3, hash);

        Assert.Equal("3:abcdef0123456789", token);
        Assert.NotEqual(token, ClinicalRevisionRules.ComputeRevisionToken(4, hash));
        Assert.NotEqual(token, ClinicalRevisionRules.ComputeRevisionToken(3, "deadbeef" + hash[8..]));
    }

    [Fact]
    public void Provenance_manifest_hash_is_order_independent_and_sensitive_to_content()
    {
        var revisionId = Guid.NewGuid();
        var first = new RevisionProvenanceRecord
        {
            ProvenanceId = Guid.NewGuid(),
            RevisionId = revisionId,
            ProvenanceNo = 1,
            EntryType = ClinicalProvenanceEntryType.DicomInstance,
            ExternalReference = "1.2.3",
        };
        var second = new RevisionProvenanceRecord
        {
            ProvenanceId = Guid.NewGuid(),
            RevisionId = revisionId,
            ProvenanceNo = 2,
            EntryType = ClinicalProvenanceEntryType.Artifact,
            ArtifactSha256 = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
        };
        var secondAltered = new RevisionProvenanceRecord
        {
            ProvenanceId = second.ProvenanceId,
            RevisionId = revisionId,
            ProvenanceNo = 2,
            EntryType = ClinicalProvenanceEntryType.Artifact,
            ArtifactSha256 = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb",
        };

        var forward = ClinicalRevisionRules.ComputeProvenanceManifestHash([first, second]);
        var reversed = ClinicalRevisionRules.ComputeProvenanceManifestHash([second, first]);
        var altered = ClinicalRevisionRules.ComputeProvenanceManifestHash([first, secondAltered]);

        Assert.Equal(forward, reversed);
        Assert.NotEqual(forward, altered);
        Assert.Equal(64, forward.Length);
    }
}
