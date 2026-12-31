using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using RadPlan.Contracts.Errors;
using RadPlan.Persistence;
using RadPlan.Persistence.Clinical;
using Xunit;

namespace RadPlan.Persistence.Tests;

/// <summary>
/// PostgreSQL integration tests for the PR #139 pre-merge review fixes that live below the API
/// layer: structured-log PHI redaction guard (F1), single-transaction approval (F2), the
/// patient-merge anchor guard (F5) and the unsupported-feature trust boundary (F6). Skips when
/// <c>RADPLAN_TEST_POSTGRES</c> is not configured (CI always sets it).
/// </summary>
public sealed class ClinicalReviewFixTests
{
    private static readonly ClinicalActor Author = new("author@example.org", justification: "authoring");
    private static readonly ClinicalActor Approver = new("physician@example.org", justification: "clinical approval");

    private const string ContentHashV1 = "1111111111111111111111111111111111111111111111111111111111111111";
    private const string ContentHashV2 = "2222222222222222222222222222222222222222222222222222222222222222";

    [Fact]
    public void Clinical_structured_logs_never_name_phi_fields()
    {
        var clinicalRoot = FindClinicalSourceRoot();

        // Guard test (review fix F1): log message templates inside the clinical persistence layer
        // must identify entities by opaque ids only. Any placeholder carrying direct identifiers
        // (issuer, identifier values, DICOM UIDs, human labels) leaks PHI into logs.
        var forbiddenPlaceholders = new[]
        {
            "{Issuer", "{Identifier", "{PatientIdentifier",
            "{StudyInstanceUid", "{SeriesInstanceUid", "{SopInstanceUid", "{DicomUid",
            "{Label", "{CourseLabel", "{StudyDescription", "{PatientName",
        };

        var violations = new List<string>();
        foreach (var file in Directory.EnumerateFiles(clinicalRoot, "*.cs", SearchOption.AllDirectories))
        {
            var lines = File.ReadAllLines(file).ToList();
            for (var index = 0; index < lines.Count; index++)
            {
                if (!lines[index].Contains("_logger.Log", StringComparison.Ordinal))
                {
                    continue;
                }

                // Capture the full statement: templates may sit on continuation lines.
                var statement = new List<string>();
                var depth = 0;
                var cursor = index;
                do
                {
                    statement.Add(lines[cursor]);
                    depth += lines[cursor].Count(character => character == '(') - lines[cursor].Count(character => character == ')');
                    cursor++;
                }
                while (cursor < lines.Count && depth > 0);

                var template = string.Join('\n', statement);
                foreach (var placeholder in forbiddenPlaceholders)
                {
                    if (template.Contains(placeholder, StringComparison.Ordinal))
                    {
                        violations.Add($"{Path.GetRelativePath(clinicalRoot, file)}:{index + 1} contains PHI placeholder {placeholder}");
                    }
                }
            }
        }

        Assert.True(
            violations.Count == 0,
            "Clinical log statements must never name PHI fields (only opaque ids):\n" + string.Join('\n', violations));
    }

    [Fact]
    public async Task Approval_on_a_caller_context_is_transactional_and_rolls_back_with_the_caller()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var provider = BuildProvider(database.ConnectionString);
        await ApplyMigrationsAsync(provider);
        var graph = provider.GetRequiredService<ClinicalGraphService>();
        var revisions = provider.GetRequiredService<ClinicalRevisionService>();

        var patient = (await provider.GetRequiredService<PatientIdentityService>()
            .RegisterPatientAsync(Author, "HOSP-A", "P1")).PatientId!.Value;
        var plan = (await graph.RegisterObjectAsync(Author, patient, ClinicalObjectKind.Plan, "Atomic plan")).ObjectId;
        var draft = await revisions.CreateDraftAsync(
            Author, plan, ContentHashV1,
            [new RevisionProvenanceDraft(ClinicalProvenanceEntryType.Artifact, ArtifactSha256: ContentHashV1), ClinicalTestSupport.SchemaMarker()]);

