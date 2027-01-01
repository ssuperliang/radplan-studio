namespace RadPlan.Persistence.Clinical;

/// <summary>One issuer-qualified patient identifier shown by the patient/course explorer (F2.4 T2.4.1).</summary>
public sealed record ExplorerIdentifier(string Issuer, string Identifier);

/// <summary>
/// Patient identity as exposed by the explorer read model. Display name/birth date/sex are
/// display-only data sourced from the most recent staged instance for an identifier of this
/// patient (when one exists); they are never part of identity matching or clinical decisions.
/// <see cref="PatientId"/> is the stable internal UUID; <see cref="Identifiers"/> keeps
/// similarly named patients distinguishable (TPS-FR-002/007, T2.4.4).
/// </summary>
public sealed record ExplorerPatient(
    Guid PatientId,
    string? DisplayLabel,
    string? DisplayName,
    string? BirthDate,
    string? Sex,
    string Status,
    IReadOnlyList<ExplorerIdentifier> Identifiers);

/// <summary>A treatment course of the patient with its filed object count.</summary>
public sealed record ExplorerCourse(
    Guid CourseId,
    string Label,
    string? Intent,
    string Status,
    int ObjectCount);

/// <summary>One DICOM series anchor with the canonical objects reachable through it.</summary>
public sealed record ExplorerSeries(
    Guid SeriesId,
    string SeriesInstanceUid,
    string Modality,
    string? FrameOfReferenceUid,
    Guid? CanonicalObjectId,
    int InstanceCount,
    IReadOnlyList<Guid> ObjectIds);

/// <summary>One DICOM study anchor with its series (multiple series per study supported).</summary>
public sealed record ExplorerStudy(
    Guid StudyId,
    string StudyInstanceUid,
    DateTimeOffset? StudyDate,
    string? Description,
    IReadOnlyList<ExplorerSeries> Series);

/// <summary>Structured, actionable explorer warning (never a colour-only or silent state).</summary>
public sealed record ExplorerWarning(string Code, string Message, string Severity);

/// <summary>
/// One canonical clinical object as exposed by the explorer. <see cref="Kind"/> uses the public
/// object-kind vocabulary (<c>ImageSeries</c>, <c>StructureSet</c>, <c>Plan</c>, <c>Dose</c>, …),
/// <see cref="ApprovalState"/> is the latest revision's state (<c>draft</c>/<c>in_review</c>/
/// <c>approved</c>/<c>none</c>), <see cref="SourceKind"/> is the observed import source
/// (<c>folder</c>/<c>dimse</c>/<c>dicomweb</c>/<c>custom-api</c> or <c>unknown</c>) and
/// <see cref="CurrentApprovedRevisionId"/> is the newest approved revision when one exists.
/// </summary>
public sealed record ExplorerObject(
    Guid ObjectId,
    Guid PatientId,
    Guid? CourseId,
    string Kind,
    string? LogicalName,
    string? DicomUid,
    Guid? LatestRevisionId,
    int? LatestRevisionNo,
    string ApprovalState,
    Guid? CurrentApprovedRevisionId,
    int RevisionCount,
    DateTimeOffset? LatestRevisionAt,
    string SourceKind,
    string? FrameOfReferenceUid,
    IReadOnlyList<ExplorerWarning> Warnings);

/// <summary>One typed relation edge between two explored objects (navigation badge source).</summary>
public sealed record ExplorerRelation(
    Guid ReferenceId,
    Guid SourceObjectId,
    Guid TargetObjectId,
    string RelationType,
    string Role,
    string ValidationState);

/// <summary>
/// Navigation projection of one patient (F2.4 T2.4.1): courses, studies/series hierarchy,
/// every canonical object reachable without re-import, typed relations and diagnostic warnings.
/// <see cref="UnfiledObjectIds"/> lists objects not attached to any study/series anchor (for
/// example objects registered directly without DICOM import) so no object is ever unreachable.
/// </summary>
public sealed record PatientExplorerView(
    ExplorerPatient Patient,
    IReadOnlyList<ExplorerCourse> Courses,
    IReadOnlyList<ExplorerStudy> Studies,
    IReadOnlyList<ExplorerObject> Objects,
    IReadOnlyList<ExplorerRelation> Relations,
    IReadOnlyList<Guid> UnfiledObjectIds);

