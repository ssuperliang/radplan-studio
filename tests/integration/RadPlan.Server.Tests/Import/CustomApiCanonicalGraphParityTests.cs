namespace RadPlan.Server.Tests;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using RadPlan.Connectors.CustomApi;
using RadPlan.Connectors.DicomCommon;
using RadPlan.Modules.Interoperability.Contracts.Connectors;
using RadPlan.Persistence;
using RadPlan.Persistence.Clinical;
using Xunit;

/// <summary>
/// T2.3.2 acceptance: a custom API source must produce the SAME canonical graph as DICOM. Two
/// structurally equivalent batches (CT series + RTSS + RT plan + RT dose) are staged and
/// published — one from synthetic DICOM Part 10 bytes, one from custom API JSON manifests mapped
/// through <see cref="CustomApiSchemaMapper"/> — and their published graphs are compared shape
/// for shape: same object kinds, same reference topology, same imaging anchors, same revision
/// counts. PostgreSQL required; skips without <c>RADPLAN_TEST_POSTGRES</c> (CI always sets it).
/// </summary>
public sealed class CustomApiCanonicalGraphParityTests
{
    [Fact]
    public async Task Custom_api_source_produces_the_same_canonical_graph_as_dicom()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var factory = TestAuthentication.CreateFactory(connectionString: database.ConnectionString);
        await using var scope = factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<DatabaseSchemaService>().ApplyMigrationsAsync();

        var staging = scope.ServiceProvider.GetRequiredService<ImportStagingService>();
        var publish = scope.ServiceProvider.GetRequiredService<ImportPublishService>();
        var actor = new ClinicalActor("parity@example.org", justification: "custom api parity test");

        // ---- Batch 1: synthetic DICOM Part 10 bytes (the DICOM baseline path). ----
        var dicomUids = ParityUids.New();
        var dicomPatientIdentifier = $"PAR-DICOM-{dicomUids.Run}";
        var dicomBatch = await staging.StageAsync(
            actor, "dicomweb", "parity-dicom",
            DicomDrafts(dicomUids, dicomPatientIdentifier));
        Assert.Empty(dicomBatch.Diagnostics);
        await staging.ResolveAsync(actor, dicomBatch.BatchId);
        var dicomPublish = await publish.PublishAsync(
            actor, dicomBatch.BatchId, instanceIds: null, idempotencyKey: $"parity-dicom-{dicomUids.Run}");
        Assert.True(dicomPublish.Published, string.Join(";", dicomPublish.Refusals.Select(r => r.Reason)));

        // ---- Batch 2: custom API JSON manifests with equivalent clinical content. ----
        var customUids = ParityUids.New();
        var customPatientIdentifier = $"PAR-CUSTOM-{customUids.Run}";
        var customBatch = await staging.StageAsync(
            actor, "custom-api", "parity-custom",
            CustomDrafts(customUids, customPatientIdentifier));
        Assert.Empty(customBatch.Diagnostics);
        await staging.ResolveAsync(actor, customBatch.BatchId);
        var customPublish = await publish.PublishAsync(
            actor, customBatch.BatchId, instanceIds: null, idempotencyKey: $"parity-custom-{customUids.Run}");
        Assert.True(customPublish.Published, string.Join(";", customPublish.Refusals.Select(r => r.Reason)));

        // ---- Compare the published graphs shape for shape. ----
        var context = await scope.ServiceProvider.GetRequiredService<IDbContextFactory<RadPlanDbContext>>()
            .CreateDbContextAsync();

        var dicomPatientId = await MatchedPatientId(context, dicomPatientIdentifier);
        var customPatientId = await MatchedPatientId(context, customPatientIdentifier);

        var dicomObjects = await ObjectsForPatient(context, dicomPatientId);
        var customObjects = await ObjectsForPatient(context, customPatientId);

        Assert.Equal(
            dicomObjects.Select(o => o.Kind).OrderBy(k => k).ToList(),
            customObjects.Select(o => o.Kind).OrderBy(k => k).ToList());

        var dicomReferences = await ReferenceTopology(context, dicomObjects);
        var customReferences = await ReferenceTopology(context, customObjects);
        Assert.Equal(dicomReferences, customReferences);

        var dicomAnchors = await AnchorShape(context, dicomPatientId);
        var customAnchors = await AnchorShape(context, customPatientId);
        Assert.Equal(dicomAnchors, customAnchors);

