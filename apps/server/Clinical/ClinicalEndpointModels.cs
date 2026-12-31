using RadPlan.Persistence.Clinical;

namespace RadPlan.Server.Clinical;

/// <summary>
/// Wire models of the minimal clinical revision/edit-lease API surface (F2.1 T2.1.5). Enum values
/// are projected to stable lowercase strings explicitly — the host does not install a global enum
/// converter and clinical states are contract values, never bare integers.
/// </summary>
internal static class ClinicalEndpointModels
{
    public static string ToWireValue(ClinicalRevisionStatus status) => status switch
    {
        ClinicalRevisionStatus.Draft => "draft",
        ClinicalRevisionStatus.InReview => "in_review",
        ClinicalRevisionStatus.Approved => "approved",
        _ => status.ToString().ToLowerInvariant(),
    };

    public static string ToWireValue(ClinicalProvenanceEntryType entryType) => entryType switch
    {
        ClinicalProvenanceEntryType.DicomInstance => "dicom_instance",
        ClinicalProvenanceEntryType.ClinicalRevision => "clinical_revision",
        ClinicalProvenanceEntryType.Artifact => "artifact",
        ClinicalProvenanceEntryType.Algorithm => "algorithm",
        ClinicalProvenanceEntryType.SchemaVersion => "schema_version",
        ClinicalProvenanceEntryType.UnsupportedFeature => "unsupported_feature",
        _ => entryType.ToString().ToLowerInvariant(),
    };

    public static string ToWireValue(LeaseAcquisitionOutcome outcome) => outcome switch
    {
        LeaseAcquisitionOutcome.Acquired => "acquired",
        LeaseAcquisitionOutcome.TakenOverExpired => "taken_over_expired",
        LeaseAcquisitionOutcome.ReacquiredByHolder => "reacquired_by_holder",
        LeaseAcquisitionOutcome.HeldByOther => "held_by_other",
        _ => outcome.ToString().ToLowerInvariant(),
    };
}

/// <summary>One provenance manifest entry of a revision, as exposed by the API.</summary>
public sealed record ClinicalProvenanceEntryView(
    Guid ProvenanceId,
    string EntryType,
    string? ExternalReference,
    Guid? ReferencedRevisionId,
    string? ArtifactSha256,
    string? Detail);

/// <summary>Content revision of a clinical object; <c>revisionToken</c> is the ETag/If-Match value.</summary>
public sealed record ClinicalRevisionView(
    Guid RevisionId,
    Guid ObjectId,
    int RevisionNo,
    string Status,
    string ContentHash,
    string ProvenanceManifestHash,
    string RevisionToken,
    IReadOnlyList<ClinicalProvenanceEntryView> Provenance);

/// <summary>Request body of the conditional draft content update.</summary>
public sealed record ClinicalContentUpdateRequest(string ContentHash);

/// <summary>Response of a successful content update; the token replaces the previous If-Match value.</summary>
public sealed record ClinicalContentUpdateResponse(Guid RevisionId, string RevisionToken);

/// <summary>Request body of the approval endpoint.</summary>
public sealed record ClinicalApprovalRequest(string? Justification);

/// <summary>Response of a successful approval, including the invalidation that ran in the same request.</summary>
public sealed record ClinicalApprovalResponse(
    Guid RevisionId,
    string Status,
    string RevisionToken,
    int StaleResults,
    int InvalidationWaves);

/// <summary>Current edit-lease state of an object as exposed by the API (isExpired reflects the lazy expiry check at read time).</summary>
public sealed record ClinicalEditLeaseView(
    Guid LeaseId,
    Guid ObjectId,
    string HolderIdentity,
    DateTimeOffset AcquiredAt,
    DateTimeOffset ExpiresAt,
    int RenewCount,
    bool IsExpired);

/// <summary>Request body of edit-lease acquisition/renewal (TTL is optional and clamped server-side).</summary>
public sealed record ClinicalEditLeaseRequest(int? TtlSeconds);

/// <summary>Response of a successful edit-lease acquisition or renewal.</summary>
public sealed record ClinicalEditLeaseResponse(
    Guid LeaseId,
    Guid ObjectId,
    DateTimeOffset ExpiresAt,
    string Outcome);

/// <summary>One explicitly reported unsupported plan feature as exposed by the API.</summary>
public sealed record UnsupportedFeatureView(string FeatureCode, string? Detail);

/// <summary>Compatibility classification of a revision (F2.1 T2.1.6 read-only adapter output).</summary>
public sealed record ClinicalCompatibilityView(
    Guid RevisionId,
    Guid ObjectId,
    string Status,
    string? ContentSchemaVersion,
    bool IsLegacy,
    bool ReadOnly,
    IReadOnlyList<UnsupportedFeatureView> UnsupportedFeatures);

/// <summary>Request body of the historical-plan migration endpoint.</summary>
public sealed record ClinicalMigrationRequest(
    string ContentHash,
    IReadOnlyList<UnsupportedFeatureView>? UnsupportedFeatures,
    string? Justification,
    string? IdempotencyKey);

/// <summary>Response of a successful historical-plan migration.</summary>
public sealed record ClinicalMigrationResponse(
    Guid SourceRevisionId,
    Guid RevisionId,
    int RevisionNo,
    string RevisionToken,
    IReadOnlyList<string> Diagnostics);
