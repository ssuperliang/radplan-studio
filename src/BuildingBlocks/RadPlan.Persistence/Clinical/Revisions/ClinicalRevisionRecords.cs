namespace RadPlan.Persistence.Clinical;

/// <summary>
/// Immutable content revision of a canonical clinical object (T2.1.3, ADR-007). Editing creates a
/// new draft revision; <see cref="ClinicalRevisionStatus.Approved"/> revisions are immutable at
/// the database level (guard trigger rejecting UPDATE/DELETE) and in the service state machine.
/// </summary>
public sealed class ClinicalRevisionRecord
{
    public Guid RevisionId { get; set; }

    public Guid ObjectId { get; set; }

    /// <summary>Monotonic content version number of the object, starting at 1.</summary>
    public int RevisionNo { get; set; }

    public ClinicalRevisionStatus Status { get; set; } = ClinicalRevisionStatus.Draft;

    /// <summary>SHA-256 over the canonical revision content; binds the revision to its bytes.</summary>
    public string ContentHash { get; set; } = string.Empty;

    /// <summary>SHA-256 over the canonical provenance manifest; binds provenance to the revision.</summary>
    public string ProvenanceManifestHash { get; set; } = string.Empty;

    /// <summary>
    /// Stable optimistic-concurrency token reserved for the API surface (ETag / If-Match semantics
    /// and renewable edit leases land with F2.1 T2.1.5). Immutable per revision.
    /// </summary>
    public string RevisionToken { get; set; } = string.Empty;

    /// <summary>Optional idempotency key: re-submitting a durable create with the same key returns the same revision.</summary>
    public string? IdempotencyKey { get; set; }

    public string CreatedByIdentity { get; set; } = string.Empty;

    public string? ApprovedByIdentity { get; set; }

    public DateTimeOffset? ApprovedAt { get; set; }

    public string? ApprovalJustification { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}

public enum ClinicalRevisionStatus
{
    Draft,
    InReview,
    Approved,
}

/// <summary>
/// One typed provenance entry of a revision manifest (T2.1.3, ADR-007). Provenance is append-only
/// from creation (guard trigger rejects UPDATE/DELETE) and covered by
/// <see cref="ClinicalRevisionRecord.ProvenanceManifestHash"/> — provenance can never be
/// rewritten, not even for drafts.
/// </summary>
public sealed class RevisionProvenanceRecord
{
    public Guid ProvenanceId { get; set; }

    public Guid RevisionId { get; set; }

    /// <summary>Ordinal of the entry within the revision manifest (stable, assigned at creation).</summary>
    public int ProvenanceNo { get; set; }

    public ClinicalProvenanceEntryType EntryType { get; set; }

    /// <summary>External reference (SOP instance UID, algorithm version, …) when the entry is external.</summary>
    public string? ExternalReference { get; set; }

    /// <summary>Upstream clinical revision consumed by this revision (typed internal UUID).</summary>
    public Guid? ReferencedRevisionId { get; set; }

    /// <summary>Content-addressed artifact backing the revision (SHA-256 of its bytes).</summary>
    public string? ArtifactSha256 { get; set; }

    /// <summary>Short human-readable detail; display data, never clinical content.</summary>
    public string? Detail { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}

public enum ClinicalProvenanceEntryType
{
    /// <summary>Original DICOM instance (SOP instance UID) the revision derives from.</summary>
    DicomInstance,

    /// <summary>Upstream canonical clinical revision this revision was derived from.</summary>
    ClinicalRevision,

    /// <summary>Immutable artifact (blob SHA-256) holding revision content.</summary>
    Artifact,

    /// <summary>Algorithm/engine version that produced the revision.</summary>
    Algorithm,

    /// <summary>
    /// Plan content schema version marker (F2.1 T2.1.6): <see cref="RevisionProvenanceRecord.ExternalReference"/>
    /// carries the schema version the revision content is expressed in (for example
    /// <c>2.0.0</c>). A revision without this entry is treated as historical (legacy) and is
    /// read-only; see <see cref="HistoricalPlanRules"/>. Recorded once at creation; provenance is
    /// append-only.
    /// </summary>
    SchemaVersion,

    /// <summary>
    /// Explicitly reported unsupported plan feature (F2.1 T2.1.6):
    /// <see cref="RevisionProvenanceRecord.ExternalReference"/> carries the feature code and
    /// <see cref="RevisionProvenanceRecord.Detail"/> the actionable explanation. Recorded by the
    /// historical-plan migration adapter; a revision carrying any entry of this type must not be
    /// approved until it has been re-migrated without it. Never silently dropped or approximated.
    /// </summary>
    UnsupportedFeature,
}
