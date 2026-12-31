using System.Text.RegularExpressions;

namespace RadPlan.Persistence.Clinical;

/// <summary>
/// Pure rules for historical plan compatibility (F2.1 T2.1.6). Specification-based oracle:
/// exercised by always-running unit tests and applied by <see cref="PlanCompatibilityService"/>.
/// The red line this class encodes: a legacy plan must never silently change clinical meaning —
/// revisions without a current plan content schema marker are read-only, and unsupported plan
/// features are reported explicitly and block approval.
/// </summary>
public static partial class HistoricalPlanRules
{
    /// <summary>
    /// Plan content schema version this server build supports (T2.1.6 baseline; concrete planning
    /// content schemas land with F3.x and extend — never reinterpret — this contract).
    /// </summary>
    public const string CurrentPlanContentSchemaVersion = "2.0.0";

    /// <summary>Provenance external-reference value of the schema version marker entry.</summary>
    public const string SchemaVersionProvenanceDetail = "plan content schema version";

    /// <summary>
    /// Upper bound on unsupported features a single migration request may report (review fix F6:
    /// the report is client-supplied, so it is bounded to keep requests and manifests sane).
    /// </summary>
    public const int MaxReportedUnsupportedFeatures = 100;

    /// <summary>Upper bound on the explanation text of one unsupported-feature report (review fix F6).</summary>
    public const int MaxUnsupportedFeatureDetailLength = 256;

    [GeneratedRegex("^[a-z][a-z0-9_.-]{1,63}$", RegexOptions.CultureInvariant)]
    private static partial Regex FeatureCodePattern();

    /// <summary>
    /// Extracts the plan content schema version marker from a provenance manifest (the
    /// <see cref="ClinicalProvenanceEntryType.SchemaVersion"/> entry). Null when the revision
    /// carries no marker.
    /// </summary>
    public static string? FindSchemaVersionMarker(IReadOnlyList<RevisionProvenanceRecord> provenance) =>
        provenance
            .Where(entry => entry.EntryType == ClinicalProvenanceEntryType.SchemaVersion)
            .Select(entry => entry.ExternalReference)
            .FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));

    /// <summary>
    /// Legacy decision (fail safe): a revision is historical/legacy when it has no schema version
    /// marker at all (pre-versioning historical revisions and imports are read-only by default)
    /// or when its marker does not exactly match the version this build supports. A legacy
    /// revision is never edited in place — it must be migrated into a new draft revision.
    /// </summary>
    public static bool IsLegacy(IReadOnlyList<RevisionProvenanceRecord> provenance) =>
        !string.Equals(
            FindSchemaVersionMarker(provenance),
            CurrentPlanContentSchemaVersion,
            StringComparison.Ordinal);

    /// <summary>Actionable diagnostic for editing a legacy revision in place.</summary>
    public static ClinicalDiagnostic DescribeLegacyReadOnly(Guid revisionId, string? marker) =>
        new("clinical_compatibility.legacy_read_only",
            marker is null
                ? $"Revision {revisionId} carries no plan content schema version marker and is treated as historical: it is read-only. Edit by migrating it into a new draft revision (POST .../compatibility/migration); the original stays immutable."
                : $"Revision {revisionId} was authored in plan content schema version {marker}, which this build does not support: it is read-only. Edit by migrating it into a new draft revision (POST .../compatibility/migration); the original stays immutable.");

    /// <summary>Validates a plan feature code for unsupported-feature reporting (open registry, stable shape).</summary>
    public static string RequireFeatureCode(string featureCode, string parameterName)
    {
        var candidate = featureCode?.Trim();
        if (string.IsNullOrWhiteSpace(candidate) || !FeatureCodePattern().IsMatch(candidate))
        {
            throw new ArgumentException(
                $"'{featureCode}' is not a valid plan feature code (lowercase letters, digits, dots, dashes or underscores; starts with a letter; 2–64 characters).",
                parameterName);
        }

        return candidate;
    }

    /// <summary>Actionable refusal for approving a revision whose manifest still reports unsupported features.</summary>
    public static string DescribeUnsupportedFeaturesBlockApproval(Guid revisionId, IReadOnlyList<string> featureCodes) =>
        $"Revision {revisionId} cannot be approved: its manifest reports unsupported plan feature(s) {string.Join(", ", featureCodes.Select(code => $"'{code}'"))}. " +
        "Resolve each unsupported feature (re-migrate the legacy revision into a new draft without it, reworking the content into supported constructs) and approve the resulting revision.";

    /// <summary>
    /// Actionable refusal for approving a historical (legacy) revision directly (review fix F4):
    /// approval requires the current plan content schema marker so a legacy draft can never become
    /// an approved upstream without passing through the migration adapter.
    /// </summary>
    public static string DescribeLegacyApprovalRefusal(Guid revisionId, string? marker) =>
        marker is null
            ? $"Revision {revisionId} cannot be approved: it carries no plan content schema version marker and is treated as historical. Migrate it into a new draft revision (POST .../compatibility/migration) and approve the migrated revision instead."
            : $"Revision {revisionId} cannot be approved: it was authored in plan content schema version {marker}, which this build does not support. Migrate it into a new draft revision (POST .../compatibility/migration) and approve the migrated revision instead.";

    /// <summary>Structured diagnostic for one unsupported feature, usable in API responses.</summary>
    public static ClinicalDiagnostic DescribeUnsupportedFeature(string featureCode, string? detail) =>
        new($"clinical_compatibility.unsupported_feature.{featureCode}",
            string.IsNullOrWhiteSpace(detail)
                ? $"Plan feature '{featureCode}' is not supported by plan content schema version {CurrentPlanContentSchemaVersion}; it was preserved verbatim in the migration manifest instead of being silently dropped or approximated."
                : $"Plan feature '{featureCode}' is not supported by plan content schema version {CurrentPlanContentSchemaVersion}: {detail}");
}
