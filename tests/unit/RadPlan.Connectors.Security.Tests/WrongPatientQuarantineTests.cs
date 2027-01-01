namespace RadPlan.Connectors.Security.Tests;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using RadPlan.Persistence;
using RadPlan.Persistence.Clinical;
using Xunit;

/// <summary>
/// Wrong-patient containment for the staged import pipeline (TPS-FR-145 negative paths, T2.3.5
/// entry review D6): payloads claiming a conflicting identity or carrying colliding content are
/// quarantined and the batch refuses to publish — the canonical graph is never silently mutated by
/// hostile or mis-attributed data. PostgreSQL required; skips without <c>RADPLAN_TEST_POSTGRES</c>.
/// </summary>
public sealed class WrongPatientQuarantineTests
{
    private static readonly ClinicalActor Actor = new("security@example.org", justification: "wrong-patient containment test");

    private static StagedInstanceDraft Draft(
        string sopUid,
        string checksum,
        string patientIdentifier = "PID-A",
        string patientIssuer = "ISSUER-1",
        string patientName = "A^Patient") => new(
        SourceLocation: null,
        StudyInstanceUid: "1.2.826.0.1.3680043.8.498.11",
        SeriesInstanceUid: "1.2.826.0.1.3680043.8.498.12",
        SopInstanceUid: sopUid,
        SopClassUid: "1.2.840.10008.5.1.4.1.1.2",
        Modality: "CT",
        TransferSyntaxUid: "1.2.840.10008.1.2.1",
        FrameOfReferenceUid: "1.2.826.0.1.3680043.8.498.13",
        PatientIdentifier: patientIdentifier,
        PatientIdentifierIssuer: patientIssuer,
        PatientName: patientName,
        PatientBirthDate: "19700101",
        PatientSex: "M",
        InstanceNumber: "1",
        ReferencedSopInstanceUids: [],
        ByteLength: 128,
        ChecksumSha256: checksum,
        ParseDiagnostics: []);

    [Fact]
    public async Task A_wrong_patient_retransmission_of_the_same_sop_uid_is_flagged_and_refused_publish()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var provider = BuildProvider(database.ConnectionString);
        await ApplyMigrationsAsync(provider);
        var staging = provider.GetRequiredService<ImportStagingService>();
        var publisher = provider.GetRequiredService<ImportPublishService>();
        var contextFactory = provider.GetRequiredService<IDbContextFactory<RadPlanDbContext>>();

        // Patient A's CT instance staged under SOP UID X, then a WRONG-patient retransmission of
        // the same SOP UID with different content and a different claimed identity in the same
        // batch. The original is never overwritten; the colliding row is flagged conflicting.
        var batch = await staging.StageAsync(Actor, "custom-api", "rhis-site", [
            Draft("1.2.826.0.1.3680043.8.498.21", "aa" + new string('0', 62)),
            Draft(
                "1.2.826.0.1.3680043.8.498.21",
                "bb" + new string('1', 62),
                patientIdentifier: "PID-B",
                patientIssuer: "ISSUER-2",
                patientName: "B^Patient"),
        ]);
        Assert.Equal(1, batch.Collisions);

        await staging.ResolveAsync(Actor, batch.BatchId);
        var publish = await publisher.PublishAsync(Actor, batch.BatchId, instanceIds: null, idempotencyKey: "publish-1");

        // Red line: flagged content is non-releasable and nothing is published.
        Assert.False(publish.Published);
        Assert.NotEmpty(publish.Refusals);
        Assert.Contains(publish.Refusals, refusal => refusal.ObjectState == StagedObjectState.Conflicting);

        // Containment: the wrong identity never reached the canonical graph.
        await using var verify = await contextFactory.CreateDbContextAsync();
        Assert.False(await verify.PatientIdentifiers.AnyAsync(row =>
            row.Identifier == "PID-B" && row.Issuer == "ISSUER-2"));
        Assert.False(await verify.Patients.AnyAsync(row => row.DisplayLabel == "B^Patient"));
    }

    [Fact]
    public async Task An_ambiguous_identity_is_quarantined_and_never_merged_or_published()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var provider = BuildProvider(database.ConnectionString);
        await ApplyMigrationsAsync(provider);
        var identity = provider.GetRequiredService<PatientIdentityService>();
        var staging = provider.GetRequiredService<ImportStagingService>();
        var publisher = provider.GetRequiredService<ImportPublishService>();

        // Register one canonical patient, then attach the SAME identifier to a second one —
        // an operator data-entry fault that the identity layer must record as a conflict.
        var patientA = await identity.RegisterPatientAsync(Actor, "ISSUER-1", "PID-AMBIGUOUS");
        Assert.NotNull(patientA.PatientId);
        var patientB = await identity.RegisterPatientAsync(Actor, "ISSUER-1", "PID-OTHER");
        Assert.NotNull(patientB.PatientId);
        var attachment = await identity.AttachIdentifierAsync(Actor, patientB.PatientId!.Value, "ISSUER-1", "PID-AMBIGUOUS");
        Assert.Equal(IdentifierAttachmentOutcome.ConflictRecorded, attachment.Outcome);

        // A staged object claims the now-ambiguous identity: quarantined, never merged.
        var batch = await staging.StageAsync(Actor, "custom-api", "rhis-site", [
            Draft("1.2.826.0.1.3680043.8.498.31", "cc" + new string('2', 62), patientIdentifier: "PID-AMBIGUOUS"),
        ]);
        await staging.ResolveAsync(Actor, batch.BatchId);

        var view = await staging.GetBatchAsync(batch.BatchId);
        Assert.Contains(view.Instances, instance =>
            instance.ObjectState == StagedObjectState.Quarantined
            && instance.Diagnostics.Any(d => d.Code == "import.identity_ambiguous"));

        var publish = await publisher.PublishAsync(Actor, batch.BatchId, instanceIds: null, idempotencyKey: "publish-2");
        Assert.False(publish.Published);
        Assert.NotEmpty(publish.Refusals);
        Assert.All(publish.Refusals, refusal =>
            Assert.Equal(StagedObjectState.Quarantined, refusal.ObjectState));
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
