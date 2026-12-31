using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using RadPlan.Contracts.Errors;
using RadPlan.Persistence.Clinical;
using Xunit;

namespace RadPlan.Persistence.Tests;

/// <summary>
/// PostgreSQL integration tests for immutable clinical revisions (T2.1.3): the approved-revisions-
/// are-immutable red line proved at the database level (raw UPDATE/DELETE rejected by the guard
/// trigger), the service state machine, idempotency keys and provenance append-only behaviour.
/// Skips when <c>RADPLAN_TEST_POSTGRES</c> is not configured (CI always sets it).
/// </summary>
public sealed class ClinicalRevisionServiceTests
{
    private static readonly ClinicalActor Author = new("author@example.org", justification: "authoring");
    private static readonly ClinicalActor Approver = new("physician@example.org", justification: "clinical approval");

    private const string ContentHashV1 = "1111111111111111111111111111111111111111111111111111111111111111";
    private const string ContentHashV2 = "2222222222222222222222222222222222222222222222222222222222222222";

    [Fact]
    public async Task Revisions_follow_the_lifecycle_and_approval_is_terminal()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var provider = BuildProvider(database.ConnectionString);
        await ApplyMigrationsAsync(provider);
        var graph = provider.GetRequiredService<ClinicalGraphService>();
        var revisions = provider.GetRequiredService<ClinicalRevisionService>();

        var patient = (await provider.GetRequiredService<PatientIdentityService>()
            .RegisterPatientAsync(Author, "HOSP-A", "P1")).PatientId!.Value;
        var plan = (await graph.RegisterObjectAsync(Author, patient, ClinicalObjectKind.Plan, "Plan P1")).ObjectId;

        var draft = await revisions.CreateDraftAsync(
            Author, plan, ContentHashV1,
            [
                new RevisionProvenanceDraft(ClinicalProvenanceEntryType.DicomInstance, ExternalReference: "1.2.840.10008.5.1.4.1.1.2"),
                ClinicalTestSupport.SchemaMarker(),
            ]);

        Assert.Equal(RevisionCreationOutcome.Created, draft.Outcome);
        Assert.Equal(1, draft.RevisionNo);
        Assert.NotEmpty(draft.RevisionToken);

        // Draft → in_review → approved records the approving actor and justification.
        var inReview = await revisions.SubmitForReviewAsync(Author, draft.RevisionId);
        Assert.Equal(ClinicalRevisionStatus.InReview, inReview.Status);

        var approved = await revisions.ApproveAsync(Approver, draft.RevisionId, "verified against prescription");
        Assert.Equal(ClinicalRevisionStatus.Approved, approved.Status);

        var snapshot = await revisions.GetRevisionAsync(draft.RevisionId);
        Assert.Equal(draft.RevisionId, (await revisions.GetCurrentApprovedAsync(plan))!.RevisionId);
        Assert.Equal(2, snapshot.Provenance.Count);
        Assert.Equal("1.2.840.10008.5.1.4.1.1.2", snapshot.Provenance[0].ExternalReference);
        Assert.NotEqual(snapshot.ProvenanceManifestHash, string.Empty);

        // Editing an approved object creates a NEW draft revision; the old one stays approved.
        var edited = await revisions.CreateDraftAsync(Author, plan, ContentHashV2, [ClinicalTestSupport.SchemaMarker()]);
        Assert.Equal(2, edited.RevisionNo);
        var current = await revisions.GetCurrentApprovedAsync(plan);
        Assert.Equal(draft.RevisionId, current!.RevisionId);
        Assert.Equal(ContentHashV1, current.ContentHash);

