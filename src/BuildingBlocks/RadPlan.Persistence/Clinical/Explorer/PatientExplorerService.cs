using Microsoft.EntityFrameworkCore;

namespace RadPlan.Persistence.Clinical;

/// <summary>
/// Read-only patient/course/object explorer projection (F2.4 T2.4.1). Builds the navigation view
/// of the canonical graph from the existing persistence tables — it never mutates clinical state
/// and never re-imports data: every registered object (imported or registered directly) is
/// reachable through studies/series or the unfiled list. Warnings make unresolved references,
/// missing required references and revisions gaps visible instead of hiding them.
/// </summary>
public sealed class PatientExplorerService
{
    private readonly IDbContextFactory<RadPlanDbContext> _contextFactory;

    public PatientExplorerService(IDbContextFactory<RadPlanDbContext> contextFactory)
    {
        _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
    }

    /// <summary>
    /// Lists active patients (newest first) with identifiers and display demographics. Similar
    /// names never collapse: every patient row is distinct and carries its own identifiers and
    /// internal UUID so callers can tell them apart.
    /// </summary>
    public async Task<IReadOnlyList<ExplorerPatient>> ListPatientsAsync(CancellationToken cancellationToken = default)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var patients = await context.Patients
            .AsNoTracking()
            .Where(patient => patient.Status == PatientStatus.Active)
            .OrderBy(patient => patient.DisplayLabel)
            .ThenBy(patient => patient.CreatedAt)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        return await BuildPatientSummariesAsync(context, patients, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Builds the full navigation projection for one patient. Throws when unknown.</summary>
    public async Task<PatientExplorerView> GetPatientExplorerAsync(Guid patientId, CancellationToken cancellationToken = default)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var patient = await context.Patients
            .AsNoTracking()
            .SingleOrDefaultAsync(row => row.PatientId == patientId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new ClinicalNotFoundException($"Patient {patientId} does not exist.");

        var identifiers = await context.PatientIdentifiers
            .AsNoTracking()
            .Where(row => row.PatientId == patientId)
            .OrderBy(row => row.Issuer)
            .ThenBy(row => row.Identifier)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var courses = await context.Courses
            .AsNoTracking()
            .Where(row => row.PatientId == patientId)
            .OrderBy(row => row.CreatedAt)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var studies = await context.Studies
            .AsNoTracking()
            .Where(row => row.PatientId == patientId)
            .OrderBy(row => row.StudyDate)
            .ThenBy(row => row.CreatedAt)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var studyIds = studies.Select(row => row.StudyId).ToList();
        var series = studyIds.Count == 0
            ? []
            : await context.Series
                .AsNoTracking()
                .Where(row => studyIds.Contains(row.StudyId))
                .OrderBy(row => row.SeriesInstanceUid)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);

        var objects = await context.ClinicalObjects
            .AsNoTracking()
            .Where(row => row.PatientId == patientId)
            .OrderBy(row => row.Kind)
            .ThenBy(row => row.LogicalName)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var objectIds = objects.Select(row => row.ObjectId).ToList();
        var references = objectIds.Count == 0
            ? []
            : await context.ClinicalObjectReferences
                .AsNoTracking()
                .Where(row => objectIds.Contains(row.SourceObjectId) && objectIds.Contains(row.TargetObjectId))
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);

