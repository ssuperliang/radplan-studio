using RadPlan.Contracts.Artifacts;
namespace RadPlan.Artifacts;

/// <summary>A staged, not-yet-addressable upload. Its bytes become a clinical artifact only after verified publication.</summary>
public sealed record StagedArtifact(
    string StagingId,
    string Sha256,
    long ByteLength,
    DateTimeOffset StagedAt);

/// <summary>Metadata for a verified, published artifact.</summary>
public sealed record ArtifactDescriptor(
    string Sha256,
    long ByteLength,
    string MediaType,
    string StorageKey,
    DateTimeOffset PublishedAt);

/// <summary>Storage backend contract. Implementations must verify content before publishing and before serving bytes.</summary>
public interface IArtifactStore
{
    /// <summary>Writes the stream to a staging area and computes its SHA-256 and length without making it addressable.</summary>
    Task<StagedArtifact> StageAsync(Stream content, CancellationToken cancellationToken = default);

    /// <summary>Verifies the staged bytes and atomically publishes them under a content-addressed key. Idempotent for identical content; repairs/quarantines corrupt existing bytes.</summary>
    Task<ArtifactDescriptor> PublishAsync(StagedArtifact staged, string mediaType, CancellationToken cancellationToken = default);

    /// <summary>Discards a stage that will not be published (for example after a failed upload or request cancellation).</summary>
    Task DiscardStagedAsync(StagedArtifact staged, CancellationToken cancellationToken = default);

    /// <summary>Opens a verified stream for the artifact. Throws <see cref="ArtifactNotFoundException"/> or <see cref="ArtifactIntegrityException"/>; never returns corrupt or partial bytes.</summary>
    Task<Stream> OpenReadAsync(string sha256, CancellationToken cancellationToken = default);

    /// <summary>Verifies stored bytes against their content hash without making them available to callers.</summary>
    Task<ArtifactVerificationResult> VerifyAsync(string sha256, CancellationToken cancellationToken = default);
}
