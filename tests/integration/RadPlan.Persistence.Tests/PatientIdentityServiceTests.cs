using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using RadPlan.Persistence.Clinical;
using Xunit;

namespace RadPlan.Persistence.Tests;

/// <summary>
/// PostgreSQL integration tests for patient identity reconciliation (T2.1.1): the no-silent-merge
/// red line, conflict resolution, merge behaviour and error paths against the real schema.
/// Skips when <c>RADPLAN_TEST_POSTGRES</c> is not configured (CI always sets it).
/// </summary>
public sealed class PatientIdentityServiceTests
{
    private static readonly ClinicalActor Actor = new("tester@example.org", justification: "test");

    private const string StudyUid = "1.2.826.0.1.3680043.8.498.1";
    private const string SeriesUid = "1.2.826.0.1.3680043.8.498.2";

    [Fact]
    public async Task Register_patient_is_idempotent_and_ambiguous_conflicts_refuse_creation()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var provider = BuildProvider(database.ConnectionString);
        await ApplyMigrationsAsync(provider);
        var service = provider.GetRequiredService<PatientIdentityService>();

        var created = await service.RegisterPatientAsync(Actor, "HOSP-A", "P1");
        var existing = await service.RegisterPatientAsync(Actor, "HOSP-A", "P1");

        Assert.Equal(PatientRegistrationOutcome.Created, created.Outcome);
        Assert.Equal(PatientRegistrationOutcome.Existing, existing.Outcome);
        Assert.Equal(created.PatientId, existing.PatientId);

        // An identifier bound to a second patient produces an explicit conflict; nothing merges.
        var other = await service.RegisterPatientAsync(Actor, "HOSP-B", "P2");
        var clash = await service.AttachIdentifierAsync(Actor, other.PatientId!.Value, "HOSP-A", "P1", "imported from PACS-B");

        Assert.Equal(IdentifierAttachmentOutcome.ConflictRecorded, clash.Outcome);
        Assert.NotNull(clash.ConflictId);
        Assert.All(clash.Diagnostics, diagnostic => Assert.NotEmpty(diagnostic.Message));

        // While the conflict is open, both registration and lookup report ambiguous and mutate nothing.
        var ambiguousRegistration = await service.RegisterPatientAsync(Actor, "HOSP-A", "P1");
        Assert.Equal(PatientRegistrationOutcome.Ambiguous, ambiguousRegistration.Outcome);

