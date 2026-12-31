using RadPlan.Contracts.Artifacts;
using Microsoft.Extensions.Options;

namespace RadPlan.Artifacts.Storage;

/// <summary>
/// Filesystem artifact store: staging files live under <c>staging/</c> and become visible only by
/// an atomic same-volume rename to <c>sha256/&lt;hash&gt;/content</c>. Opening verifies the hash
/// before a stream is returned; corrupt bytes are moved to <c>quarantine/</c>.
/// </summary>
public sealed class FileSystemArtifactStore : IArtifactStore
{
    private readonly string _root;
    private readonly TimeProvider _timeProvider;

    public FileSystemArtifactStore(IOptions<ArtifactStoreOptions> options, TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(options);
        _root = Path.GetFullPath(options.Value.RootDirectory);
        _timeProvider = timeProvider;
    }

    public async Task<StagedArtifact> StageAsync(Stream content, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        Directory.CreateDirectory(StagingRoot);
        var stagingId = Guid.NewGuid().ToString("N");
        var path = StagingPath(stagingId);
        await using (var destination = new FileStream(
            path,
            FileMode.CreateNew,
            FileAccess.Write,
            FileShare.None,
            bufferSize: 81920,
            FileOptions.Asynchronous | FileOptions.WriteThrough))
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
        var stagingPath = StagingPath(staged.StagingId);
        if (!File.Exists(stagingPath))
        {
            throw new ArtifactIntegrityException($"Staged artifact '{staged.StagingId}' is missing; stage the content again before publishing.");
        }

        var (actualHash, actualLength) = await ArtifactKeys.HashFileAsync(stagingPath, cancellationToken).ConfigureAwait(false);
        if (!string.Equals(actualHash, hash, StringComparison.Ordinal) || actualLength != staged.ByteLength)
        {
            QuarantineFile(stagingPath, hash, "tampered-staging");
            throw new ArtifactIntegrityException(
                $"Staged artifact failed integrity verification (expected {hash}, {staged.ByteLength} bytes; found {actualHash}, {actualLength} bytes). The stage was discarded and nothing was published.");
        }

        var finalPath = FinalPath(hash);
        Directory.CreateDirectory(Path.GetDirectoryName(finalPath)!);

        var existing = await CheckExistingAsync(finalPath, hash, cancellationToken).ConfigureAwait(false);
        if (existing == ExistingState.Valid)
        {
            File.Delete(stagingPath);
            return new ArtifactDescriptor(hash, actualLength, mediaType, ArtifactKeys.FinalKey(hash), _timeProvider.GetUtcNow());
        }

        if (existing == ExistingState.Corrupt)
        {
            QuarantineFile(finalPath, hash, "corrupt-existing");
        }

        try
        {
            File.Move(stagingPath, finalPath, overwrite: false);
        }
        catch (IOException) when (File.Exists(finalPath))
        {
            // Another publisher won the race. Verify the winner; only accept identical verified bytes.
            if (await CheckExistingAsync(finalPath, hash, cancellationToken).ConfigureAwait(false) != ExistingState.Valid)
            {
                QuarantineFile(finalPath, hash, "corrupt-race");
                File.Move(stagingPath, finalPath, overwrite: true);
            }
            else if (File.Exists(stagingPath))
            {
                File.Delete(stagingPath);
            }
        }

        TryMakeReadOnly(finalPath);
        return new ArtifactDescriptor(hash, actualLength, mediaType, ArtifactKeys.FinalKey(hash), _timeProvider.GetUtcNow());
    }

    public Task DiscardStagedAsync(StagedArtifact staged, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(staged);
        var path = StagingPath(staged.StagingId);
        if (File.Exists(path))
        {
            File.Delete(path);
        }

        return Task.CompletedTask;
    }

    public async Task<Stream> OpenReadAsync(string sha256, CancellationToken cancellationToken = default)
    {
        var hash = ArtifactKeys.NormalizeSha256(sha256);
        var path = FinalPath(hash);
        if (!File.Exists(path))
        {
            throw new ArtifactNotFoundException(hash);
        }

        var verification = await VerifyPathAsync(path, hash, cancellationToken).ConfigureAwait(false);
        if (!verification.Valid)
        {
            QuarantineFile(path, hash, "corrupt-read");
            throw new ArtifactIntegrityException(
                $"Artifact '{hash}' failed integrity verification and was quarantined; it will not be served.");
        }

        try
        {
            return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 81920, FileOptions.Asynchronous | FileOptions.SequentialScan);
        }
        catch (IOException exception)
        {
            throw new ArtifactIntegrityException($"Artifact '{hash}' could not be opened after verification.", exception);
        }
    }

    public async Task<ArtifactVerificationResult> VerifyAsync(string sha256, CancellationToken cancellationToken = default)
    {
        var hash = ArtifactKeys.NormalizeSha256(sha256);
        var path = FinalPath(hash);
        if (!File.Exists(path))
        {
            return new ArtifactVerificationResult(hash, Exists: false, Valid: false, ByteLength: 0, "Artifact content is not present in the store.");
        }

        var verification = await VerifyPathAsync(path, hash, cancellationToken).ConfigureAwait(false);
        if (!verification.Valid)
        {
            QuarantineFile(path, hash, "corrupt-verify");
        }

        return new ArtifactVerificationResult(
            hash,
            Exists: true,
            Valid: verification.Valid,
            ByteLength: verification.ByteLength,
            verification.Valid ? null : $"Stored bytes hash to {verification.ActualHash}, not the expected content address.");
    }

    private string StagingRoot => Path.Combine(_root, "staging");

    private string FinalPath(string hash) => Path.Combine(_root, "sha256", hash, ArtifactKeys.ContentFileName);

    private string StagingPath(string stagingId)
    {
        if (string.IsNullOrWhiteSpace(stagingId) || stagingId.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || stagingId.Contains('/', StringComparison.Ordinal))
        {
            throw new ArgumentException("Invalid staging id.", nameof(stagingId));
        }

        return Path.Combine(StagingRoot, stagingId);
    }

    private static async Task<(bool Valid, string ActualHash, long ByteLength)> VerifyPathAsync(
        string path,
        string expectedHash,
        CancellationToken cancellationToken)
    {
        var (actualHash, length) = await ArtifactKeys.HashFileAsync(path, cancellationToken).ConfigureAwait(false);
        return (string.Equals(actualHash, expectedHash, StringComparison.Ordinal), actualHash, length);
    }

    private static async Task<ExistingState> CheckExistingAsync(string path, string hash, CancellationToken cancellationToken)
    {
        if (!File.Exists(path))
        {
            return ExistingState.Missing;
        }

        var (valid, _, _) = await VerifyPathAsync(path, hash, cancellationToken).ConfigureAwait(false);
        return valid ? ExistingState.Valid : ExistingState.Corrupt;
    }

    private void QuarantineFile(string path, string hash, string reason)
    {
        if (!File.Exists(path))
        {
            return;
        }

        var quarantineDir = Path.Combine(_root, "quarantine");
        Directory.CreateDirectory(quarantineDir);
        var destination = Path.Combine(quarantineDir, $"{reason}-{Guid.NewGuid():N}-{hash}");
        try
        {
            File.Move(path, destination, overwrite: true);
        }
        catch (IOException)
        {
            File.Delete(path);
        }
    }

    private static void TryMakeReadOnly(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            File.SetAttributes(path, File.GetAttributes(path) | FileAttributes.ReadOnly);
        }
        else
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.GroupRead);
        }
    }

    private enum ExistingState
    {
        Missing,
        Valid,
        Corrupt,
    }
}
