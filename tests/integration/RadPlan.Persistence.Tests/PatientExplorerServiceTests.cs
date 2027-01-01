using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using RadPlan.Persistence.Clinical;
using Xunit;

namespace RadPlan.Persistence.Tests;

/// <summary>
/// PostgreSQL integration tests for the patient/course explorer read model (F2.4 T2.4.1):
/// objects reachable without re-import, source/approval badges and diagnostic warnings for
/// missing revisions/references. Skips when <c>RADPLAN_TEST_POSTGRES</c> is not configured.
/// </summary>
public sealed class PatientExplorerServiceTests
{
    private static readonly ClinicalActor Actor = new("explorer@example.org", justification: "explorer test");

    [Fact]
    public async Task Explorer_exposes_every_registered_object_and_warns_about_missing_revisions_and_references()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var provider = BuildProvider(database.ConnectionString);
        await ApplyMigrationsAsync(provider);
        var identity = provider.GetRequiredService<PatientIdentityService>();
        var graph = provider.GetRequiredService<ClinicalGraphService>();
        var revisions = provider.GetRequiredService<ClinicalRevisionService>();
        var explorer = provider.GetRequiredService<PatientExplorerService>();

        var patientId = (await identity.RegisterPatientAsync(Actor, "HOSP-A", "MRN-100")).PatientId!.Value;
        var courseId = (await identity.RegisterCourseAsync(Actor, patientId, "C1", "curative")).CourseId;

        // A plan object registered directly (no DICOM anchor) with no revision yet.
        var unfiledPlan = (await graph.RegisterObjectAsync(Actor, patientId, ClinicalObjectKind.Plan, "Orphan plan", courseId: courseId)).ObjectId;
        // A structure set with an image-series reference recorded as invalid, plus a revision.
        var imageSeries = (await graph.RegisterObjectAsync(Actor, patientId, ClinicalObjectKind.ImageSeries, "CT series", dicomUid: "1.2.3.4.5")).ObjectId;
        var structureSet = (await graph.RegisterObjectAsync(Actor, patientId, ClinicalObjectKind.StructureSet, "RTSS", dicomUid: "1.2.3.4.6")).ObjectId;
        var draft = await revisions.CreateDraftAsync(Actor, structureSet, new string('a', 64), [ClinicalTestSupport.SchemaMarker()]);
        var reference = await graph.AddReferenceAsync(Actor, structureSet, imageSeries, ClinicalReferenceType.ContourReferencesImageSeries);
        await graph.ValidateReferenceAsync(Actor, reference.ReferenceId, ClinicalReferenceValidationState.Invalid);

        // A registration linking only one series is flagged incomplete.
        var registration = (await graph.RegisterObjectAsync(Actor, patientId, ClinicalObjectKind.Registration, "Registration", dicomUid: "1.2.3.4.7")).ObjectId;
        await graph.AddReferenceAsync(Actor, registration, imageSeries, ClinicalReferenceType.RegistrationLinksSeries, ClinicalReferenceRole.Source);

        var view = await explorer.GetPatientExplorerAsync(patientId);

        Assert.Equal(patientId, view.Patient.PatientId);
        Assert.Contains(view.Patient.Identifiers, identifier => identifier.Issuer == "HOSP-A" && identifier.Identifier == "MRN-100");
        var course = Assert.Single(view.Courses);
        Assert.Equal("C1", course.Label);
        Assert.Equal(1, course.ObjectCount); // the orphan plan is filed under C1

        var objects = view.Objects.ToDictionary(item => item.ObjectId);
        Assert.Equal(4, objects.Count);

        // Unfiled objects stay reachable through the unfiled list (no re-import required).
        Assert.Contains(unfiledPlan, view.UnfiledObjectIds);
        Assert.Contains(structureSet, view.UnfiledObjectIds);
        Assert.Contains(registration, view.UnfiledObjectIds);
        Assert.Contains(imageSeries, view.UnfiledObjectIds);
        Assert.Equal(objects.Count, view.UnfiledObjectIds.Count);

