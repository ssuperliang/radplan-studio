using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using RadPlan.Persistence.Clinical;
using Xunit;

namespace RadPlan.Persistence.Tests;

/// <summary>
/// PostgreSQL integration tests for the typed object/reference graph (T2.1.2): the
/// multi-series/multi-RTSS/multi-plan representation red line, closed-matrix enforcement and
/// explicit validation states against the real schema. Skips when <c>RADPLAN_TEST_POSTGRES</c>
/// is not configured (CI always sets it).
/// </summary>
public sealed class ClinicalGraphServiceTests
{
    private static readonly ClinicalActor Actor = new("tester@example.org", justification: "test");

    [Fact]
    public async Task Multiple_series_rtss_and_plans_are_represented_as_a_typed_graph()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var provider = BuildProvider(database.ConnectionString);
        await ApplyMigrationsAsync(provider);
        var identity = provider.GetRequiredService<PatientIdentityService>();
        var graph = provider.GetRequiredService<ClinicalGraphService>();

        var patient = await identity.RegisterPatientAsync(Actor, "HOSP-A", "P1");

        // Architecture §5.4 scenario 1: two CT series, one MR series, two RTSS and two plans.
        var ctSeriesA = (await graph.RegisterObjectAsync(Actor, patient.PatientId!.Value, ClinicalObjectKind.ImageSeries, "CT A", "1.2.826.0.1.3680043.10.1")).ObjectId;
        var ctSeriesB = (await graph.RegisterObjectAsync(Actor, patient.PatientId!.Value, ClinicalObjectKind.ImageSeries, "CT B", "1.2.826.0.1.3680043.10.2")).ObjectId;
        var mrSeries = (await graph.RegisterObjectAsync(Actor, patient.PatientId!.Value, ClinicalObjectKind.ImageSeries, "MR", "1.2.826.0.1.3680043.10.3")).ObjectId;
        var rtssA = (await graph.RegisterObjectAsync(Actor, patient.PatientId!.Value, ClinicalObjectKind.StructureSet, "RTSS A", "1.2.826.0.1.3680043.11.1")).ObjectId;
        var rtssB = (await graph.RegisterObjectAsync(Actor, patient.PatientId!.Value, ClinicalObjectKind.StructureSet, "RTSS B", "1.2.826.0.1.3680043.11.2")).ObjectId;
        var planP1 = (await graph.RegisterObjectAsync(Actor, patient.PatientId!.Value, ClinicalObjectKind.Plan, "Plan P1")).ObjectId;
        var planP2 = (await graph.RegisterObjectAsync(Actor, patient.PatientId!.Value, ClinicalObjectKind.Plan, "Plan P2")).ObjectId;
        var doseD1 = (await graph.RegisterObjectAsync(Actor, patient.PatientId!.Value, ClinicalObjectKind.Dose, "Dose D1")).ObjectId;
        var registration = (await graph.RegisterObjectAsync(Actor, patient.PatientId!.Value, ClinicalObjectKind.Registration, "CT A <-> MR")).ObjectId;
        var machine = (await graph.RegisterObjectAsync(Actor, patient.PatientId!.Value, ClinicalObjectKind.MachineModel, "LINAC-1")).ObjectId;

        await graph.AddReferenceAsync(Actor, rtssA, ctSeriesA, ClinicalReferenceType.ContourReferencesImageSeries);
        await graph.AddReferenceAsync(Actor, rtssA, ctSeriesB, ClinicalReferenceType.ContourReferencesImageSeries);
        await graph.AddReferenceAsync(Actor, rtssB, ctSeriesA, ClinicalReferenceType.ContourReferencesImageSeries);
        await graph.AddReferenceAsync(Actor, rtssB, mrSeries, ClinicalReferenceType.ContourReferencesImageSeries);
        var planUsesA = (await graph.AddReferenceAsync(Actor, planP1, rtssA, ClinicalReferenceType.PlanUsesStructureSet)).ReferenceId;
        await graph.AddReferenceAsync(Actor, planP2, rtssB, ClinicalReferenceType.PlanUsesStructureSet);
        await graph.AddReferenceAsync(Actor, doseD1, planP1, ClinicalReferenceType.DoseForPlan);
        await graph.AddReferenceAsync(Actor, registration, ctSeriesA, ClinicalReferenceType.RegistrationLinksSeries, ClinicalReferenceRole.Source);
        await graph.AddReferenceAsync(Actor, registration, mrSeries, ClinicalReferenceType.RegistrationLinksSeries, ClinicalReferenceRole.Target);
        await graph.AddReferenceAsync(Actor, planP1, machine, ClinicalReferenceType.MachineModelUsedByPlan);

        var projection = await graph.BuildPatientGraphAsync(patient.PatientId!.Value);

        Assert.Equal(10, projection.Objects.Count);
        Assert.Equal(10, projection.References.Count);
        // Both RTSS overlay the same CT series (§5.4 scenario 3) and plan/dose comparisons cross versions.
        Assert.Contains(projection.References, edge => edge.SourceObjectId == rtssA && edge.TargetObjectId == ctSeriesA);
        Assert.Contains(projection.References, edge => edge.SourceObjectId == rtssB && edge.TargetObjectId == ctSeriesA);