/// <summary>One provenance manifest entry of the resolved revision (wire vocabulary).</summary>
public sealed record ExplorerProvenanceEntry(
    Guid ProvenanceId,
    string EntryType,
    string? ExternalReference,
    Guid? ReferencedRevisionId,
    string? ArtifactSha256,
    string? Detail);

/// <summary>
/// Exact clinical revision resolved for an object deep link (F2.4 T2.4.2). Identity, hashes,
/// token and provenance are read from the immutable revision record; no clinical content is
/// approximated by the navigation view.
/// </summary>
public sealed record ExplorerRevision(
    Guid RevisionId,
    Guid ObjectId,
    int RevisionNo,
    string Status,
    string ContentHash,
    string ProvenanceManifestHash,
    string RevisionToken,
    DateTimeOffset CreatedAt,
    IReadOnlyList<ExplorerProvenanceEntry> Provenance);

/// <summary>
/// Object-centric deep-link resolution: the object scoped to the requested patient, its touching
/// relations and the resolved revision. <see cref="ResolvedFrom"/> is <c>exact</c> when the link
/// pinned a revision, <c>latest</c> when no revision was pinned, or <c>none</c> when the object
/// has no revision yet. <see cref="IsHistorical"/> is true when an exact non-latest revision was
/// pinned. Unknown patients, objects outside the patient and revisions outside the object are
/// reported as not found rather than silently re-targeted.
/// </summary>
public sealed record ExplorerObjectView(
    ExplorerPatient Patient,
    ExplorerObject Object,
    IReadOnlyList<ExplorerRelation> Relations,
    ExplorerRevision? Revision,
    Guid? RequestedRevisionId,
    bool IsHistorical,
    string ResolvedFrom);

/// <summary>
/// Explorer search filters (F2.4 T2.4.4). Every supplied filter must match at least one entity of
/// a patient (AND across filter categories): <c>query</c> is free text over patient identity,
/// studies/series and object names/UIDs; <c>identifier</c> matches issuer-qualified patient
/// identifiers; <c>modality</c> and <c>studyFrom</c>/<c>studyTo</c> (inclusive ISO dates) select
/// series/studies; <c>roi</c> matches structure-set names; <c>plan</c> matches plan names;
/// <c>approval</c> matches the latest revision state (<c>draft</c>/<c>in_review</c>/<c>approved</c>/
/// <c>none</c>); <c>source</c> matches the observed import source. Individual ROI geometry lookup
/// is not modeled yet; <c>roi</c> searches structure-set names only.
/// </summary>
public sealed record ExplorerSearchCriteria(
    string? Query = null,
    string? Identifier = null,
    string? Modality = null,
    DateOnly? StudyFrom = null,
    DateOnly? StudyTo = null,
    string? Roi = null,
    string? Plan = null,
    string? Approval = null,
    string? Source = null)
{
    public bool HasAnyFilter =>
        !string.IsNullOrWhiteSpace(Query)
        || !string.IsNullOrWhiteSpace(Identifier)
        || !string.IsNullOrWhiteSpace(Modality)
        || StudyFrom is not null
        || StudyTo is not null
        || !string.IsNullOrWhiteSpace(Roi)
        || !string.IsNullOrWhiteSpace(Plan)
        || !string.IsNullOrWhiteSpace(Approval)
        || !string.IsNullOrWhiteSpace(Source);
}

/// <summary>
/// One patient search hit. The full patient identity (identifiers, birth date, internal ID) is
/// always returned so similarly named patients stay distinguishable. <see cref="MatchedSeries"/>
/// lists series satisfying the modality/date filters; <see cref="MatchedObjects"/> lists objects
/// satisfying the object filters; <see cref="MatchReasons"/> names the filter categories that
/// matched (query, identifier, modality, studyDate, roi, plan, approval, source).
/// </summary>
public sealed record ExplorerSearchResult(
    ExplorerPatient Patient,
    IReadOnlyList<ExplorerSeries> MatchedSeries,
    IReadOnlyList<ExplorerObject> MatchedObjects,
    IReadOnlyList<string> MatchReasons);

/// <summary>Search response envelope for the explorer search endpoint.</summary>
public sealed record ExplorerSearchResponse(IReadOnlyList<ExplorerSearchResult> Results);
