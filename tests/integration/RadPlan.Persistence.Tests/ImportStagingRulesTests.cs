using RadPlan.Persistence.Clinical;
using Xunit;

namespace RadPlan.Persistence.Tests;

/// <summary>
/// Pure state-machine tests for the staged import rules (T2.2.4, architecture v0.3 §4): UID
/// comparison, requirement derivation, reference evaluation (including the frame-of-reference
/// fallback) and the publishability red line — only <see cref="StagedObjectState.Complete"/> is
/// releasable; incomplete references stay flagged and non-releasable.
/// </summary>
public sealed class ImportStagingRulesTests
{
    private static readonly Dictionary<string, ImportStagingRules.ReferenceTarget> EmptyIndex =
        new(StringComparer.Ordinal);

    private static Dictionary<string, ImportStagingRules.ReferenceTarget> Index(
        params (string Key, ImportStagingRules.ReferenceTarget Target)[] entries) =>
        entries.ToDictionary(entry => entry.Key, entry => entry.Target, StringComparer.Ordinal);

    // ---- UID comparison (dedupe by identity + content). ----

    [Fact]
    public void CompareUid_reports_first_seen_for_an_unknown_checksum()
    {
        Assert.Equal(ImportStagingRules.UidComparison.FirstSeen, ImportStagingRules.CompareUid(null, "abc"));
        Assert.Equal(ImportStagingRules.UidComparison.FirstSeen, ImportStagingRules.CompareUid(string.Empty, "abc"));
    }

    [Fact]
    public void CompareUid_reports_duplicate_for_identical_content()
    {
        Assert.Equal(ImportStagingRules.UidComparison.Duplicate, ImportStagingRules.CompareUid("abc", "abc"));
    }

    [Fact]
    public void CompareUid_reports_collision_for_differing_bytes_under_the_same_uid()
    {
        Assert.Equal(ImportStagingRules.UidComparison.Collision, ImportStagingRules.CompareUid("abc", "def"));
    }

    // ---- Requirement derivation. ----

    [Theory]
    [InlineData("RTSTRUCT", ImportStagingRules.ReferenceRequirement.StructureSetReferencesSeries)]
    [InlineData("RTPLAN", ImportStagingRules.ReferenceRequirement.PlanReferencesStructureSet)]
    [InlineData("RTDOSE", ImportStagingRules.ReferenceRequirement.DoseReferencesPlan)]
    [InlineData("REG", ImportStagingRules.ReferenceRequirement.RegistrationReferencesSeries)]
    [InlineData("CT", ImportStagingRules.ReferenceRequirement.ImageWithFrameOfReference)]
    [InlineData(null, ImportStagingRules.ReferenceRequirement.ImageWithFrameOfReference)]
    [InlineData("unknown", ImportStagingRules.ReferenceRequirement.ImageWithFrameOfReference)]
    public void RequirementFor_maps_known_modalities_and_fails_closed_on_unknown_ones(
        string? modality, ImportStagingRules.ReferenceRequirement expected)
    {
        Assert.Equal(expected, ImportStagingRules.RequirementFor(modality));
    }

    [Fact]
    public void TargetKindFor_maps_rt_modalities_only()
    {
        Assert.Equal(ImportStagingRules.ReferenceTarget.StructureSet, ImportStagingRules.TargetKindFor("RTSTRUCT"));
        Assert.Equal(ImportStagingRules.ReferenceTarget.Plan, ImportStagingRules.TargetKindFor("RTPLAN"));
        Assert.Null(ImportStagingRules.TargetKindFor("CT"));
        Assert.Null(ImportStagingRules.TargetKindFor(null));
    }

    // ---- Reference evaluation. ----

    [Fact]
    public void Image_without_frame_of_reference_is_unresolved_and_never_inferred()
    {
        var (state, diagnostics) = ImportStagingRules.EvaluateReferences(
            ImportStagingRules.ReferenceRequirement.ImageWithFrameOfReference,
            frameOfReferenceUid: null, [], EmptyIndex);

        Assert.Equal(StagedObjectState.Unresolved, state);
        Assert.Contains(diagnostics, d => d.Code == "import.unresolved_frame_of_reference");
    }

    [Fact]
    public void Image_with_frame_of_reference_is_complete()
    {
        var (state, diagnostics) = ImportStagingRules.EvaluateReferences(
            ImportStagingRules.ReferenceRequirement.ImageWithFrameOfReference,
            "1.2.3.4", [], EmptyIndex);

        Assert.Equal(StagedObjectState.Complete, state);
        Assert.Empty(diagnostics);
    }

    [Fact]
    public void Structure_set_referencing_staged_images_resolves_to_complete()
    {
        var index = Index(("1.2.9.1", ImportStagingRules.ReferenceTarget.ImageSeries));
        var (state, diagnostics) = ImportStagingRules.EvaluateReferences(
            ImportStagingRules.ReferenceRequirement.StructureSetReferencesSeries,
            frameOfReferenceUid: null, ["1.2.9.1"], index);

        Assert.Equal(StagedObjectState.Complete, state);
        Assert.Empty(diagnostics);
    }