        var planView = objects[unfiledPlan];
        Assert.Equal("Plan", planView.Kind);
        Assert.Equal("none", planView.ApprovalState);
        Assert.Equal(0, planView.RevisionCount);
        Assert.Equal("unknown", planView.SourceKind);
        Assert.Equal(courseId, planView.CourseId);
        Assert.Contains(planView.Warnings, warning => warning.Code == "explorer.missing_revision");
        Assert.Contains(planView.Warnings, warning => warning.Code == "explorer.missing_structure_set_reference");

        var structureView = objects[structureSet];
        Assert.Equal("draft", structureView.ApprovalState);
        Assert.Equal(draft.RevisionId, structureView.LatestRevisionId);
        Assert.Equal(1, structureView.RevisionCount);
        Assert.Contains(structureView.Warnings, warning => warning.Code == "explorer.invalid_reference");

        var registrationView = objects[registration];
        Assert.Contains(registrationView.Warnings, warning => warning.Code == "explorer.incomplete_registration");

        var relation = Assert.Single(view.Relations, edge => edge.SourceObjectId == structureSet);
        Assert.Equal("ContourReferencesImageSeries", relation.RelationType);
        Assert.Equal("invalid", relation.ValidationState);
    }

    [Fact]
    public async Task Explorer_maps_staged_instances_to_series_and_reports_import_source_and_revision_state()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var provider = BuildProvider(database.ConnectionString);
        await ApplyMigrationsAsync(provider);
        var identity = provider.GetRequiredService<PatientIdentityService>();
        var graph = provider.GetRequiredService<ClinicalGraphService>();
        var revisions = provider.GetRequiredService<ClinicalRevisionService>();
        var explorer = provider.GetRequiredService<PatientExplorerService>();
        var factory = provider.GetRequiredService<IDbContextFactory<RadPlanDbContext>>();

        var patientId = (await identity.RegisterPatientAsync(Actor, "HOSP-A", "MRN-200")).PatientId!.Value;
        var studyId = (await identity.CreateStudyAsync(Actor, patientId, "1.2.3.100", null, "Study")).StudyId;
        var seriesId = (await identity.CreateSeriesAsync(Actor, studyId, "1.2.3.100.1", "CT", "1.2.3.999")).SeriesId;
        var seriesObject = (await graph.RegisterObjectAsync(Actor, patientId, ClinicalObjectKind.ImageSeries, "CT", dicomUid: "1.2.3.100.1")).ObjectId;
        var rtssObject = (await graph.RegisterObjectAsync(Actor, patientId, ClinicalObjectKind.StructureSet, "RTSS", dicomUid: "1.2.3.200")).ObjectId;
        var planObject = (await graph.RegisterObjectAsync(Actor, patientId, ClinicalObjectKind.Plan, "Plan P1", dicomUid: "1.2.3.300")).ObjectId;
        await graph.AddReferenceAsync(Actor, rtssObject, seriesObject, ClinicalReferenceType.ContourReferencesImageSeries);
        await graph.AddReferenceAsync(Actor, planObject, rtssObject, ClinicalReferenceType.PlanUsesStructureSet);

        var planDraft = await revisions.CreateDraftAsync(Actor, planObject, new string('b', 64), [ClinicalTestSupport.SchemaMarker()]);
        await revisions.SubmitForReviewAsync(Actor, planDraft.RevisionId);
        await revisions.ApproveAsync(Actor, planDraft.RevisionId, "approved");

        await using (var context = await factory.CreateDbContextAsync())
        {
            var batchId = Guid.NewGuid();
            context.ImportBatches.Add(new ImportBatchRecord
            {
                BatchId = batchId,
                SourceKind = "folder",
                SourceLabel = "CD folder",
                Status = ImportBatchStatus.Published,
                CreatedByIdentity = Actor.Identity,
                CreatedAt = DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow,
            });
            context.StagedInstances.AddRange(
                new StagedInstanceRecord
                {
                    StagedInstanceId = Guid.NewGuid(),
                    BatchId = batchId,
                    SourceKind = "folder",
                    StudyInstanceUid = "1.2.3.100",
                    SeriesInstanceUid = "1.2.3.100.1",
                    SopInstanceUid = "1.2.3.100.1.1",
                    PatientIdentifier = "MRN-200",
                    PatientIdentifierIssuer = "HOSP-A",
                    PatientName = "Explorer^Test",
                    PatientBirthDate = "19700101",
                    PatientSex = "O",
                    MatchedPatientId = patientId,
                    ObjectState = StagedObjectState.Published,
                    ChecksumSha256 = new string('c', 64),
                    ByteLength = 10,
                    CreatedAt = DateTimeOffset.UtcNow,
                    UpdatedAt = DateTimeOffset.UtcNow,
                },
                new StagedInstanceRecord
                {
                    StagedInstanceId = Guid.NewGuid(),
                    BatchId = batchId,
                    SourceKind = "folder",
                    StudyInstanceUid = "1.2.3.100",
                    SeriesInstanceUid = "1.2.3.100.9",
                    SopInstanceUid = "1.2.3.200",
                    PatientIdentifier = "MRN-200",
                    PatientIdentifierIssuer = "HOSP-A",
                    MatchedPatientId = patientId,
                    FrameOfReferenceUid = "1.2.3.999",
                    ObjectState = StagedObjectState.Published,
                    ChecksumSha256 = new string('d', 64),
                    ByteLength = 10,
                    CreatedAt = DateTimeOffset.UtcNow,
                    UpdatedAt = DateTimeOffset.UtcNow,
                });
            await context.SaveChangesAsync();
        }

        var view = await explorer.GetPatientExplorerAsync(patientId);

        Assert.Equal("Explorer^Test", view.Patient.DisplayName);
        Assert.Equal("19700101", view.Patient.BirthDate);
        var study = Assert.Single(view.Studies);
        Assert.Equal("1.2.3.100", study.StudyInstanceUid);
        var series = Assert.Single(study.Series);
        Assert.Equal(seriesId, series.SeriesId);
        Assert.Equal(1, series.InstanceCount);
        Assert.Equal(seriesObject, series.CanonicalObjectId);
        Assert.Contains(seriesObject, series.ObjectIds);

        var objects = view.Objects.ToDictionary(item => item.ObjectId);
        var planView = objects[planObject];
        Assert.Equal("approved", planView.ApprovalState);
        Assert.Equal(planDraft.RevisionId, planView.LatestRevisionId);
        Assert.Equal(planDraft.RevisionId, planView.CurrentApprovedRevisionId);
        Assert.Equal("unknown", planView.SourceKind); // no DICOM provenance recorded on this seeded revision

        var seriesView = objects[seriesObject];
        Assert.Equal("folder", seriesView.SourceKind);
        Assert.Equal("1.2.3.999", seriesView.FrameOfReferenceUid);
        Assert.Contains(seriesView.Warnings, warning => warning.Code == "explorer.missing_revision");

        var rtssView = objects[rtssObject];
        Assert.Equal("1.2.3.999", rtssView.FrameOfReferenceUid);
        Assert.Contains(rtssView.Warnings, warning => warning.Code == "explorer.unresolved_reference");
        Assert.DoesNotContain(rtssView.Warnings, warning => warning.Code == "explorer.missing_image_reference");

        // Objects attached to an existing series anchor stay reachable through that series (no
        // unfiled fallback); objects without a matching study/series anchor remain reachable via
        // the unfiled list rather than disappearing.
        Assert.DoesNotContain(seriesObject, view.UnfiledObjectIds);
        Assert.Contains(rtssObject, view.UnfiledObjectIds);
        Assert.Contains(planObject, view.UnfiledObjectIds);
    }

    [Fact]
    public async Task Object_resolution_restores_exact_revision_and_rejects_mismatched_links()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var provider = BuildProvider(database.ConnectionString);
        await ApplyMigrationsAsync(provider);
        var identity = provider.GetRequiredService<PatientIdentityService>();
        var graph = provider.GetRequiredService<ClinicalGraphService>();
        var revisions = provider.GetRequiredService<ClinicalRevisionService>();
        var explorer = provider.GetRequiredService<PatientExplorerService>();

        var patientA = (await identity.RegisterPatientAsync(Actor, "HOSP-A", "MRN-300")).PatientId!.Value;
        var patientB = (await identity.RegisterPatientAsync(Actor, "HOSP-B", "MRN-301")).PatientId!.Value;
        var plan = (await graph.RegisterObjectAsync(Actor, patientA, ClinicalObjectKind.Plan, "Plan A")).ObjectId;
        var other = (await graph.RegisterObjectAsync(Actor, patientA, ClinicalObjectKind.Plan, "Plan B")).ObjectId;

        var rev1 = await revisions.CreateDraftAsync(Actor, plan, new string('1', 64), [ClinicalTestSupport.SchemaMarker()]);
        await revisions.ApproveAsync(Actor, rev1.RevisionId, "approved v1");
        var rev2 = await revisions.CreateDraftAsync(Actor, plan, new string('2', 64), [ClinicalTestSupport.SchemaMarker()]);
        var otherRev = await revisions.CreateDraftAsync(Actor, other, new string('3', 64), [ClinicalTestSupport.SchemaMarker()]);

        // Deep link pinned to the historical approved revision: restored as-is, not promoted to latest.
        var pinned = await explorer.GetObjectAsync(patientA, plan, rev1.RevisionId);
        Assert.Equal("exact", pinned.ResolvedFrom);
        Assert.True(pinned.IsHistorical);
        Assert.Equal(rev1.RevisionId, pinned.RequestedRevisionId);
        Assert.Equal(rev1.RevisionId, pinned.Revision!.RevisionId);
        Assert.Equal(1, pinned.Revision.RevisionNo);
        Assert.Equal("approved", pinned.Revision.Status);
        Assert.Equal(new string('1', 64), pinned.Revision.ContentHash);
        Assert.Equal(rev1.RevisionToken, pinned.Revision.RevisionToken);
        Assert.Contains(pinned.Revision.Provenance, entry => entry.EntryType == "schema_version");
        Assert.Equal(rev2.RevisionId, pinned.Object.LatestRevisionId);
        Assert.Equal(2, pinned.Object.LatestRevisionNo);
        Assert.Equal("draft", pinned.Object.ApprovalState);
        Assert.Equal(rev1.RevisionId, pinned.Object.CurrentApprovedRevisionId);
        Assert.Equal(2, pinned.Object.RevisionCount);

        // Pinned latest revision and unpinned link both resolve revision 2.
        var pinnedLatest = await explorer.GetObjectAsync(patientA, plan, rev2.RevisionId);
        Assert.Equal("exact", pinnedLatest.ResolvedFrom);
        Assert.False(pinnedLatest.IsHistorical);
        Assert.Equal(2, pinnedLatest.Revision!.RevisionNo);
        var unpinned = await explorer.GetObjectAsync(patientA, plan);
        Assert.Equal("latest", unpinned.ResolvedFrom);
        Assert.False(unpinned.IsHistorical);
        Assert.Null(unpinned.RequestedRevisionId);
        Assert.Equal(rev2.RevisionId, unpinned.Revision!.RevisionId);

        // Object with no revision yet resolves to "none" instead of inventing a revision.
        var bare = (await graph.RegisterObjectAsync(Actor, patientA, ClinicalObjectKind.Dose, "Dose uncaptured")).ObjectId;
        var noRevision = await explorer.GetObjectAsync(patientA, bare);
        Assert.Equal("none", noRevision.ResolvedFrom);
        Assert.Null(noRevision.Revision);
        Assert.Contains(noRevision.Object.Warnings, warning => warning.Code == "explorer.missing_revision");

        // Cross-patient, cross-object and unknown revision links fail closed.
        await Assert.ThrowsAsync<ClinicalNotFoundException>(() => explorer.GetObjectAsync(patientB, plan));
        await Assert.ThrowsAsync<ClinicalNotFoundException>(() => explorer.GetObjectAsync(patientA, plan, otherRev.RevisionId));
        await Assert.ThrowsAsync<ClinicalNotFoundException>(() => explorer.GetObjectAsync(patientA, plan, Guid.NewGuid()));
        await Assert.ThrowsAsync<ClinicalNotFoundException>(() => explorer.GetObjectAsync(Guid.NewGuid(), plan));
    }

    private static ServiceProvider BuildProvider(string connectionString)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Persistence:ConnectionString"] = connectionString,
            })
            .Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddPersistence(configuration);
        return services.BuildServiceProvider();
    }

    private static Task ApplyMigrationsAsync(ServiceProvider provider) =>
        provider.GetRequiredService<DatabaseSchemaService>().ApplyMigrationsAsync();
}
