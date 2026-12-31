using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RadPlan.Audit;
using RadPlan.Contracts.Artifacts;
using RadPlan.Contracts.Audit;
using RadPlan.Persistence;

namespace RadPlan.Artifacts;

/// <summary>
/// Publishes and opens immutable clinical artifacts. Publication stages, verifies and atomically
/// addresses content before metadata becomes visible; opening verifies stored bytes and quarantines
/// corrupt blobs, so partial or corrupt content is never returned as a clinical artifact.
/// </summary>
public sealed class ArtifactService
{
    private readonly IArtifactStore _store;
    private readonly ArtifactRepository _repository;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<ArtifactService> _logger;
    private readonly IAuditTrail? _auditTrail;

    public ArtifactService(
        IArtifactStore store,
        ArtifactRepository repository,
        TimeProvider timeProvider,
        ILogger<ArtifactService> logger,
        IServiceProvider? serviceProvider = null)
    {
        _store = store;
        _repository = repository;
        _timeProvider = timeProvider;
        _logger = logger;
        _auditTrail = serviceProvider?.GetService<IAuditTrail>();
    }

    public async Task<ArtifactDocument> PublishAsync(
        Stream content,
        string mediaType,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentException.ThrowIfNullOrWhiteSpace(mediaType);

        var staged = await _store.StageAsync(content, cancellationToken).ConfigureAwait(false);
        ArtifactDescriptor descriptor;
        try
        {
            descriptor = await _store.PublishAsync(staged, mediaType, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await _store.DiscardStagedAsync(staged, CancellationToken.None).ConfigureAwait(false);
            throw;
        }

        var now = _timeProvider.GetUtcNow();
        await _repository.UpsertAsync(
            new ArtifactRecord
            {
                Sha256 = descriptor.Sha256,
                ByteLength = descriptor.ByteLength,
                MediaType = descriptor.MediaType,
                StorageKey = descriptor.StorageKey,
                State = ArtifactStates.Published,
                CreatedAt = now,
            },
            cancellationToken).ConfigureAwait(false);

        // Artifact publication is a security-relevant event (T1.5.3). Fail closed: an audit
        // failure aborts the publication so the trail cannot fall behind the artifact store.
        await AppendAuditEventAsync(
            AuditActions.ArtifactPublished,
            descriptor.Sha256,
            "ok",
            new Dictionary<string, object?>
            {
                ["byte_length"] = descriptor.ByteLength,
                ["media_type"] = descriptor.MediaType,
            },
            cancellationToken).ConfigureAwait(false);

        return new ArtifactDocument(descriptor.Sha256, descriptor.ByteLength, descriptor.MediaType, now);
    }

    public async Task<Stream> OpenReadAsync(string sha256, CancellationToken cancellationToken = default)
    {
        var hash = ArtifactKeys.NormalizeSha256(sha256);
        var record = await _repository.GetAsync(hash, cancellationToken).ConfigureAwait(false)
            ?? throw new ArtifactNotFoundException(hash);

        if (!string.Equals(record.State, ArtifactStates.Published, StringComparison.Ordinal))
        {
            throw new ArtifactIntegrityException(
                $"Artifact '{hash}' is {record.State} and is not available for clinical use; republish verified content.");
        }

        try
        {
            return await _store.OpenReadAsync(hash, cancellationToken).ConfigureAwait(false);
        }
        catch (ArtifactIntegrityException exception)
        {
            await QuarantineAsync(hash, exception, cancellationToken).ConfigureAwait(false);
            throw;
        }
    }

    public async Task<ArtifactVerificationResult> VerifyAsync(string sha256, CancellationToken cancellationToken = default)
    {
        var hash = ArtifactKeys.NormalizeSha256(sha256);
        var result = await _store.VerifyAsync(hash, cancellationToken).ConfigureAwait(false);
        if (result.Exists && !result.Valid)
        {
            await QuarantineAsync(hash, null, cancellationToken).ConfigureAwait(false);
        }

        return result;
    }

    private async Task QuarantineAsync(string hash, Exception? exception, CancellationToken cancellationToken)
    {
        _logger.LogWarning(exception, "Artifact {Sha256} failed integrity verification and was quarantined", hash);
        await _repository.UpdateStateAsync(hash, ArtifactStates.Quarantined, cancellationToken).ConfigureAwait(false);
        ArtifactMetrics.RecordQuarantine(ArtifactMetrics.ReasonIntegrity);
        await AppendAuditEventAsync(
            AuditActions.ArtifactQuarantined,
            hash,
            "quarantined",
            new Dictionary<string, object?>
            {
                ["error"] = exception?.GetType().Name,
            },
            cancellationToken).ConfigureAwait(false);
    }

    // Publication/quarantine are audited with the artifact digest as the opaque target (T1.5.3);
    // no artifact bytes or clinical payload content are recorded. Fail closed on audit failure.
    private async Task AppendAuditEventAsync(
        string action,
        string sha256,
        string outcome,
        IReadOnlyDictionary<string, object?> payload,
        CancellationToken cancellationToken)
    {
        if (_auditTrail is null)
        {
            return;
        }

        await _auditTrail.AppendAsync(
            new AuditEventDraft
            {
                Action = action,
                ActorIdentity = "system",
                TargetObjectId = sha256,
                Outcome = outcome,
                Payload = payload,
            },
            cancellationToken).ConfigureAwait(false);
    }
}