        var revisions = objectIds.Count == 0
            ? []
            : await context.ClinicalRevisions
                .AsNoTracking()
                .Where(row => objectIds.Contains(row.ObjectId))
                .OrderByDescending(row => row.RevisionNo)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);
        var revisionIds = revisions.Select(row => row.RevisionId).ToList();
        var provenance = revisionIds.Count == 0
            ? []
            : await context.RevisionProvenance
                .AsNoTracking()
                .Where(row => revisionIds.Contains(row.RevisionId) && row.EntryType == ClinicalProvenanceEntryType.DicomInstance)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);

        // Staged instances provide the observed DICOM hierarchy mapping (series → objects) and the
        // original import source. They are matched by the patient's identifiers, by resolved
        // patient id, or by the patient's study/series UIDs — never inferred from something else.
        var patientIdentifiers = identifiers.Select(row => (row.Issuer, row.Identifier)).ToHashSet();
        var identifierIssuers = identifiers.Select(row => row.Issuer).Distinct().ToList();
        var identifierValues = identifiers.Select(row => row.Identifier).Distinct().ToList();
        var studyUids = studies.Select(row => row.StudyInstanceUid).ToHashSet(StringComparer.Ordinal);
        var seriesUids = series.Select(row => row.SeriesInstanceUid).ToHashSet(StringComparer.Ordinal);
        var objectUids = objects
            .Where(row => !string.IsNullOrWhiteSpace(row.DicomUid))
            .Select(row => row.DicomUid!)
            .ToHashSet(StringComparer.Ordinal);
        var studyUidList = studyUids.ToList();
        var seriesUidList = seriesUids.ToList();
        var objectUidList = objectUids.ToList();
        var relevantStaged = await context.StagedInstances
            .AsNoTracking()
            .Where(row => row.MatchedPatientId == patientId
                || (row.StudyInstanceUid != null && studyUidList.Contains(row.StudyInstanceUid))
                || (row.SeriesInstanceUid != null && seriesUidList.Contains(row.SeriesInstanceUid))
                || (row.SopInstanceUid != null && objectUidList.Contains(row.SopInstanceUid))
                || (identifierIssuers.Contains(row.PatientIdentifierIssuer) && identifierValues.Contains(row.PatientIdentifier)))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        // The SQL predicate above is a coarse filter (issuer and identifier lists are independent);
        // keep only the patient's own staged instances by exact identifier/study/series/UUID match.
        relevantStaged = relevantStaged
            .Where(row => row.MatchedPatientId == patientId
                || patientIdentifiers.Contains((row.PatientIdentifierIssuer, row.PatientIdentifier))
                || (row.StudyInstanceUid is not null && studyUids.Contains(row.StudyInstanceUid))
                || (row.SeriesInstanceUid is not null && seriesUids.Contains(row.SeriesInstanceUid))
                || (row.SopInstanceUid is not null && objectUids.Contains(row.SopInstanceUid)))
            .ToList();

        var patientSummary = BuildPatientSummary(patient, identifiers, relevantStaged);

        var stagedBySop = relevantStaged
            .Where(row => !string.IsNullOrWhiteSpace(row.SopInstanceUid))
            .GroupBy(row => row.SopInstanceUid!, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.OrderByDescending(row => row.UpdatedAt).First(), StringComparer.Ordinal);
        var stagedBySeries = relevantStaged
            .Where(row => !string.IsNullOrWhiteSpace(row.SeriesInstanceUid))
            .GroupBy(row => row.SeriesInstanceUid!, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.OrderByDescending(row => row.UpdatedAt).ToList(), StringComparer.Ordinal);
        var seriesUidByObjectUid = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var row in relevantStaged.Where(row => !string.IsNullOrWhiteSpace(row.SopInstanceUid) && !string.IsNullOrWhiteSpace(row.SeriesInstanceUid)))
        {
            seriesUidByObjectUid[row.SopInstanceUid!] = row.SeriesInstanceUid!;
        }

        var revisionsByObject = revisions
            .GroupBy(row => row.ObjectId)
            .ToDictionary(group => group.Key, group => group.OrderByDescending(row => row.RevisionNo).ToList());
        var provenanceByRevision = provenance
            .GroupBy(row => row.RevisionId)
            .ToDictionary(group => group.Key, group => group.ToList());

        var objectsBySeries = new Dictionary<Guid, List<Guid>>();
        var serialByUid = series.ToDictionary(row => row.SeriesInstanceUid, StringComparer.Ordinal);
        foreach (var seriesRow in series)
        {
            objectsBySeries[seriesRow.SeriesId] = [];
        }

        var explorerObjects = new List<ExplorerObject>(objects.Count);
        var attachedObjectIds = new HashSet<Guid>();
        foreach (var record in objects)
        {
            var objectRevisions = revisionsByObject.GetValueOrDefault(record.ObjectId) ?? [];
            var latest = objectRevisions.FirstOrDefault();
            var approved = objectRevisions.FirstOrDefault(row => row.Status == ClinicalRevisionStatus.Approved);
            var sourceKind = ResolveSourceKind(record, objectRevisions, provenanceByRevision, stagedBySop, stagedBySeries);
            var frameOfReferenceUid = ResolveFrameOfReference(record, stagedBySop, serialByUid);

            // Attach the object to its DICOM series anchor: an ImageSeries object owns the series
            // anchor matching its DICOM UID; RT objects attach through the staged instance record
            // of their SOP Instance UID.
            if (record.Kind == ClinicalObjectKind.ImageSeries && !string.IsNullOrWhiteSpace(record.DicomUid)
                && serialByUid.TryGetValue(record.DicomUid!, out var ownSeries))
            {
                objectsBySeries[ownSeries.SeriesId].Add(record.ObjectId);
                attachedObjectIds.Add(record.ObjectId);
            }
            else if (!string.IsNullOrWhiteSpace(record.DicomUid)
                && seriesUidByObjectUid.TryGetValue(record.DicomUid!, out var mappedSeriesUid)
                && serialByUid.TryGetValue(mappedSeriesUid, out var mappedSeries))
            {
                objectsBySeries[mappedSeries.SeriesId].Add(record.ObjectId);
                attachedObjectIds.Add(record.ObjectId);
            }

            var objectReferences = references.Where(row => row.SourceObjectId == record.ObjectId).ToList();
            var warnings = BuildWarnings(record, objectRevisions, objectReferences);
            explorerObjects.Add(new ExplorerObject(
                record.ObjectId,
                record.PatientId,
                record.CourseId,
                record.Kind.ToString(),
                record.LogicalName,
                record.DicomUid,
                latest?.RevisionId,
                latest?.RevisionNo,
                ToWireRevisionStatus(latest),
                approved?.RevisionId,
                objectRevisions.Count,
                latest?.CreatedAt,
                sourceKind,
                frameOfReferenceUid,
                warnings));
        }

        var explorerSeries = series
            .Select(seriesRow => new ExplorerSeries(
                seriesRow.SeriesId,
                seriesRow.SeriesInstanceUid,
                seriesRow.Modality,
                seriesRow.FrameOfReferenceUid,
                objects.FirstOrDefault(row => row.Kind == ClinicalObjectKind.ImageSeries
                    && string.Equals(row.DicomUid, seriesRow.SeriesInstanceUid, StringComparison.Ordinal))?.ObjectId,
                stagedBySeries.GetValueOrDefault(seriesRow.SeriesInstanceUid)?.Select(row => row.SopInstanceUid)
                    .Where(uid => !string.IsNullOrWhiteSpace(uid)).Distinct(StringComparer.Ordinal).Count() ?? 0,
                objectsBySeries[seriesRow.SeriesId].Distinct().ToList()))
            .ToList();
        var seriesByStudy = explorerSeries.ToLookup(item => series.First(row => row.SeriesId == item.SeriesId).StudyId);
        var explorerStudies = studies
            .Select(study => new ExplorerStudy(
                study.StudyId,
                study.StudyInstanceUid,
                study.StudyDate,
                study.Description,
                seriesByStudy[study.StudyId].ToList()))
            .ToList();

        var explorerCourses = courses
            .Select(course => new ExplorerCourse(
                course.CourseId,
                course.Label,
                course.Intent,
                course.Status.ToString().ToLowerInvariant(),
                objects.Count(row => row.CourseId == course.CourseId)))
            .ToList();

        var explorerRelations = references
            .Select(row => new ExplorerRelation(
                row.ReferenceId,
                row.SourceObjectId,
                row.TargetObjectId,
                row.RelationType.ToString(),
                row.Role.ToString(),
                row.ValidationState.ToString().ToLowerInvariant()))
            .ToList();

        return new PatientExplorerView(
            patientSummary,
            explorerCourses,
            explorerStudies,
            explorerObjects,
            explorerRelations,
            objects.Where(row => !attachedObjectIds.Contains(row.ObjectId)).Select(row => row.ObjectId).ToList());
    }

    /// <summary>
    /// Resolves an object-centric deep link (F2.4 T2.4.2): the object must belong to the requested
    /// patient, and a pinned revision must belong to that object. An exact pinned revision is
    /// restored as-is (including historical approved revisions); a link without a revision resolves
    /// the latest revision, or reports <c>none</c> when the object has no revision yet.
    /// </summary>
    public async Task<ExplorerObjectView> GetObjectAsync(
        Guid patientId,
        Guid objectId,
        Guid? revisionId = null,
        CancellationToken cancellationToken = default)
    {
        var explorer = await GetPatientExplorerAsync(patientId, cancellationToken).ConfigureAwait(false);
        var explorerObject = explorer.Objects.SingleOrDefault(row => row.ObjectId == objectId)
            ?? throw new ClinicalNotFoundException(
                $"Object {objectId} is not part of patient {patientId}; the link is stale or refers to another patient.");

        var relations = explorer.Relations
            .Where(row => row.SourceObjectId == objectId || row.TargetObjectId == objectId)
            .ToList();

        ExplorerRevision? resolved = null;
        var resolvedFrom = "none";
        var isHistorical = false;
        var targetRevisionId = revisionId ?? explorerObject.LatestRevisionId;
        if (targetRevisionId is { } target)
        {
            await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            var record = await context.ClinicalRevisions
                .AsNoTracking()
                .SingleOrDefaultAsync(row => row.RevisionId == target, cancellationToken)
                .ConfigureAwait(false);
            if (record is null)
            {
                throw new ClinicalNotFoundException(
                    $"Revision {target} does not exist; the link is stale or the revision was never created.");
            }
            if (record.ObjectId != objectId)
            {
                throw new ClinicalNotFoundException(
                    $"Revision {target} does not belong to object {objectId}; the link is stale or was altered.");
            }

            var provenance = await context.RevisionProvenance
                .AsNoTracking()
                .Where(row => row.RevisionId == target)
                .OrderBy(row => row.ProvenanceNo)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);
            resolved = new ExplorerRevision(
                record.RevisionId,
                record.ObjectId,
                record.RevisionNo,
                ToWireRevisionStatus(record.Status),
                record.ContentHash,
                record.ProvenanceManifestHash,
                record.RevisionToken,
                record.CreatedAt,
                provenance.Select(entry => new ExplorerProvenanceEntry(
                    entry.ProvenanceId,
                    ToWireProvenanceEntryType(entry.EntryType),
                    entry.ExternalReference,
                    entry.ReferencedRevisionId,
                    entry.ArtifactSha256,
                    entry.Detail)).ToList());
            resolvedFrom = revisionId is not null ? "exact" : "latest";
            isHistorical = revisionId is not null
                && explorerObject.LatestRevisionId is { } latestId
                && latestId != revisionId;
        }

        return new ExplorerObjectView(
            explorer.Patient,
            explorerObject,
            relations,
            resolved,
            revisionId,
            isHistorical,
            resolvedFrom);
    }

    /// <summary>
    /// Searches active patients across the navigation projection (F2.4 T2.4.4). Each supplied
    /// filter must match at least one entity of the patient; filters combine with AND across
    /// categories so callers can narrow by identity, modality/date, ROI/structure set, plan,
    /// approval state and source. Similarly named patients are never merged: every hit carries
    /// its own identifiers, birth date and internal patient ID. The search is read-only.
    /// </summary>
    public async Task<ExplorerSearchResponse> SearchAsync(
        ExplorerSearchCriteria criteria,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(criteria);
        var query = NormalizeText(criteria.Query);
        var identifier = NormalizeText(criteria.Identifier);
        var modality = NormalizeText(criteria.Modality);
        var roi = NormalizeText(criteria.Roi);
        var plan = NormalizeText(criteria.Plan);
        var approval = NormalizeText(criteria.Approval)?.ToLowerInvariant();
        var source = NormalizeText(criteria.Source)?.ToLowerInvariant();

        var patients = await ListPatientsAsync(cancellationToken).ConfigureAwait(false);
        var results = new List<ExplorerSearchResult>();
        foreach (var patient in patients)
        {
            var view = await GetPatientExplorerAsync(patient.PatientId, cancellationToken).ConfigureAwait(false);
            var reasons = new List<string>();
            var matched = true;

            if (query is not null)
            {
                var queryMatched = PatientIdentityMatches(view.Patient, query)
                    || view.Studies.Any(study =>
                        ContainsText(study.Description, query)
                        || ContainsText(study.StudyInstanceUid, query)
                        || study.Series.Any(series =>
                            ContainsText(series.Modality, query)
                            || ContainsText(series.SeriesInstanceUid, query)))
                    || view.Objects.Any(item =>
                        ContainsText(item.LogicalName, query)
                        || ContainsText(item.DicomUid, query)
                        || ContainsText(item.Kind, query));
                if (!queryMatched) matched = false;
                else reasons.Add("query");
            }

            if (identifier is not null)
            {
                var identifierMatched = view.Patient.Identifiers.Any(item =>
                    ContainsText(item.Identifier, identifier)
                    || ContainsText(item.Issuer, identifier)
                    || ContainsText($"{item.Issuer} / {item.Identifier}", identifier));
                if (!identifierMatched) matched = false;
                else reasons.Add("identifier");
            }

            var matchedSeries = new List<ExplorerSeries>();
            if (modality is not null || criteria.StudyFrom is not null || criteria.StudyTo is not null)
            {
                foreach (var study in view.Studies)
                {
                    if (!StudyMatchesDate(study, criteria.StudyFrom, criteria.StudyTo))
                    {
                        continue;
                    }
                    matchedSeries.AddRange(study.Series.Where(series =>
                        modality is null || string.Equals(series.Modality.Trim(), modality, StringComparison.OrdinalIgnoreCase)));
                }
                if (matchedSeries.Count == 0)
                {
                    matched = false;
                }
                else
                {
                    if (modality is not null) reasons.Add("modality");
                    if (criteria.StudyFrom is not null || criteria.StudyTo is not null) reasons.Add("studyDate");
                }
            }

            var matchedObjectIds = new HashSet<Guid>();
            var orderedMatchedObjects = new List<ExplorerObject>();
            void AddMatches(IEnumerable<ExplorerObject> matches, string reason)
            {
                var added = false;
                foreach (var item in matches)
                {
                    added = true;
                    if (matchedObjectIds.Add(item.ObjectId))
                    {
                        orderedMatchedObjects.Add(item);
                    }
                }
                if (!added)
                {
                    matched = false;
                }
                else
                {
                    reasons.Add(reason);
                }
            }

            if (roi is not null)
            {
                AddMatches(
                    view.Objects.Where(item => item.Kind == "StructureSet" && ContainsText(item.LogicalName, roi)),
                    "roi");
            }
            if (plan is not null)
            {
                AddMatches(
                    view.Objects.Where(item => item.Kind == "Plan" && ContainsText(item.LogicalName, plan)),
                    "plan");
            }
            if (approval is not null)
            {
                AddMatches(
                    view.Objects.Where(item => string.Equals(item.ApprovalState, approval, StringComparison.OrdinalIgnoreCase)),
                    "approval");
            }
            if (source is not null)
            {
                AddMatches(
                    view.Objects.Where(item => string.Equals(item.SourceKind, source, StringComparison.OrdinalIgnoreCase)),
                    "source");
            }

            if (!matched)
            {
                continue;
            }

            // Preserve the explorer's stable object order, keeping only matched objects.
            var ordered = view.Objects.Where(item => matchedObjectIds.Contains(item.ObjectId)).ToList();
            results.Add(new ExplorerSearchResult(view.Patient, matchedSeries, ordered, reasons));
        }

        return new ExplorerSearchResponse(results);
    }

    private static string? NormalizeText(string? value)
    {
        var trimmed = value?.Trim();
        return string.IsNullOrWhiteSpace(trimmed) ? null : trimmed;
    }

    private static bool ContainsText(string? value, string needle) =>
        !string.IsNullOrWhiteSpace(value) && value.Contains(needle, StringComparison.OrdinalIgnoreCase);

    private static bool PatientIdentityMatches(ExplorerPatient patient, string needle) =>
        ContainsText(patient.DisplayName, needle)
        || ContainsText(patient.DisplayLabel, needle)
        || ContainsText(patient.PatientId.ToString(), needle)
        || patient.Identifiers.Any(item =>
            ContainsText(item.Identifier, needle)
            || ContainsText(item.Issuer, needle)
            || ContainsText($"{item.Issuer} / {item.Identifier}", needle));

    private static bool StudyMatchesDate(ExplorerStudy study, DateOnly? from, DateOnly? to)
    {
        if (from is null && to is null)
        {
            return true;
        }
        if (study.StudyDate is null)
        {
            return false;
        }
        var date = DateOnly.FromDateTime(study.StudyDate.Value.DateTime);
        if (from is { } start && date < start) return false;
        if (to is { } end && date > end) return false;
        return true;
    }

    private async Task<IReadOnlyList<ExplorerPatient>> BuildPatientSummariesAsync(
        RadPlanDbContext context,
        IReadOnlyList<PatientRecord> patients,
        CancellationToken cancellationToken)
    {
        if (patients.Count == 0)
        {
            return [];
        }

        var patientIds = patients.Select(row => row.PatientId).ToList();
        var identifiers = await context.PatientIdentifiers
            .AsNoTracking()
            .Where(row => patientIds.Contains(row.PatientId))
            .OrderBy(row => row.Issuer)
            .ThenBy(row => row.Identifier)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var identifiersByPatient = identifiers
            .GroupBy(row => row.PatientId)
            .ToDictionary(group => group.Key, group => group.ToList());
        var keys = identifiers.Select(row => (row.Issuer, row.Identifier)).ToHashSet();
        var issuers = identifiers.Select(row => row.Issuer).Distinct().ToList();
        var staged = await context.StagedInstances
            .AsNoTracking()
            .Where(row => patientIds.Contains(row.MatchedPatientId!.Value) || issuers.Contains(row.PatientIdentifierIssuer))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var filtered = staged
            .Where(row => row.MatchedPatientId is { } matched && patientIds.Contains(matched)
                || keys.Contains((row.PatientIdentifierIssuer, row.PatientIdentifier)))
            .ToList();

        return patients
            .Select(patient => BuildPatientSummary(patient, identifiersByPatient.GetValueOrDefault(patient.PatientId) ?? [], filtered))
            .ToList();
    }

    private static ExplorerPatient BuildPatientSummary(
        PatientRecord patient,
        IReadOnlyList<PatientIdentifierRecord> identifiers,
        IReadOnlyList<StagedInstanceRecord> staged)
    {
        var identifierKeys = identifiers.Select(row => (row.Issuer, row.Identifier)).ToHashSet();
        // Display demographics come from the most recent staged instance for this patient's own
        // identifiers only; they never influence identity matching.
        var demographics = staged
            .Where(row => row.MatchedPatientId == patient.PatientId
                || identifierKeys.Contains((row.PatientIdentifierIssuer, row.PatientIdentifier)))
            .Where(row => !string.IsNullOrWhiteSpace(row.PatientName)
                || !string.IsNullOrWhiteSpace(row.PatientBirthDate)
                || !string.IsNullOrWhiteSpace(row.PatientSex))
            .OrderByDescending(row => row.UpdatedAt)
            .FirstOrDefault();

        return new ExplorerPatient(
            patient.PatientId,
            patient.DisplayLabel,
            demographics?.PatientName,
            demographics?.PatientBirthDate,
            demographics?.PatientSex,
            patient.Status.ToString().ToLowerInvariant(),
            identifiers.Select(row => new ExplorerIdentifier(row.Issuer, row.Identifier)).ToList());
    }

    private static string ResolveSourceKind(
        ClinicalObjectRecord record,
        IReadOnlyList<ClinicalRevisionRecord> revisions,
        IReadOnlyDictionary<Guid, List<RevisionProvenanceRecord>> provenanceByRevision,
        IReadOnlyDictionary<string, StagedInstanceRecord> stagedBySop,
        IReadOnlyDictionary<string, List<StagedInstanceRecord>> stagedBySeries)
    {
        foreach (var revision in revisions)
        {
            if (!provenanceByRevision.TryGetValue(revision.RevisionId, out var entries))
            {
                continue;
            }

            foreach (var entry in entries)
            {
                if (!string.IsNullOrWhiteSpace(entry.ExternalReference)
                    && stagedBySop.TryGetValue(entry.ExternalReference!, out var staged)
                    && !string.IsNullOrWhiteSpace(staged.SourceKind))
                {
                    return staged.SourceKind;
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(record.DicomUid))
        {
            if (stagedBySop.TryGetValue(record.DicomUid!, out var bySop) && !string.IsNullOrWhiteSpace(bySop.SourceKind))
            {
                return bySop.SourceKind;
            }

            if (stagedBySeries.TryGetValue(record.DicomUid!, out var bySeries)
                && bySeries.FirstOrDefault()?.SourceKind is { Length: > 0 } seriesSource)
            {
                return seriesSource;
            }
        }

        return "unknown";
    }

    private static string? ResolveFrameOfReference(
        ClinicalObjectRecord record,
        IReadOnlyDictionary<string, StagedInstanceRecord> stagedBySop,
        IReadOnlyDictionary<string, SeriesRecord> seriesByUid)
    {
        if (record.Kind == ClinicalObjectKind.ImageSeries
            && !string.IsNullOrWhiteSpace(record.DicomUid)
            && seriesByUid.TryGetValue(record.DicomUid!, out var series))
        {
            return series.FrameOfReferenceUid;
        }

        return !string.IsNullOrWhiteSpace(record.DicomUid)
            && stagedBySop.TryGetValue(record.DicomUid!, out var staged)
            ? staged.FrameOfReferenceUid
            : null;
    }

    private static string ToWireRevisionStatus(ClinicalRevisionRecord? latest) =>
        latest is null ? "none" : ToWireRevisionStatus(latest.Status);

    private static string ToWireRevisionStatus(ClinicalRevisionStatus status) => status switch
    {
        ClinicalRevisionStatus.Draft => "draft",
        ClinicalRevisionStatus.InReview => "in_review",
        ClinicalRevisionStatus.Approved => "approved",
        _ => status.ToString().ToLowerInvariant(),
    };

    private static string ToWireProvenanceEntryType(ClinicalProvenanceEntryType entryType) => entryType switch
    {
        ClinicalProvenanceEntryType.DicomInstance => "dicom_instance",
        ClinicalProvenanceEntryType.ClinicalRevision => "clinical_revision",
        ClinicalProvenanceEntryType.Artifact => "artifact",
        ClinicalProvenanceEntryType.Algorithm => "algorithm",
        ClinicalProvenanceEntryType.SchemaVersion => "schema_version",
        ClinicalProvenanceEntryType.UnsupportedFeature => "unsupported_feature",
        _ => entryType.ToString().ToLowerInvariant(),
    };

    private static IReadOnlyList<ExplorerWarning> BuildWarnings(
        ClinicalObjectRecord record,
        IReadOnlyList<ClinicalRevisionRecord> revisions,
        IReadOnlyList<ClinicalObjectReferenceRecord> outgoingReferences)
    {
        var warnings = new List<ExplorerWarning>();
        if (revisions.Count == 0)
        {
            warnings.Add(new ExplorerWarning(
                "explorer.missing_revision",
                $"Object {record.ObjectId} ({record.Kind}) has no content revision yet; open or import a revision before clinical use.",
                "warning"));
        }

        if (outgoingReferences.Any(row => row.ValidationState == ClinicalReferenceValidationState.Unresolved))
        {
            warnings.Add(new ExplorerWarning(
                "explorer.unresolved_reference",
                "One or more referenced objects have not been validated; dependent clinical content may be incomplete.",
                "warning"));
        }

        if (outgoingReferences.Any(row => row.ValidationState == ClinicalReferenceValidationState.Invalid))
        {
            warnings.Add(new ExplorerWarning(
                "explorer.invalid_reference",
                "One or more referenced objects are recorded as invalid (incompatible or missing); do not treat this object as releasable.",
                "error"));
        }

        switch (record.Kind)
        {
            case ClinicalObjectKind.StructureSet when !outgoingReferences.Any(row => row.RelationType == ClinicalReferenceType.ContourReferencesImageSeries):
                warnings.Add(new ExplorerWarning(
                    "explorer.missing_image_reference",
                    "Structure set has no image series reference recorded; contours cannot be anchored to an image dataset.",
                    "warning"));
                break;
            case ClinicalObjectKind.Plan when !outgoingReferences.Any(row => row.RelationType == ClinicalReferenceType.PlanUsesStructureSet):
                warnings.Add(new ExplorerWarning(
                    "explorer.missing_structure_set_reference",
                    "Plan has no structure set reference recorded; open the plan after resolving its structure set.",
                    "warning"));
                break;
            case ClinicalObjectKind.Dose when !outgoingReferences.Any(row => row.RelationType == ClinicalReferenceType.DoseForPlan):
                warnings.Add(new ExplorerWarning(
                    "explorer.missing_plan_reference",
                    "Dose has no plan reference recorded; dose context cannot be resolved.",
                    "warning"));
                break;
            case ClinicalObjectKind.Registration when outgoingReferences.Count(row => row.RelationType == ClinicalReferenceType.RegistrationLinksSeries) < 2:
                warnings.Add(new ExplorerWarning(
                    "explorer.incomplete_registration",
                    "Registration does not link two image series; it cannot authorize co-display across frames.",
                    "warning"));
                break;
        }

        return warnings;
    }
}
