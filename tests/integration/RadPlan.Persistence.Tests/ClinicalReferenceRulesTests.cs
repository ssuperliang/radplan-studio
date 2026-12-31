using RadPlan.Persistence.Clinical;
using Xunit;

namespace RadPlan.Persistence.Tests;

/// <summary>
/// Specification-based oracle for the typed clinical reference graph rules (T2.1.2, ADR-013).
/// Pure rule-engine tests that always run without a database.
/// </summary>
public sealed class ClinicalReferenceRulesTests
{
    [Theory]
    [InlineData(ClinicalObjectKind.StructureSet, ClinicalReferenceType.ContourReferencesImageSeries, ClinicalObjectKind.ImageSeries, true)]
    [InlineData(ClinicalObjectKind.Plan, ClinicalReferenceType.PlanUsesStructureSet, ClinicalObjectKind.StructureSet, true)]
    [InlineData(ClinicalObjectKind.Dose, ClinicalReferenceType.DoseForPlan, ClinicalObjectKind.Plan, true)]
    [InlineData(ClinicalObjectKind.Registration, ClinicalReferenceType.RegistrationLinksSeries, ClinicalObjectKind.ImageSeries, true)]
    [InlineData(ClinicalObjectKind.ImageVolume, ClinicalReferenceType.ImageVolumeDerivedFromSeries, ClinicalObjectKind.ImageSeries, true)]
    [InlineData(ClinicalObjectKind.Prescription, ClinicalReferenceType.PrescriptionBelongsToPlan, ClinicalObjectKind.Plan, true)]
    [InlineData(ClinicalObjectKind.Plan, ClinicalReferenceType.MachineModelUsedByPlan, ClinicalObjectKind.MachineModel, true)]
    [InlineData(ClinicalObjectKind.BeamSet, ClinicalReferenceType.BeamSetBelongsToPlan, ClinicalObjectKind.Plan, true)]
    public void Closed_matrix_accepts_specified_relations(
        ClinicalObjectKind source,
        ClinicalReferenceType relation,
        ClinicalObjectKind target,
        bool expected)
    {
        Assert.Equal(expected, ClinicalReferenceRules.Check(source, relation, target) == ClinicalReferenceRules.Compatibility.Compatible);
    }

    [Fact]
    public void Matrix_rejects_undefined_triples()
    {
        // RTSS may not reference a plan; dose may not reference a series; reversed edges are invalid.
        Assert.Equal(ClinicalReferenceRules.Compatibility.Incompatible, ClinicalReferenceRules.Check(ClinicalObjectKind.StructureSet, ClinicalReferenceType.PlanUsesStructureSet, ClinicalObjectKind.Plan));
        Assert.Equal(ClinicalReferenceRules.Compatibility.Incompatible, ClinicalReferenceRules.Check(ClinicalObjectKind.Dose, ClinicalReferenceType.DoseForPlan, ClinicalObjectKind.ImageSeries));
        Assert.Equal(ClinicalReferenceRules.Compatibility.Incompatible, ClinicalReferenceRules.Check(ClinicalObjectKind.ImageSeries, ClinicalReferenceType.ContourReferencesImageSeries, ClinicalObjectKind.StructureSet));
        Assert.Equal(ClinicalReferenceRules.Compatibility.Incompatible, ClinicalReferenceRules.Check(ClinicalObjectKind.Plan, ClinicalReferenceType.PlanUsesStructureSet, ClinicalObjectKind.Plan));
    }

    [Fact]
    public void Incompatibility_messages_are_actionable()
    {
        var message = ClinicalReferenceRules.DescribeIncompatibility(
            ClinicalObjectKind.StructureSet, ClinicalReferenceType.PlanUsesStructureSet, ClinicalObjectKind.Plan);

        Assert.Contains("StructureSet", message, StringComparison.Ordinal);
        Assert.Contains("Plan", message, StringComparison.Ordinal);
        Assert.Contains("closed", message, StringComparison.Ordinal);
    }

    [Fact]
    public void Logical_names_and_dicom_uids_are_normalized()
    {
        Assert.Null(ClinicalReferenceRules.NormalizeLogicalName("   "));
        Assert.Equal("Plan P1", ClinicalReferenceRules.NormalizeLogicalName(" Plan P1 "));
        Assert.Null(ClinicalReferenceRules.NormalizeDicomUid(null));
        Assert.Equal("1.2.3", ClinicalReferenceRules.NormalizeDicomUid(" 1.2.3 "));
        Assert.Throws<ArgumentException>(() => ClinicalReferenceRules.NormalizeDicomUid("bad uid"));
    }
}