    [Fact]
    public void Structure_set_with_partially_resolved_references_is_flagged_partial()
    {
        var index = Index(("1.2.9.1", ImportStagingRules.ReferenceTarget.ImageSeries));
        var (state, diagnostics) = ImportStagingRules.EvaluateReferences(
            ImportStagingRules.ReferenceRequirement.StructureSetReferencesSeries,
            frameOfReferenceUid: null, ["1.2.9.1", "1.2.9.404"], index);

        Assert.Equal(StagedObjectState.Partial, state);
        Assert.Contains(diagnostics, d => d.Code == "import.partial_references");
    }

    [Fact]
    public void Structure_set_referencing_nothing_resolvable_is_unresolved()
    {
        var (state, diagnostics) = ImportStagingRules.EvaluateReferences(
            ImportStagingRules.ReferenceRequirement.StructureSetReferencesSeries,
            frameOfReferenceUid: null, ["1.2.9.404"], Index(("1.2.9.1", ImportStagingRules.ReferenceTarget.Plan)));

        Assert.Equal(StagedObjectState.Unresolved, state);
        Assert.Contains(diagnostics, d => d.Code == "import.unresolved_series_reference");
    }

    [Fact]
    public void Structure_set_with_no_references_resolves_by_exact_frame_of_reference_match_only()
    {
        // The frame fallback is legitimate for series targets when the frame is a KNOWN image
        // series frame (exact match — reference frames are never merged).
        var index = Index(("1.2.840.10008.5.frame", ImportStagingRules.ReferenceTarget.ImageSeries));
        var (state, diagnostics) = ImportStagingRules.EvaluateReferences(
            ImportStagingRules.ReferenceRequirement.StructureSetReferencesSeries,
            "1.2.840.10008.5.frame", [], index);

        Assert.Equal(StagedObjectState.Complete, state);
        Assert.Empty(diagnostics);
    }

    [Fact]
    public void Structure_set_frame_fallback_never_resolves_against_a_non_series_frame()
    {
        var index = Index(("1.2.840.10008.5.frame", ImportStagingRules.ReferenceTarget.Plan));
        var (state, _) = ImportStagingRules.EvaluateReferences(
            ImportStagingRules.ReferenceRequirement.StructureSetReferencesSeries,
            "1.2.840.10008.5.frame", [], index);

        Assert.Equal(StagedObjectState.Unresolved, state);
    }

    [Fact]
    public void Plan_referencing_a_resolvable_structure_set_is_complete()
    {
        var index = Index(("1.2.9.100", ImportStagingRules.ReferenceTarget.StructureSet));
        var (state, _) = ImportStagingRules.EvaluateReferences(
            ImportStagingRules.ReferenceRequirement.PlanReferencesStructureSet,
            frameOfReferenceUid: null, ["1.2.9.100"], index);

        Assert.Equal(StagedObjectState.Complete, state);
    }

    [Fact]
    public void Plan_without_a_resolvable_structure_set_is_unresolved()
    {
        var (state, diagnostics) = ImportStagingRules.EvaluateReferences(
            ImportStagingRules.ReferenceRequirement.PlanReferencesStructureSet,
            frameOfReferenceUid: null, ["1.2.9.404"], EmptyIndex);

        Assert.Equal(StagedObjectState.Unresolved, state);
        Assert.Contains(diagnostics, d => d.Code == "import.unresolved_structure_set_reference");
    }

    [Fact]
    public void Dose_without_a_resolvable_plan_is_unresolved()
    {
        var (state, diagnostics) = ImportStagingRules.EvaluateReferences(
            ImportStagingRules.ReferenceRequirement.DoseReferencesPlan,
            frameOfReferenceUid: null, ["1.2.9.404"], EmptyIndex);

        Assert.Equal(StagedObjectState.Unresolved, state);
        Assert.Contains(diagnostics, d => d.Code == "import.unresolved_plan_reference");
    }

    // ---- Publishability red line. ----

    [Fact]
    public void Only_the_complete_state_is_publishable()
    {
        Assert.True(ImportStagingRules.IsPublishable(StagedObjectState.Complete));
        Assert.False(ImportStagingRules.IsPublishable(StagedObjectState.Quarantined));
        Assert.False(ImportStagingRules.IsPublishable(StagedObjectState.Conflicting));
        Assert.False(ImportStagingRules.IsPublishable(StagedObjectState.Unresolved));
        Assert.False(ImportStagingRules.IsPublishable(StagedObjectState.Partial));
        Assert.False(ImportStagingRules.IsPublishable(StagedObjectState.Published));
    }

    // ---- Batch rollup. ----

    [Theory]
    [InlineData(ImportBatchStatus.Ready, StagedObjectState.Complete, StagedObjectState.Complete)]
    [InlineData(ImportBatchStatus.Partial, StagedObjectState.Complete, StagedObjectState.Unresolved)]
    [InlineData(ImportBatchStatus.Partial, StagedObjectState.Complete, StagedObjectState.Quarantined)]
    [InlineData(ImportBatchStatus.Blocked, StagedObjectState.Unresolved, StagedObjectState.Conflicting)]
    [InlineData(ImportBatchStatus.Blocked, StagedObjectState.Partial)]
    [InlineData(ImportBatchStatus.Published, StagedObjectState.Published, StagedObjectState.Published)]
    public void Rollup_matches_the_architecture_state_matrix(ImportBatchStatus expected, params StagedObjectState[] states)
    {
        Assert.Equal(expected, ImportStagingRules.Rollup(states));
    }
}