        // Explicit validation states: unresolved until checked, then recorded, never dropped.
        var listed = await graph.ListReferencesAsync(rtssA);
        Assert.All(listed, edge => Assert.Equal(ClinicalReferenceValidationState.Unresolved, edge.ValidationState));
        var validated = await graph.ValidateReferenceAsync(Actor, planUsesA, ClinicalReferenceValidationState.Validated);
        Assert.Equal(ClinicalReferenceValidationState.Validated, validated.ValidationState);

        // Object registration is idempotent per (kind, DICOM UID).
        var again = await graph.RegisterObjectAsync(Actor, patient.PatientId!.Value, ClinicalObjectKind.ImageSeries, "CT A again", "1.2.826.0.1.3680043.10.1");
        Assert.Equal(ObjectRegistrationOutcome.Existing, again.Outcome);
        Assert.Equal(ctSeriesA, again.ObjectId);
    }

    [Fact]
    public async Task Incompatible_reference_triples_are_rejected_with_actionable_errors()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var provider = BuildProvider(database.ConnectionString);
        await ApplyMigrationsAsync(provider);
        var graph = provider.GetRequiredService<ClinicalGraphService>();

        var patient = (await provider.GetRequiredService<PatientIdentityService>().RegisterPatientAsync(Actor, "HOSP-A", "P1")).PatientId!.Value;
        var series = (await graph.RegisterObjectAsync(Actor, patient, ClinicalObjectKind.ImageSeries, "CT")).ObjectId;
        var plan = (await graph.RegisterObjectAsync(Actor, patient, ClinicalObjectKind.Plan, "Plan P1")).ObjectId;

        var exception = await Record.ExceptionAsync(
            () => graph.AddReferenceAsync(Actor, series, plan, ClinicalReferenceType.ContourReferencesImageSeries));

        Assert.IsType<InvalidOperationException>(exception);
        Assert.Contains("closed", ((InvalidOperationException)exception).Message, StringComparison.Ordinal);

        var missing = await Record.ExceptionAsync(() => graph.AddReferenceAsync(Actor, Guid.NewGuid(), plan, ClinicalReferenceType.PlanUsesStructureSet));
        Assert.IsType<InvalidOperationException>(missing);
        Assert.Contains("does not exist", ((InvalidOperationException)missing).Message, StringComparison.Ordinal);

        var self = await Record.ExceptionAsync(() => graph.AddReferenceAsync(Actor, plan, plan, ClinicalReferenceType.PlanUsesStructureSet));
        Assert.IsType<InvalidOperationException>(self);
    }

    [Fact]
    public async Task Objects_require_an_active_patient_and_existing_course()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var provider = BuildProvider(database.ConnectionString);
        await ApplyMigrationsAsync(provider);
        var identity = provider.GetRequiredService<PatientIdentityService>();
        var graph = provider.GetRequiredService<ClinicalGraphService>();

        var unknownPatient = await Record.ExceptionAsync(
            () => graph.RegisterObjectAsync(Actor, Guid.NewGuid(), ClinicalObjectKind.Plan, "Plan"));
        Assert.IsType<InvalidOperationException>(unknownPatient);

        var patient = await identity.RegisterPatientAsync(Actor, "HOSP-A", "P1");
        var target = await identity.RegisterPatientAsync(Actor, "HOSP-B", "P2");
        await identity.MergePatientsAsync(Actor, patient.PatientId!.Value, target.PatientId!.Value);

        var mergedPatient = await Record.ExceptionAsync(
            () => graph.RegisterObjectAsync(Actor, patient.PatientId!.Value, ClinicalObjectKind.Plan, "Plan"));
        Assert.IsType<InvalidOperationException>(mergedPatient);
        Assert.Contains("not active", ((InvalidOperationException)mergedPatient).Message, StringComparison.Ordinal);

        var missingCourse = await Record.ExceptionAsync(
            () => graph.RegisterObjectAsync(Actor, target.PatientId!.Value, ClinicalObjectKind.Plan, "Plan", courseId: Guid.NewGuid()));
        Assert.IsType<InvalidOperationException>(missingCourse);
    }

    [Fact]
    public async Task Invalid_references_are_recorded_not_dropped()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var provider = BuildProvider(database.ConnectionString);
        await ApplyMigrationsAsync(provider);
        var graph = provider.GetRequiredService<ClinicalGraphService>();

        var patient = (await provider.GetRequiredService<PatientIdentityService>().RegisterPatientAsync(Actor, "HOSP-A", "P1")).PatientId!.Value;
        var rtss = (await graph.RegisterObjectAsync(Actor, patient, ClinicalObjectKind.StructureSet, "RTSS A")).ObjectId;
        var series = (await graph.RegisterObjectAsync(Actor, patient, ClinicalObjectKind.ImageSeries, "CT")).ObjectId;
        var reference = (await graph.AddReferenceAsync(Actor, rtss, series, ClinicalReferenceType.ContourReferencesImageSeries)).ReferenceId;

        var invalidated = await graph.ValidateReferenceAsync(Actor, reference, ClinicalReferenceValidationState.Invalid);

        Assert.Equal(ClinicalReferenceValidationState.Invalid, invalidated.ValidationState);
        var listed = await graph.ListReferencesAsync(rtss);
        Assert.Contains(listed, edge => edge.ReferenceId == reference && edge.ValidationState == ClinicalReferenceValidationState.Invalid);

        var undecided = await Record.ExceptionAsync(() => graph.ValidateReferenceAsync(Actor, reference, ClinicalReferenceValidationState.Unresolved));
        Assert.IsType<InvalidOperationException>(undecided);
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