        // Approving the new revision supersedes by revision number; both approved rows coexist.
        await revisions.ApproveAsync(Approver, edited.RevisionId);
        Assert.Equal(edited.RevisionId, (await revisions.GetCurrentApprovedAsync(plan))!.RevisionId);
    }

    [Fact]
    public async Task Approved_revisions_cannot_be_overwritten_through_the_service_or_the_database()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var provider = BuildProvider(database.ConnectionString);
        await ApplyMigrationsAsync(provider);
        var graph = provider.GetRequiredService<ClinicalGraphService>();
        var revisions = provider.GetRequiredService<ClinicalRevisionService>();

        var patient = (await provider.GetRequiredService<PatientIdentityService>()
            .RegisterPatientAsync(Author, "HOSP-A", "P1")).PatientId!.Value;
        var structureSet = (await graph.RegisterObjectAsync(Author, patient, ClinicalObjectKind.StructureSet, "RTSS A")).ObjectId;
        var revision = await revisions.CreateDraftAsync(Author, structureSet, ContentHashV1, [ClinicalTestSupport.SchemaMarker()]);
        await revisions.ApproveAsync(Approver, revision.RevisionId);

        // Service-layer guard: no transition out of approved, no re-approval.
        var serviceMutation = await Record.ExceptionAsync(() => revisions.SubmitForReviewAsync(Author, revision.RevisionId));
        var conflict = Assert.IsType<ClinicalConflictException>(serviceMutation);
        Assert.Contains("immutable", conflict.Message, StringComparison.Ordinal);

        // Database-layer guard: raw UPDATE is rejected.
        await using (var connection = new NpgsqlConnection(database.ConnectionString))
        {
            await connection.OpenAsync();
            await using var update = new NpgsqlCommand(
                "UPDATE patient.object_revisions SET content_hash = @hash WHERE revision_id = @id", connection);
            update.Parameters.AddWithValue("hash", ContentHashV2);
            update.Parameters.AddWithValue("id", revision.RevisionId);
            var rejectedUpdate = await Record.ExceptionAsync(() => update.ExecuteNonQueryAsync());
            Assert.NotNull(rejectedUpdate);
            Assert.Contains("approved and immutable", rejectedUpdate!.Message, StringComparison.Ordinal);

            // Database-layer guard: raw DELETE is rejected.
            await using var delete = new NpgsqlCommand(
                "DELETE FROM patient.object_revisions WHERE revision_id = @id", connection);
            delete.Parameters.AddWithValue("id", revision.RevisionId);
            var rejectedDelete = await Record.ExceptionAsync(() => delete.ExecuteNonQueryAsync());
            Assert.NotNull(rejectedDelete);
            Assert.Contains("approved and immutable", rejectedDelete!.Message, StringComparison.Ordinal);

            // A draft row is still mutable by design (lifecycle transitions happen through updates).
            var draftRevision = await revisions.CreateDraftAsync(Author, structureSet, ContentHashV2, []);
            await using var draftUpdate = new NpgsqlCommand(
                "UPDATE patient.object_revisions SET approval_justification = 'annotation' WHERE revision_id = @id", connection);
            draftUpdate.Parameters.AddWithValue("id", draftRevision.RevisionId);
            await draftUpdate.ExecuteNonQueryAsync();
        }

        // The approved row survived every attack attempt unchanged.
        var snapshot = await revisions.GetRevisionAsync(revision.RevisionId);
        Assert.Equal(ClinicalRevisionStatus.Approved, snapshot.Status);
        Assert.Equal(ContentHashV1, snapshot.ContentHash);
    }

    [Fact]
    public async Task Provenance_is_append_only_and_covered_by_the_manifest_hash()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var provider = BuildProvider(database.ConnectionString);
        await ApplyMigrationsAsync(provider);
        var graph = provider.GetRequiredService<ClinicalGraphService>();
        var revisions = provider.GetRequiredService<ClinicalRevisionService>();

        var patient = (await provider.GetRequiredService<PatientIdentityService>()
            .RegisterPatientAsync(Author, "HOSP-A", "P1")).PatientId!.Value;
        var dose = (await graph.RegisterObjectAsync(Author, patient, ClinicalObjectKind.Dose, "Dose D1")).ObjectId;
        var revision = await revisions.CreateDraftAsync(
            Author, dose, ContentHashV1,
            [
                new RevisionProvenanceDraft(ClinicalProvenanceEntryType.Algorithm, ExternalReference: "engine-1.2.0"),
                new RevisionProvenanceDraft(ClinicalProvenanceEntryType.Artifact, ArtifactSha256: ContentHashV1),
            ]);

        var snapshot = await revisions.GetRevisionAsync(revision.RevisionId);
        Assert.Equal(2, snapshot.Provenance.Count);

        await using (var connection = new NpgsqlConnection(database.ConnectionString))
        {
            await connection.OpenAsync();
            await using var update = new NpgsqlCommand(
                "UPDATE patient.revision_provenance SET external_reference = 'rewritten' WHERE revision_id = @id", connection);
            update.Parameters.AddWithValue("id", revision.RevisionId);
            var rejectedUpdate = await Record.ExceptionAsync(() => update.ExecuteNonQueryAsync());
            Assert.NotNull(rejectedUpdate);
            Assert.Contains("append-only", rejectedUpdate!.Message, StringComparison.Ordinal);
        }

        var unchanged = await revisions.GetRevisionAsync(revision.RevisionId);
        Assert.Equal(snapshot.ProvenanceManifestHash, unchanged.ProvenanceManifestHash);
        Assert.Equal("engine-1.2.0", unchanged.Provenance[0].ExternalReference);
    }

    [Fact]
    public async Task Idempotency_keys_replay_the_same_revision()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var provider = BuildProvider(database.ConnectionString);
        await ApplyMigrationsAsync(provider);
        var graph = provider.GetRequiredService<ClinicalGraphService>();
        var revisions = provider.GetRequiredService<ClinicalRevisionService>();

        var patient = (await provider.GetRequiredService<PatientIdentityService>()
            .RegisterPatientAsync(Author, "HOSP-A", "P1")).PatientId!.Value;
        var plan = (await graph.RegisterObjectAsync(Author, patient, ClinicalObjectKind.Plan, "Plan P1")).ObjectId;

        var first = await revisions.CreateDraftAsync(Author, plan, ContentHashV1, [], idempotencyKey: "op-42");
        // A replay is only returned when the durable operation is the SAME create (same object,
        // same content) — the fingerprint rule (review fix F8).
        var replay = await revisions.CreateDraftAsync(Author, plan, ContentHashV1, [], idempotencyKey: "op-42");

        Assert.Equal(RevisionCreationOutcome.Created, first.Outcome);
        Assert.Equal(RevisionCreationOutcome.IdempotentReplay, replay.Outcome);
        Assert.Equal(first.RevisionId, replay.RevisionId);
        Assert.Equal(first.RevisionToken, replay.RevisionToken);
        Assert.Equal(1, replay.RevisionNo);

        // A reused key with different intent is an actionable conflict, never a silent replay.
        var reusedWithDifferentContent = await Record.ExceptionAsync(
            () => revisions.CreateDraftAsync(Author, plan, ContentHashV2, [], idempotencyKey: "op-42"));
        var fingerprintConflict = Assert.IsType<ClinicalConflictException>(reusedWithDifferentContent);
        Assert.Equal(RadPlanErrorCodes.Conflict, fingerprintConflict.ProblemCode);

        var reusedOnAnotherObject = await Record.ExceptionAsync(
            () => revisions.CreateDraftAsync(Author, patient, ContentHashV1, [], idempotencyKey: "op-42"));
        Assert.IsType<ClinicalConflictException>(reusedOnAnotherObject);

        var unknownObject = await Record.ExceptionAsync(
            () => revisions.CreateDraftAsync(Author, Guid.NewGuid(), ContentHashV1, []));
        Assert.IsType<ClinicalNotFoundException>(unknownObject);

        var malformedHash = await Record.ExceptionAsync(
            () => revisions.CreateDraftAsync(Author, plan, "not-a-hash", []));
        Assert.IsType<ArgumentException>(malformedHash);
    }

    [Fact]
    public async Task Legacy_revisions_cannot_be_approved_directly()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var provider = BuildProvider(database.ConnectionString);
        await ApplyMigrationsAsync(provider);
        var graph = provider.GetRequiredService<ClinicalGraphService>();
        var revisions = provider.GetRequiredService<ClinicalRevisionService>();

        var patient = (await provider.GetRequiredService<PatientIdentityService>()
            .RegisterPatientAsync(Author, "HOSP-A", "P1")).PatientId!.Value;
        var plan = (await graph.RegisterObjectAsync(Author, patient, ClinicalObjectKind.Plan, "Plan P1")).ObjectId;

        // No schema marker at all: historical by the fail-safe rule — approval is refused.
        var unmarked = await revisions.CreateDraftAsync(Author, plan, ContentHashV1, []);
        var unmarkedRefusal = await Record.ExceptionAsync(
            () => revisions.ApproveAsync(Approver, unmarked.RevisionId, "should be refused"));
        var unmarkedConflict = Assert.IsType<ClinicalConflictException>(unmarkedRefusal);
        Assert.Equal(RadPlanErrorCodes.LegacyRevisionReadOnly, unmarkedConflict.ProblemCode);

        // An outdated marker is equally legacy: migrate first, never approve in place.
        var outdated = await revisions.CreateDraftAsync(
            Author, plan, ContentHashV2,
            [new RevisionProvenanceDraft(ClinicalProvenanceEntryType.SchemaVersion, ExternalReference: "1.0.0")]);
        var outdatedRefusal = await Record.ExceptionAsync(
            () => revisions.ApproveAsync(Approver, outdated.RevisionId, "should also be refused"));
        var outdatedConflict = Assert.IsType<ClinicalConflictException>(outdatedRefusal);
        Assert.Equal(RadPlanErrorCodes.LegacyRevisionReadOnly, outdatedConflict.ProblemCode);

        // With the current marker the same-shape draft approves (control case).
        var current = await revisions.CreateDraftAsync(
            Author, plan, ContentHashV1, [ClinicalTestSupport.SchemaMarker()]);
        var approved = await revisions.ApproveAsync(Approver, current.RevisionId, "current schema");
        Assert.Equal(ClinicalRevisionStatus.Approved, approved.Status);
    }

    [Fact]
    public async Task Revision_numbers_are_assigned_per_object_monotonically()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var provider = BuildProvider(database.ConnectionString);
        await ApplyMigrationsAsync(provider);
        var graph = provider.GetRequiredService<ClinicalGraphService>();
        var revisions = provider.GetRequiredService<ClinicalRevisionService>();

        var patient = (await provider.GetRequiredService<PatientIdentityService>()
            .RegisterPatientAsync(Author, "HOSP-A", "P1")).PatientId!.Value;
        var planA = (await graph.RegisterObjectAsync(Author, patient, ClinicalObjectKind.Plan, "Plan A")).ObjectId;
        var planB = (await graph.RegisterObjectAsync(Author, patient, ClinicalObjectKind.Plan, "Plan B")).ObjectId;

        var a1 = await revisions.CreateDraftAsync(Author, planA, ContentHashV1, []);
        var b1 = await revisions.CreateDraftAsync(Author, planB, ContentHashV1, []);
        var a2 = await revisions.CreateDraftAsync(Author, planA, ContentHashV2, []);

        Assert.Equal(1, a1.RevisionNo);
        Assert.Equal(1, b1.RevisionNo);
        Assert.Equal(2, a2.RevisionNo);

        var history = await revisions.ListRevisionsAsync(planA);
        Assert.Equal([2, 1], history.Select(row => row.RevisionNo).ToArray());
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
