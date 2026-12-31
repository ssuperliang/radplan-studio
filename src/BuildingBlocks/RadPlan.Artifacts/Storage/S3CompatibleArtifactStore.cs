using RadPlan.Contracts.Artifacts;
using System.Security.Cryptography;
using Microsoft.Extensions.Options;

namespace RadPlan.Artifacts.Storage;

/// <summary>
/// S3-compatible artifact store. Content is staged locally with a SHA-256 while streaming, uploaded
/// to a non-addressable staging key, then copied server-side to the immutable content key and
/// verified by length/hash. Partial uploads, failed copies and corrupt final objects are never
/// returned to callers; verification happens before any stream is handed out.
/// </summary>
public sealed class S3CompatibleArtifactStore : IArtifactStore
{
    private readonly IS3BlobClient _client;
    private readonly string _stagingRoot;
    private readonly TimeProvider _timeProvider;

    public S3CompatibleArtifactStore(IS3BlobClient client, IOptions<ArtifactStoreOptions> options, TimeProvider timeProvider)
    {
        _client = client;
        _stagingRoot = Path.Combine(Path.GetFullPath(options.Value.RootDirectory), "staging");
        _timeProvider = timeProvider;
    }

    public async Task<StagedArtifact> StageAsync(Stream content, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        Directory.CreateDirectory(_stagingRoot);
        var stagingId = Guid.NewGuid().ToString("N");
        var path = Path.Combine(_stagingRoot, stagingId);
        await using (var destination = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous | FileOptions.WriteThrough))
        {
            var (hash, length) = await ArtifactKeys.HashAndCopyAsync(content, destination, cancellationToken).ConfigureAwait(false);
            await destination.FlushAsync(cancellationToken).ConfigureAwait(false);
            destination.Flush(flushToDisk: true);
            return new StagedArtifact(stagingId, hash, length, _timeProvider.GetUtcNow());
        }
    }

    public async Task<ArtifactDescriptor> PublishAsync(StagedArtifact staged, string mediaType, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(staged);
        ArgumentException.ThrowIfNullOrWhiteSpace(mediaType);
        var hash = ArtifactKeys.NormalizeSha256(staged.Sha256);
        var stagingPath = Path.Combine(_stagingRoot, staged.StagingId);
        if (!File.Exists(stagingPath))
        {
            throw new ArtifactIntegrityException($"Staged artifact '{staged.StagingId}' is missing; stage the content again before publishing.");
        }

        var (actualHash, actualLength) = await ArtifactKeys.HashFileAsync(stagingPath, cancellationToken).ConfigureAwait(false);
        if (!string.Equals(actualHash, hash, StringComparison.Ordinal) || actualLength != staged.ByteLength)
        {
            File.Delete(stagingPath);
            throw new ArtifactIntegrityException("Staged artifact failed integrity verification; nothing was published.");
        }

        var finalKey = ArtifactKeys.FinalKey(hash);
        var stagingKey = ArtifactKeys.StagingKey(staged.StagingId);
        var existing = await _client.HeadAsync(finalKey, cancellationToken).ConfigureAwait(false);
        if (existing is not null)
        {
            var check = await VerifyKeyAsync(finalKey, hash, cancellationToken).ConfigureAwait(false);
            if (check.Valid)
            {
                File.Delete(stagingPath);
                return new ArtifactDescriptor(hash, actualLength, mediaType, finalKey, _timeProvider.GetUtcNow());
            }

            // Corrupt existing content: remove/quarantine before publishing a verified replacement.
            await MoveToQuarantineAsync(finalKey, hash, "corrupt-existing", cancellationToken).ConfigureAwait(false);
        }

        try
        {
            var sha256Base64 = Convert.ToBase64String(Convert.FromHexString(hash));
            await using (var upload = new FileStream(stagingPath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                await _client.PutAsync(stagingKey, upload, "application/octet-stream", actualLength, sha256Base64, cancellationToken).ConfigureAwait(false);
            }

            var stagedInfo = await _client.HeadAsync(stagingKey, cancellationToken).ConfigureAwait(false);
            if (stagedInfo is null || stagedInfo.ContentLength != actualLength)
            {
                await _client.DeleteAsync(stagingKey, cancellationToken).ConfigureAwait(false);
                throw new ArtifactIntegrityException("Staged object upload length did not match the verified local content; nothing was published.");
            }

            await _client.CopyAsync(stagingKey, finalKey, mediaType, cancellationToken).ConfigureAwait(false);
            var finalInfo = await _client.HeadAsync(finalKey, cancellationToken).ConfigureAwait(false);
            if (finalInfo is null || finalInfo.ContentLength != actualLength)
            {
                await _client.DeleteAsync(finalKey, cancellationToken).ConfigureAwait(false);
                throw new ArtifactIntegrityException("Published object length did not match the verified content; the object was removed.");
            }

            await _client.DeleteAsync(stagingKey, cancellationToken).ConfigureAwait(false);
            File.Delete(stagingPath);
            return new ArtifactDescriptor(hash, actualLength, mediaType, finalKey, _timeProvider.GetUtcNow());
        }
        catch
        {
            try
            {
                await _client.DeleteAsync(stagingKey, CancellationToken.None).ConfigureAwait(false);
            }
            catch
            {
                // Best-effort staging cleanup; the staging key is never addressable as an artifact.
            }

            if (File.Exists(stagingPath))
            {
                File.Delete(stagingPath);
            }

            throw;
        }
    }

    public Task DiscardStagedAsync(StagedArtifact staged, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(staged);
        var path = Path.Combine(_stagingRoot, staged.StagingId);
        if (File.Exists(path))
        {
            File.Delete(path);
        }

        return Task.CompletedTask;
    }

    public async Task<Stream> OpenReadAsync(string sha256, CancellationToken cancellationToken = default)
    {
        var hash = ArtifactKeys.NormalizeSha256(sha256);
        var finalKey = ArtifactKeys.FinalKey(hash);
        var info = await _client.HeadAsync(finalKey, cancellationToken).ConfigureAwait(false);
        if (info is null)
        {
            throw new ArtifactNotFoundException(hash);
        }

        // Download to a temporary local file while hashing. Only verified bytes are returned.
        var tempPath = Path.Combine(Path.GetTempPath(), $"radplan-artifact-{Guid.NewGuid():N}");
        try
        {
            string actualHash;
            long length;
            await using (var remote = await _client.OpenReadAsync(finalKey, cancellationToken).ConfigureAwait(false))
            await using (var local = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                (actualHash, length) = await ArtifactKeys.HashAndCopyAsync(remote, local, cancellationToken).ConfigureAwait(false);
                await local.FlushAsync(cancellationToken).ConfigureAwait(false);
            }

            if (!string.Equals(actualHash, hash, StringComparison.Ordinal) || length != info.ContentLength)
            {
                TryDelete(tempPath);
                await MoveToQuarantineAsync(finalKey, hash, "corrupt-read", cancellationToken).ConfigureAwait(false);
                throw new ArtifactIntegrityException($"Artifact '{hash}' failed integrity verification and was quarantined; it will not be served.");
            }

            return new FileStream(tempPath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.Asynchronous | FileOptions.SequentialScan | FileOptions.DeleteOnClose);
        }
        catch
        {
            TryDelete(tempPath);
            throw;
        }
    }

    public async Task<ArtifactVerificationResult> VerifyAsync(string sha256, CancellationToken cancellationToken = default)
    {
        var hash = ArtifactKeys.NormalizeSha256(sha256);
        var finalKey = ArtifactKeys.FinalKey(hash);
        var info = await _client.HeadAsync(finalKey, cancellationToken).ConfigureAwait(false);
        if (info is null)
        {
            return new ArtifactVerificationResult(hash, Exists: false, Valid: false, ByteLength: 0, "Artifact object is not present in object storage.");
        }

        var check = await VerifyKeyAsync(finalKey, hash, cancellationToken).ConfigureAwait(false);
        if (!check.Valid)
        {
            await MoveToQuarantineAsync(finalKey, hash, "corrupt-verify", cancellationToken).ConfigureAwait(false);
        }

        return new ArtifactVerificationResult(hash, Exists: true, Valid: check.Valid, ByteLength: check.ByteLength, check.Valid ? null : "Stored object content does not match its content address.");
    }

    private async Task<(bool Valid, long ByteLength)> VerifyKeyAsync(string key, string hash, CancellationToken cancellationToken)
    {
        await using var remote = await _client.OpenReadAsync(key, cancellationToken).ConfigureAwait(false);
        using var hashAlgorithm = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[81920];
        long length = 0;
        int read;
        while ((read = await remote.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
        {
            hashAlgorithm.AppendData(buffer, 0, read);
            length += read;
        }

        var actual = Convert.ToHexString(hashAlgorithm.GetHashAndReset()).ToLowerInvariant();
        return (string.Equals(actual, hash, StringComparison.Ordinal), length);
    }

    private async Task MoveToQuarantineAsync(string finalKey, string hash, string reason, CancellationToken cancellationToken)
    {
        try
        {
            var quarantineKey = ArtifactKeys.QuarantineKey(hash, $"{reason}-{Guid.NewGuid():N}");
            await _client.CopyAsync(finalKey, quarantineKey, "application/octet-stream", cancellationToken).ConfigureAwait(false);
            await _client.DeleteAsync(finalKey, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            // If quarantine copy is unavailable, removing the corrupt object is safer than serving it.
            try
            {
                await _client.DeleteAsync(finalKey, CancellationToken.None).ConfigureAwait(false);
            }
            catch
            {
                // Caller still refuses to serve the object because verification failed.
            }
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // best effort
        }
    }
}
