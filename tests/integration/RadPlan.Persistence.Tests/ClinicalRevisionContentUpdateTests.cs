using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using RadPlan.Persistence.Clinical;
using Xunit;

namespace RadPlan.Persistence.Tests;

/// <summary>
/// PostgreSQL integration tests for the conditional draft content update (F2.1 T2.1.5): the
/// optimistic-concurrency red line "two editors cannot silently overwrite the same revision",
/// proven at the service level with an atomic compare-and-update. Skips when
/// <c>RADPLAN_TEST_POSTGRES</c> is not configured (CI always sets it).
/// </summary>
public sealed class ClinicalRevisionContentUpdateTests
{
    private static readonly ClinicalActor EditorA = new("editor-a@example.org", justification: "authoring A");
    private static readonly ClinicalActor EditorB = new("editor-b@example.org", justification: "authoring B");

    public const string ContentHashV1 = "1111111111111111111111111111111111111111111111111111111111111111";
    public const string ContentHashV2 = "2222222222222222222222222222222222222222222222222222222222222222";
    public const string ContentHashV3 = "3333333333333333333333333333333333333333333333333333333333333333";

    [Fact]
    public async Task Matching_token_updates_the_draft_and_recomputes_the_revision_token()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var provider = BuildProvider(database.ConnectionString);
        await ApplyMigrationsAsync(provider);
        var revisions = provider.GetRequiredService<ClinicalRevisionService>();
        var (objectId, draft) = await CreateDraftAsync(provider);

        var updated = await revisions.UpdateDraftContentAsync(EditorA, draft.RevisionId, ContentHashV2, draft.RevisionToken);

        Assert.Equal(DraftContentUpdateOutcome.Updated, updated.Outcome);
        Assert.NotEqual(draft.RevisionToken, updated.RevisionToken);
        // Token format stays "{revision_no}:{content_hash[0..16]}" — do not change the wire format.
        Assert.Equal($"1:{ContentHashV2[..16]}", updated.RevisionToken);

        var snapshot = await revisions.GetRevisionAsync(draft.RevisionId);
        Assert.Equal(ContentHashV2, snapshot.ContentHash);
        Assert.Equal(ClinicalRevisionStatus.Draft, snapshot.Status);
        Assert.Equal(objectId, snapshot.ObjectId);
    }

    [Fact]
    public async Task Stale_token_is_refused_and_reports_the_current_token()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var provider = BuildProvider(database.ConnectionString);
        await ApplyMigrationsAsync(provider);
        var revisions = provider.GetRequiredService<ClinicalRevisionService>();
        var (_, draft) = await CreateDraftAsync(provider);

        // Editor A wins; editor B still holds the original token and must lose.
        var first = await revisions.UpdateDraftContentAsync(EditorA, draft.RevisionId, ContentHashV2, draft.RevisionToken);
        Assert.Equal(DraftContentUpdateOutcome.Updated, first.Outcome);

        var second = await revisions.UpdateDraftContentAsync(EditorB, draft.RevisionId, ContentHashV3, draft.RevisionToken);
        Assert.Equal(DraftContentUpdateOutcome.RevisionConflict, second.Outcome);
        Assert.Equal($"1:{ContentHashV2[..16]}", second.RevisionToken);
        Assert.Equal("clinical_revision.token_mismatch", second.Diagnostics[0].Code);

        // The winner's content is intact — no partial or merged write happened.
        var snapshot = await revisions.GetRevisionAsync(draft.RevisionId);
        Assert.Equal(ContentHashV2, snapshot.ContentHash);
    }

    [Fact]
    public async Task Non_draft_revisions_cannot_be_content_updated()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var provider = BuildProvider(database.ConnectionString);
        await ApplyMigrationsAsync(provider);
        var revisions = provider.GetRequiredService<ClinicalRevisionService>();
        var (_, draft) = await CreateDraftAsync(provider);

        await revisions.ApproveAsync(new ClinicalActor("physician@example.org"), draft.RevisionId, "reviewed");

        var refused = await revisions.UpdateDraftContentAsync(EditorA, draft.RevisionId, ContentHashV2, draft.RevisionToken);
        Assert.Equal(DraftContentUpdateOutcome.NotEditable, refused.Outcome);
        Assert.Equal("clinical_revision.not_editable", refused.Diagnostics[0].Code);
        Assert.Equal(draft.RevisionToken, refused.RevisionToken);

        var unknown = await revisions.UpdateDraftContentAsync(EditorA, Guid.NewGuid(), ContentHashV2, draft.RevisionToken);
        Assert.Equal(DraftContentUpdateOutcome.NotFound, unknown.Outcome);
    }

    private static async Task<(Guid ObjectId, RevisionCreationResult Draft)> CreateDraftAsync(ServiceProvider provider)
    {
        var patient = (await provider.GetRequiredService<PatientIdentityService>()
            .RegisterPatientAsync(EditorA, "HOSP-A", $"P-{Guid.NewGuid():N}")).PatientId!.Value;
        var objectId = (await provider.GetRequiredService<ClinicalGraphService>()
            .RegisterObjectAsync(EditorA, patient, ClinicalObjectKind.Plan, "Concurrency plan")).ObjectId;
        var draft = await provider.GetRequiredService<ClinicalRevisionService>()
            .CreateDraftAsync(EditorA, objectId, ContentHashV1, [ClinicalTestSupport.SchemaMarker()]);
        return (objectId, draft);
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