        var lookup = await service.ResolveIdentityAsync("HOSP-A", "P1");
        Assert.Equal(IdentityLookupOutcome.Ambiguous, lookup.Outcome);
        Assert.Equal(clash.ConflictId, lookup.ConflictId);
    }

    [Fact]
    public async Task Keep_separate_resolution_leaves_both_patients_active_and_binding_unchanged()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var provider = BuildProvider(database.ConnectionString);
        await ApplyMigrationsAsync(provider);
        var service = provider.GetRequiredService<PatientIdentityService>();

        var first = await service.RegisterPatientAsync(Actor, "HOSP-A", "DUP");
        var second = await service.RegisterPatientAsync(Actor, "HOSP-B", "OTHER");
        var clash = await service.AttachIdentifierAsync(Actor, second.PatientId!.Value, "HOSP-A", "DUP");

        var resolved = await service.ResolveConflictAsync(
            Actor, clash.ConflictId!.Value, IdentityConflictResolution.KeepSeparate, note: "confirmed different persons");

        Assert.Equal(IdentityConflictStatus.KeptSeparate, resolved.Status);
        Assert.Equal(IdentityLookupOutcome.Matched, (await service.ResolveIdentityAsync("HOSP-A", "DUP")).Outcome);

        // A conflict is resolved exactly once.
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.ResolveConflictAsync(Actor, clash.ConflictId!.Value, IdentityConflictResolution.KeepSeparate));
    }

    [Fact]
    public async Task Merge_resolution_repoints_identifiers_and_courses_and_closes_the_conflict()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var provider = BuildProvider(database.ConnectionString);
        await ApplyMigrationsAsync(provider);
        var service = provider.GetRequiredService<PatientIdentityService>();

        var survivor = await service.RegisterPatientAsync(Actor, "HOSP-A", "KEEP");
        var loser = await service.RegisterPatientAsync(Actor, "HOSP-B", "DROP");
        await service.RegisterCourseAsync(Actor, loser.PatientId!.Value, "C1");
        await service.RegisterCourseAsync(Actor, survivor.PatientId!.Value, "C1");
        var clash = await service.AttachIdentifierAsync(Actor, loser.PatientId.Value, "HOSP-A", "KEEP", "duplicate identity");

        var resolved = await service.ResolveConflictAsync(
            Actor, clash.ConflictId!.Value, IdentityConflictResolution.Merge, survivor.PatientId, "confirmed same person");

        Assert.Equal(IdentityConflictStatus.Merged, resolved.Status);
        Assert.NotNull(resolved.Merge);
        Assert.Equal(1, resolved.Merge.RepointedIdentifiers);

        var lookup = await service.ResolveIdentityAsync("HOSP-B", "DROP");
        Assert.Equal(IdentityLookupOutcome.Matched, lookup.Outcome);
        Assert.Equal(survivor.PatientId, lookup.PatientId);
        Assert.Contains(resolved.Merge.Diagnostics, diagnostic => diagnostic.Code == "patient_identity.duplicate_course_dropped");
    }

    [Fact]
    public async Task Merge_rejects_invalid_targets_and_inactive_patients_with_actionable_errors()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var provider = BuildProvider(database.ConnectionString);
        await ApplyMigrationsAsync(provider);
        var service = provider.GetRequiredService<PatientIdentityService>();

        var patient = await service.RegisterPatientAsync(Actor, "HOSP-A", "P1");

        var sameId = await Record.ExceptionAsync(() => service.MergePatientsAsync(Actor, patient.PatientId!.Value, patient.PatientId!.Value));
        Assert.IsType<InvalidOperationException>(sameId);
        Assert.Contains("into itself", ((InvalidOperationException)sameId).Message, StringComparison.Ordinal);

        var missing = await Record.ExceptionAsync(() => service.MergePatientsAsync(Actor, patient.PatientId!.Value, Guid.NewGuid()));
        Assert.IsType<InvalidOperationException>(missing);

        // Merge into a patient, then merging the (now merged) patient away again is refused.
        var second = await service.RegisterPatientAsync(Actor, "HOSP-B", "P2");
        await service.MergePatientsAsync(Actor, second.PatientId!.Value, patient.PatientId!.Value);
        var inactive = await Record.ExceptionAsync(() => service.MergePatientsAsync(Actor, second.PatientId.Value, patient.PatientId!.Value));
        Assert.IsType<InvalidOperationException>(inactive);
        Assert.Contains("not active", ((InvalidOperationException)inactive).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Courses_are_unique_per_patient_and_refused_on_merged_patients()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var provider = BuildProvider(database.ConnectionString);
        await ApplyMigrationsAsync(provider);
        var service = provider.GetRequiredService<PatientIdentityService>();

        var patient = await service.RegisterPatientAsync(Actor, "HOSP-A", "P1");
        await service.RegisterCourseAsync(Actor, patient.PatientId!.Value, "C1");

        var duplicate = await Record.ExceptionAsync(() => service.RegisterCourseAsync(Actor, patient.PatientId!.Value, "C1"));
        Assert.IsType<InvalidOperationException>(duplicate);
        Assert.Contains("unique", ((InvalidOperationException)duplicate).Message, StringComparison.Ordinal);

        var target = await service.RegisterPatientAsync(Actor, "HOSP-B", "P2");
        await service.MergePatientsAsync(Actor, patient.PatientId.Value, target.PatientId!.Value);
        var merged = await Record.ExceptionAsync(() => service.RegisterCourseAsync(Actor, patient.PatientId!.Value, "C2"));
        Assert.IsType<InvalidOperationException>(merged);
        Assert.Contains("not active", ((InvalidOperationException)merged).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Study_and_series_registration_is_idempotent_and_validates_references()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var provider = BuildProvider(database.ConnectionString);
        await ApplyMigrationsAsync(provider);
        var service = provider.GetRequiredService<PatientIdentityService>();

        var patient = await service.RegisterPatientAsync(Actor, "HOSP-A", "P1");
        var created = await service.CreateStudyAsync(Actor, patient.PatientId!.Value, StudyUid, studyDate: DateTimeOffset.UtcNow, description: "CT chest");
        var existing = await service.CreateStudyAsync(Actor, patient.PatientId!.Value, StudyUid);

        Assert.Equal(StudyRegistrationOutcome.Created, created.Outcome);
        Assert.Equal(StudyRegistrationOutcome.Existing, existing.Outcome);
        Assert.Equal(created.StudyId, existing.StudyId);

        var series = await service.CreateSeriesAsync(Actor, created.StudyId, SeriesUid, "CT", frameOfReferenceUid: "1.2.826.0.1.3680043.8.498.3");
        Assert.Equal(SeriesRegistrationOutcome.Created, series.Outcome);
        var existingSeries = await service.CreateSeriesAsync(Actor, created.StudyId, SeriesUid, "CT");
        Assert.Equal(SeriesRegistrationOutcome.Existing, existingSeries.Outcome);
        Assert.Equal(series.SeriesId, existingSeries.SeriesId);

        var missingStudy = await Record.ExceptionAsync(() => service.CreateSeriesAsync(Actor, Guid.NewGuid(), SeriesUid + ".9", "CT"));
        Assert.IsType<InvalidOperationException>(missingStudy);
        Assert.Contains("does not exist", ((InvalidOperationException)missingStudy).Message, StringComparison.Ordinal);

        var badUid = await Record.ExceptionAsync(() => service.CreateStudyAsync(Actor, patient.PatientId!.Value, "not-a-uid"));
        Assert.IsType<ArgumentException>(badUid);

        var unknownPatient = await Record.ExceptionAsync(() => service.CreateStudyAsync(Actor, Guid.NewGuid(), StudyUid + ".9"));
        Assert.IsType<InvalidOperationException>(unknownPatient);
        Assert.Contains("does not exist", ((InvalidOperationException)unknownPatient).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Rollback_to_previous_migration_removes_identity_tables()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var provider = BuildProvider(database.ConnectionString);
        var schemaService = provider.GetRequiredService<DatabaseSchemaService>();
        await schemaService.ApplyMigrationsAsync();

        Assert.True(await TableExistsAsync(database.ConnectionString, "patient", "patients"));
        Assert.True(await TableExistsAsync(database.ConnectionString, "imaging", "studies"));

        await schemaService.RollbackToAsync("20261231061118_AddAuditEvents");

        Assert.False(await TableExistsAsync(database.ConnectionString, "patient", "patients"));
        Assert.False(await TableExistsAsync(database.ConnectionString, "imaging", "studies"));
        Assert.Equal("1.4.0", (await schemaService.GetStatusAsync()).CurrentVersion);

        var reapplied = await schemaService.ApplyMigrationsAsync();
        Assert.True(reapplied.Compatible, reapplied.Detail);
        Assert.Equal(SchemaCatalog.CurrentVersion, reapplied.CurrentVersion);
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

    private static async Task<bool> TableExistsAsync(string connectionString, string schema, string tableName)
    {
        await using var connection = new Npgsql.NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new Npgsql.NpgsqlCommand(
            "SELECT count(*) FROM information_schema.tables WHERE table_schema = @schema AND table_name = @name",
            connection);
        command.Parameters.AddWithValue("schema", schema);
        command.Parameters.AddWithValue("name", tableName);
        return (long)(await command.ExecuteScalarAsync())! > 0;
    }
}
