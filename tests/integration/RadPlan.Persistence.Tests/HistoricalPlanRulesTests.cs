using RadPlan.Persistence.Clinical;
using Xunit;

namespace RadPlan.Persistence.Tests;

/// <summary>
/// Specification-based unit tests for historical plan compatibility rules (F2.1 T2.1.6): the
/// fail-safe legacy decision, feature code validation and the actionable refusals. No database.
/// </summary>
public sealed class HistoricalPlanRulesTests
{
    private static RevisionProvenanceRecord SchemaVersionEntry(string version) => new()
    {
        ProvenanceId = Guid.NewGuid(),
        RevisionId = Guid.NewGuid(),
        ProvenanceNo = 1,
        EntryType = ClinicalProvenanceEntryType.SchemaVersion,
        ExternalReference = version,
    };

    private static RevisionProvenanceRecord OtherEntry(ClinicalProvenanceEntryType type = ClinicalProvenanceEntryType.Artifact) => new()
    {
        ProvenanceId = Guid.NewGuid(),
        RevisionId = Guid.NewGuid(),
        ProvenanceNo = 2,
        EntryType = type,
        ExternalReference = "1.2.840.10008.5.1.4.1.1.2",
    };

    [Fact]
    public void A_revision_without_a_schema_marker_is_legacy_fail_safe()
    {
        Assert.True(HistoricalPlanRules.IsLegacy([]));
        Assert.True(HistoricalPlanRules.IsLegacy([OtherEntry()]));
    }

    [Fact]
    public void A_revision_with_the_current_marker_is_not_legacy()
    {
        Assert.False(HistoricalPlanRules.IsLegacy([SchemaVersionEntry(HistoricalPlanRules.CurrentPlanContentSchemaVersion)]));
        Assert.False(HistoricalPlanRules.IsLegacy([OtherEntry(), SchemaVersionEntry(HistoricalPlanRules.CurrentPlanContentSchemaVersion)]));
    }

    [Fact]
    public void A_revision_with_an_older_or_unknown_marker_is_legacy()
    {
        Assert.True(HistoricalPlanRules.IsLegacy([SchemaVersionEntry("1.0.0")]));
        Assert.True(HistoricalPlanRules.IsLegacy([SchemaVersionEntry("plan-content/9.9")]));
        Assert.True(HistoricalPlanRules.IsLegacy([SchemaVersionEntry("2.0.1")]));
    }

    [Fact]
    public void The_marker_is_found_even_among_other_entries()
    {
        var provenance = new[] { OtherEntry(), SchemaVersionEntry("1.0.0"), OtherEntry() };
        Assert.Equal("1.0.0", HistoricalPlanRules.FindSchemaVersionMarker(provenance));
        Assert.Null(HistoricalPlanRules.FindSchemaVersionMarker([OtherEntry()]));
    }

    [Theory]
    [InlineData("mlc.dynamics")]
    [InlineData("arc-therapy.vm")]
    [InlineData("dose_grid_3d")]
    [InlineData("a1")]
    public void Valid_feature_codes_are_accepted(string featureCode)
    {
        Assert.Equal(featureCode, HistoricalPlanRules.RequireFeatureCode(featureCode, "featureCode"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("1starts-with-digit")]
    [InlineData("-leading-dash")]
    [InlineData("Upper.Case")]
    [InlineData("x")]
    [InlineData("has space")]
    public void Invalid_feature_codes_are_rejected_with_an_actionable_message(string featureCode)
    {
        var exception = Assert.Throws<ArgumentException>(() =>
            HistoricalPlanRules.RequireFeatureCode(featureCode, "featureCode"));
        Assert.Contains("plan feature code", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_approval_block_refusal_names_every_pending_feature()
    {
        var message = HistoricalPlanRules.DescribeUnsupportedFeaturesBlockApproval(
            Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e"), ["mlc.dynamics", "arc.vm"]);

        Assert.Contains("cannot be approved", message, StringComparison.Ordinal);
        Assert.Contains("'mlc.dynamics'", message, StringComparison.Ordinal);
        Assert.Contains("'arc.vm'", message, StringComparison.Ordinal);
        Assert.Contains("re-migrate", message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_legacy_read_only_refusal_is_actionable_for_both_cases()
    {
        var unmarked = HistoricalPlanRules.DescribeLegacyReadOnly(Guid.NewGuid(), null);
        Assert.Contains("no plan content schema version marker", unmarked.Message, StringComparison.Ordinal);
        Assert.Contains("migration", unmarked.Message, StringComparison.Ordinal);

        var marked = HistoricalPlanRules.DescribeLegacyReadOnly(Guid.NewGuid(), "1.0.0");
        Assert.Contains("1.0.0", marked.Message, StringComparison.Ordinal);
    }
}