        var dicomRevisions = await RevisionCount(context, dicomObjects);
        var customRevisions = await RevisionCount(context, customObjects);
        Assert.Equal(dicomRevisions, customRevisions);
    }

    // ---- Draft construction. ----

    private static List<StagedInstanceDraft> DicomDrafts(ParityUids uids, string patientIdentifier)
    {
        var parser = new DicomInstanceParser();
        var payloads = new (string Location, byte[] Bytes)[]
        {
            ("ct.dcm", SyntheticImportDicom.CreateImage(uids.StudyUid, uids.ImageSeriesUid, uids.CtSopUid, uids.FrameOfReferenceUid)),
            ("rtss.dcm", SyntheticImportDicom.CreateRtss(uids.StudyUid, uids.RtssSeriesUid, uids.RtssSopUid, uids.CtSopUid)),
            ("plan.dcm", SyntheticImportDicom.CreateRtPlan(uids.StudyUid, uids.PlanSeriesUid, uids.PlanSopUid, uids.RtssSopUid)),
            ("dose.dcm", SyntheticImportDicom.CreateRtDose(uids.StudyUid, uids.DoseSeriesUid, uids.DoseSopUid, uids.PlanSopUid)),
        };

        var drafts = new List<StagedInstanceDraft>(payloads.Length);
        foreach (var (location, bytes) in payloads)
        {
            var header = parser.Parse($"parity-{location}", SourceKind.DicomWeb, location, bytes);
            drafts.Add(ToDraft(header with { PatientId = patientIdentifier }));
        }

        return drafts;
    }

    private static List<StagedInstanceDraft> CustomDrafts(ParityUids uids, string patientIdentifier)
    {
        var payload = CustomApiParityPayload(uids.Run);
        var manifests = new CustomApiObjectManifest[]
        {
            new()
            {
                PatientIdentifier = patientIdentifier,
                PatientIdentifierIssuer = SyntheticImportDicom.PatientIssuer,
                StudyInstanceUid = uids.StudyUid,
                SeriesInstanceUid = uids.ImageSeriesUid,
                SopInstanceUid = uids.CtSopUid,
                SopClassUid = SyntheticImportDicom.CtSopClass,
                Modality = "CT",
                TransferSyntaxUid = "1.2.840.10008.1.2.1",
                InstanceNumber = "1",
                FrameOfReferenceUid = uids.FrameOfReferenceUid,
                ReferencedSopInstanceUids = [],
                ContentBase64 = Convert.ToBase64String(payload),
            },
            new()
            {
                PatientIdentifier = patientIdentifier,
                PatientIdentifierIssuer = SyntheticImportDicom.PatientIssuer,
                StudyInstanceUid = uids.StudyUid,
                SeriesInstanceUid = uids.RtssSeriesUid,
                SopInstanceUid = uids.RtssSopUid,
                SopClassUid = SyntheticImportDicom.RtStructureSetSopClass,
                Modality = "RTSTRUCT",
                TransferSyntaxUid = "1.2.840.10008.1.2.1",
                ReferencedSopInstanceUids = [uids.CtSopUid],
                ContentBase64 = Convert.ToBase64String(payload),
            },
            new()
            {
                PatientIdentifier = patientIdentifier,
                PatientIdentifierIssuer = SyntheticImportDicom.PatientIssuer,
                StudyInstanceUid = uids.StudyUid,
                SeriesInstanceUid = uids.PlanSeriesUid,
                SopInstanceUid = uids.PlanSopUid,
                SopClassUid = SyntheticImportDicom.RtPlanSopClass,
                Modality = "RTPLAN",
                TransferSyntaxUid = "1.2.840.10008.1.2.1",
                ReferencedSopInstanceUids = [uids.RtssSopUid],
                ContentBase64 = Convert.ToBase64String(payload),
            },
            new()
            {
                PatientIdentifier = patientIdentifier,
                PatientIdentifierIssuer = SyntheticImportDicom.PatientIssuer,
                StudyInstanceUid = uids.StudyUid,
                SeriesInstanceUid = uids.DoseSeriesUid,
                SopInstanceUid = uids.DoseSopUid,
                SopClassUid = SyntheticImportDicom.RtDoseSopClass,
                Modality = "RTDOSE",
                TransferSyntaxUid = "1.2.840.10008.1.2.1",
                ReferencedSopInstanceUids = [uids.PlanSopUid],
                ContentBase64 = Convert.ToBase64String(payload),
            },
        };

        return manifests
            .Select(manifest => ToDraft(CustomApiSchemaMapper.Map(manifest.SopInstanceUid!, manifest, payload, "parity")))
            .ToList();
    }

    private static byte[] CustomApiParityPayload(string run) =>
        System.Text.Encoding.UTF8.GetBytes($"custom-api-parity-payload-{run}");

    /// <summary>The exact header→draft conversion the import endpoints use (parity by construction).</summary>
    private static StagedInstanceDraft ToDraft(DicomInstanceHeader header) => new(
        header.SourceLocation,
        header.StudyInstanceUid,
        header.SeriesInstanceUid,
        header.SopInstanceUid,
        header.SopClassUid,
        header.Modality,
        header.TransferSyntaxUid,
        header.FrameOfReferenceUid,
        header.PatientId,
        header.PatientIdIssuer,
        header.PatientName,
        header.PatientBirthDate,
        header.PatientSex,
        header.InstanceNumber,
        header.ReferencedSopInstanceUids,
        header.ByteLength,
        header.ChecksumSha256,
        header.Diagnostics.Select(d => new StagedDiagnostic(d.Code, d.Message)).ToList());

    // ---- Graph comparison helpers. ----

    private static async Task<Guid> MatchedPatientId(RadPlanDbContext context, string identifier)
    {
        var patientId = await context.PatientIdentifiers
            .Where(row => row.Identifier == identifier)
            .Select(row => (Guid?)row.PatientId)
            .SingleOrDefaultAsync();
        Assert.True(patientId.HasValue, $"No patient matched identifier {identifier}");
        return patientId.Value;
    }

    private static async Task<List<ClinicalObjectRecord>> ObjectsForPatient(RadPlanDbContext context, Guid patientId) =>
        await context.ClinicalObjects
            .Where(row => row.PatientId == patientId)
            .OrderBy(row => row.DicomUid)
            .ToListAsync();

    private static async Task<List<string>> ReferenceTopology(RadPlanDbContext context, List<ClinicalObjectRecord> objects)
    {
        var ids = objects.Select(o => o.ObjectId).ToList();
        var byId = objects.ToDictionary(o => o.ObjectId, o => o.Kind);
        var references = await context.ClinicalObjectReferences
            .Where(row => ids.Contains(row.SourceObjectId) || ids.Contains(row.TargetObjectId))
            .ToListAsync();
        return references
            .Select(row =>
                $"{Kind(byId, row.SourceObjectId)}:{row.RelationType}:{Kind(byId, row.TargetObjectId)}:{row.ValidationState}")
            .OrderBy(row => row, StringComparer.Ordinal)
            .ToList();
    }

    private static string Kind(IReadOnlyDictionary<Guid, ClinicalObjectKind> byId, Guid objectId) =>
        byId.TryGetValue(objectId, out var kind) ? kind.ToString() : "external";

    private static async Task<List<string>> AnchorShape(RadPlanDbContext context, Guid patientId)
    {
        var studies = await context.Studies.Where(row => row.PatientId == patientId).ToListAsync();
        var studyIds = studies.Select(s => s.StudyId).ToList();
        var series = await context.Series
            .Where(row => studyIds.Contains(row.StudyId))
            .OrderBy(row => row.SeriesInstanceUid)
            .ToListAsync();
        return series
            .Select(row => $"{row.Modality}:{(string.IsNullOrWhiteSpace(row.FrameOfReferenceUid) ? "-" : "frame")}")
            .OrderBy(row => row, StringComparer.Ordinal)
            .ToList();
    }

    private static async Task<int> RevisionCount(RadPlanDbContext context, List<ClinicalObjectRecord> objects)
    {
        var ids = objects.Select(o => o.ObjectId).ToList();
        return await context.ClinicalRevisions.CountAsync(row => ids.Contains(row.ObjectId));
    }

    /// <summary>Deterministic-per-test UID set with a run tag for unique patient identity.</summary>
    private sealed record ParityUids(
        string Run,
        string StudyUid,
        string ImageSeriesUid,
        string RtssSeriesUid,
        string PlanSeriesUid,
        string DoseSeriesUid,
        string FrameOfReferenceUid,
        string CtSopUid,
        string RtssSopUid,
        string PlanSopUid,
        string DoseSopUid)
    {
        public static ParityUids New()
        {
            string Uid() => "1.2.826.0.1.3680043.10.777.9" + string.Concat(
                Guid.NewGuid().ToByteArray().Select(b => (b % 10).ToString()));
            var run = Guid.NewGuid().ToString("N")[..8];
            return new ParityUids(run, Uid(), Uid(), Uid(), Uid(), Uid(), Uid(), Uid(), Uid(), Uid(), Uid());
        }
    }
}
