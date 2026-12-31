using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using RadPlan.Contracts.Artifacts;
using RadPlan.Persistence;

namespace RadPlan.Artifacts;

/// <summary>Persists artifact metadata in <c>platform.artifacts</c>; blobs live in the artifact store.</summary>
public sealed class ArtifactRepository
{
    private readonly IServiceProvider _services;

    public ArtifactRepository(IServiceProvider services) => _services = services;

    private RadPlanDbContext CreateContext() =>
        _services.GetRequiredService<IDbContextFactory<RadPlanDbContext>>().CreateDbContext();

    public async Task<ArtifactRecord?> GetAsync(string sha256, CancellationToken cancellationToken = default)
    {
        var hash = ArtifactKeys.NormalizeSha256(sha256);
        await using var context = CreateContext();
        return await context.Artifacts.AsNoTracking().FirstOrDefaultAsync(record => record.Sha256 == hash, cancellationToken).ConfigureAwait(false);
    }

    public async Task UpsertAsync(ArtifactRecord record, CancellationToken cancellationToken = default)
    {
        await using var context = CreateContext();
        var existing = await context.Artifacts.FirstOrDefaultAsync(item => item.Sha256 == record.Sha256, cancellationToken).ConfigureAwait(false);
        if (existing is null)
        {
            context.Artifacts.Add(record);
        }
        else
        {
            existing.ByteLength = record.ByteLength;
            existing.MediaType = record.MediaType;
            existing.StorageKey = record.StorageKey;
            existing.State = record.State;
        }

        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> UpdateStateAsync(string sha256, string state, CancellationToken cancellationToken = default)
    {
        var hash = ArtifactKeys.NormalizeSha256(sha256);
        await using var context = CreateContext();
        var existing = await context.Artifacts.FirstOrDefaultAsync(item => item.Sha256 == hash, cancellationToken).ConfigureAwait(false);
        if (existing is null)
        {
            return false;
        }

        existing.State = state;
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }
}