        // Review fix F2: approval runs on the CALLER's context inside the caller's transaction —
        // no internal commit — so downstream invalidation and audit can share the fate.
        var factory = provider.GetRequiredService<IDbContextFactory<RadPlanDbContext>>();
        await using var context = await factory.CreateDbContextAsync();
        await using var transaction = await context.Database.BeginTransactionAsync();
        await revisions.ApproveAsync(Approver, draft.RevisionId, "atomic approval", context);

        var visibleInsideTransaction = await context.ClinicalRevisions
            .AsNoTracking()
            .SingleAsync(row => row.RevisionId == draft.RevisionId);
        Assert.Equal(ClinicalRevisionStatus.Approved, visibleInsideTransaction.Status);

        // The caller rolls back (e.g. the audit append or invalidation failed): approval rolls
        // back with it — no half-committed clinical state.
        await transaction.RollbackAsync();

        await using var freshContext = await factory.CreateDbContextAsync();
        var persisted = await freshContext.ClinicalRevisions
            .AsNoTracking()
            .SingleAsync(row => row.RevisionId == draft.RevisionId);
        Assert.Equal(ClinicalRevisionStatus.Draft, persisted.Status);
    }

    [Fact]
    public async Task Patient_merge_refuses_patients_that_anchor_clinical_objects()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var provider = BuildProvider(database.ConnectionString);
        await ApplyMigrationsAsync(provider);
        var identity = provider.GetRequiredService<PatientIdentityService>();
        var graph = provider.GetRequiredService<ClinicalGraphService>();

        var source = (await identity.RegisterPatientAsync(Author, "HOSP-A", "P1")).PatientId!.Value;
        var target = (await identity.RegisterPatientAsync(Author, "HOSP-B", "P2")).PatientId!.Value;
        await graph.RegisterObjectAsync(Author, source, ClinicalObjectKind.Plan, "Anchored plan");

        // Review fix F5 (fail closed): merging would orphan the anchored plan onto an inactive
        // patient — the merge is refused instead of silently repointing clinical meaning.
        var refused = await Record.ExceptionAsync(() => identity.MergePatientsAsync(Author, source, target));
        var conflict = Assert.IsType<ClinicalConflictException>(refused);
        Assert.Equal(RadPlanErrorCodes.Conflict, conflict.ProblemCode);
        Assert.Contains("anchors clinical objects", conflict.Message, StringComparison.Ordinal);

        // The refusal is symmetric: an anchored TARGET is equally protected.
        var survivor = (await identity.RegisterPatientAsync(Author, "HOSP-C", "P3")).PatientId!.Value;
        await graph.RegisterObjectAsync(Author, survivor, ClinicalObjectKind.StructureSet, "Survivor RTSS");
        var refusedTarget = await Record.ExceptionAsync(() => identity.MergePatientsAsync(Author, target, survivor));
        Assert.IsType<ClinicalConflictException>(refusedTarget);

        // Two anchor-free identity shells still merge (the actual duplicate-record use case).
        var shellA = (await identity.RegisterPatientAsync(Author, "HOSP-A", "DUPLICATE-1")).PatientId!.Value;
        var shellB = (await identity.RegisterPatientAsync(Author, "HOSP-A", "DUPLICATE-2")).PatientId!.Value;
        await identity.MergePatientsAsync(Author, shellA, shellB);
    }

    [Fact]
    public async Task Series_registration_refuses_merged_patients_transitively()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var provider = BuildProvider(database.ConnectionString);
        await ApplyMigrationsAsync(provider);
        var identity = provider.GetRequiredService<PatientIdentityService>();

        var patient = (await identity.RegisterPatientAsync(Author, "HOSP-A", "P1")).PatientId!.Value;
        var study = await identity.CreateStudyAsync(Author, patient, "1.2.826.0.1.3680043.10.9", studyDate: DateTimeOffset.UtcNow);

        // Simulate historical data: a merged patient that still owns study anchors (created
        // before the F5 merge guard existed). Series registration must fail closed through the
        // transitive patient-currency check, not just for the direct patient row.
        var factory = provider.GetRequiredService<IDbContextFactory<RadPlanDbContext>>();
        await using (var context = await factory.CreateDbContextAsync())
        {
            await context.Patients
                .Where(row => row.PatientId == patient)
                .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.Status, PatientStatus.Merged));
        }

        var refused = await Record.ExceptionAsync(
            () => identity.CreateSeriesAsync(Author, study.StudyId!, "1.2.826.0.1.3680043.11.9", "CT"));
        var conflict = Assert.IsType<ClinicalConflictException>(refused);
        Assert.Contains("not active", conflict.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Unsupported_feature_reports_are_bounded_at_the_trust_boundary()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var provider = BuildProvider(database.ConnectionString);
        await ApplyMigrationsAsync(provider);
        var identity = provider.GetRequiredService<PatientIdentityService>();
        var graph = provider.GetRequiredService<ClinicalGraphService>();
        var compatibility = provider.GetRequiredService<PlanCompatibilityService>();

        var patient = (await identity.RegisterPatientAsync(Author, "HOSP-A", "P1")).PatientId!.Value;
        var plan = (await graph.RegisterObjectAsync(Author, patient, ClinicalObjectKind.Plan, "Legacy bounded plan")).ObjectId;
        var legacy = await provider.GetRequiredService<ClinicalRevisionService>().CreateDraftAsync(
            Author, plan, ContentHashV1,
            [new RevisionProvenanceDraft(ClinicalProvenanceEntryType.Artifact, ArtifactSha256: ContentHashV1)]);

        // Review fix F6: the unsupported-feature report is client-supplied — unbounded input
        // cannot become an unbounded manifest (or an unbounded problem payload) downstream.
        var overflow = Enumerable.Range(0, HistoricalPlanRules.MaxReportedUnsupportedFeatures + 1)
            .Select(index => new UnsupportedFeatureReport($"feature.{index:D4}", null))
            .ToList();
        var tooMany = await Record.ExceptionAsync(
            () => compatibility.MigrateLegacyPlanAsync(Author, legacy.RevisionId, ContentHashV2, overflow));
        Assert.IsType<ArgumentException>(tooMany);

        var tooLongDetail = new UnsupportedFeatureReport(
            "mlc.dynamics", new string('x', HistoricalPlanRules.MaxUnsupportedFeatureDetailLength + 1));
        var tooLong = await Record.ExceptionAsync(
            () => compatibility.MigrateLegacyPlanAsync(Author, legacy.RevisionId, ContentHashV2, [tooLongDetail]));
        Assert.IsType<ArgumentException>(tooLong);

        // Exactly at the boundary is accepted (the limit is a bound, not a hair-trigger).
        var atLimit = Enumerable.Range(0, HistoricalPlanRules.MaxReportedUnsupportedFeatures)
            .Select(index => new UnsupportedFeatureReport($"feature.{index:D4}", null))
            .ToList();
        var migrated = await compatibility.MigrateLegacyPlanAsync(Author, legacy.RevisionId, ContentHashV2, atLimit);
        Assert.Equal(PlanMigrationOutcome.Migrated, migrated.Outcome);
    }

    private static string FindClinicalSourceRoot()
    {
        // Walk up from the test output directory until the repository's clinical source root.
        var candidate = new DirectoryInfo(AppContext.BaseDirectory);
        while (candidate is not null)
        {
            var clinical = Path.Combine(candidate.FullName,
                "src", "BuildingBlocks", "RadPlan.Persistence", "Clinical");
            if (Directory.Exists(clinical))
            {
                return clinical;
            }

            candidate = candidate.Parent;
        }

        throw new InvalidOperationException(
            "Could not locate src/BuildingBlocks/RadPlan.Persistence/Clinical above the test output directory.");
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
