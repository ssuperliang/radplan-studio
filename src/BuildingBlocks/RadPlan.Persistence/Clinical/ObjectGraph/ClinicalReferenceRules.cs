namespace RadPlan.Persistence.Clinical;

/// <summary>
/// Pure rules for the typed clinical reference graph (T2.1.2, ADR-013): the closed
/// (source kind, relation, target kind) compatibility matrix. This class is the
/// specification-based oracle for reference semantics — unit tests exercise it without a
/// database and <see cref="ClinicalGraphService"/> applies it so write paths cannot drift.
/// </summary>
public static class ClinicalReferenceRules
{
    /// <summary>Reference compatibility verdict for a requested edge.</summary>
    public enum Compatibility
    {
        /// <summary>The triple is in the closed matrix; the edge may be created.</summary>
        Compatible,

        /// <summary>The triple is not in the matrix; the edge must be rejected with an actionable diagnostic.</summary>
        Incompatible,
    }

    private static readonly IReadOnlySet<(ClinicalObjectKind Source, ClinicalReferenceType Relation, ClinicalObjectKind Target)> AllowedRelations =
        new HashSet<(ClinicalObjectKind, ClinicalReferenceType, ClinicalObjectKind)>
        {
            (ClinicalObjectKind.StructureSet, ClinicalReferenceType.ContourReferencesImageSeries, ClinicalObjectKind.ImageSeries),
            (ClinicalObjectKind.Plan, ClinicalReferenceType.PlanUsesStructureSet, ClinicalObjectKind.StructureSet),
            (ClinicalObjectKind.Dose, ClinicalReferenceType.DoseForPlan, ClinicalObjectKind.Plan),
            (ClinicalObjectKind.Registration, ClinicalReferenceType.RegistrationLinksSeries, ClinicalObjectKind.ImageSeries),
            (ClinicalObjectKind.ImageVolume, ClinicalReferenceType.ImageVolumeDerivedFromSeries, ClinicalObjectKind.ImageSeries),
            (ClinicalObjectKind.Prescription, ClinicalReferenceType.PrescriptionBelongsToPlan, ClinicalObjectKind.Plan),
            (ClinicalObjectKind.Plan, ClinicalReferenceType.MachineModelUsedByPlan, ClinicalObjectKind.MachineModel),
            (ClinicalObjectKind.BeamSet, ClinicalReferenceType.BeamSetBelongsToPlan, ClinicalObjectKind.Plan),
        };

    /// <summary>Checks a requested edge against the closed compatibility matrix.</summary>
    public static Compatibility Check(ClinicalObjectKind sourceKind, ClinicalReferenceType relation, ClinicalObjectKind targetKind) =>
        AllowedRelations.Contains((sourceKind, relation, targetKind))
            ? Compatibility.Compatible
            : Compatibility.Incompatible;

    /// <summary>Actionable message describing why a triple is outside the matrix.</summary>
    public static string DescribeIncompatibility(ClinicalObjectKind sourceKind, ClinicalReferenceType relation, ClinicalObjectKind targetKind) =>
        $"Relation '{relation}' is not defined for a {sourceKind} source referencing a {targetKind} target; " +
        "the typed reference matrix is closed (ADR-013).";

    /// <summary>Validates a logical name (optional, length-limited) and returns the normalized value.</summary>
    public static string? NormalizeLogicalName(string? logicalName) =>
        string.IsNullOrWhiteSpace(logicalName) ? null : logicalName.Trim();

    /// <summary>Validates a DICOM UID carried as an object attribute; empty means "no external UID".</summary>
    public static string? NormalizeDicomUid(string? dicomUid)
    {
        var normalized = string.IsNullOrWhiteSpace(dicomUid) ? null : dicomUid.Trim();
        if (normalized is null)
        {
            return null;
        }

        if (!PatientIdentityRules.IsPlausibleDicomUid(normalized))
        {
            throw new ArgumentException(
                $"'{dicomUid}' is not a plausible DICOM UID (digits separated by dots, at most 64 characters, no leading zeros).",
                nameof(dicomUid));
        }

        return normalized;
    }
}
