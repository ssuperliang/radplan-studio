using System.Security.Cryptography;
using System.Text;

namespace RadPlan.Artifacts;

/// <summary>Content-addressed key rules. Keys never contain patient names, identifiers or media metadata.</summary>
public static class ArtifactKeys
{
    public const string ContentFileName = "content";

    /// <summary>Normalizes and validates a lowercase SHA-256 hex digest.</summary>
    public static string NormalizeSha256(string sha256)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sha256);
        var normalized = sha256.Trim().ToLowerInvariant();
        if (normalized.Length != 64 || !normalized.All(Uri.IsHexDigit))
        {
            throw new ArgumentException("SHA-256 must be a 64-character hexadecimal digest.", nameof(sha256));
        }

        return normalized;
    }

    /// <summary>Final immutable content key: <c>sha256/&lt;hash&gt;/content</c>.</summary>
    public static string FinalKey(string sha256) => $"sha256/{NormalizeSha256(sha256)}/{ContentFileName}";

    /// <summary>Staging key; never addressable as a clinical artifact.</summary>
    public static string StagingKey(string stagingId) => $"staging/{stagingId}";

    /// <summary>Quarantine key for bytes that failed verification.</summary>
    public static string QuarantineKey(string sha256, string quarantineId) =>
        $"quarantine/{quarantineId}-{NormalizeSha256(sha256)}";

    /// <summary>Computes the lowercase SHA-256 hex digest of a stream and returns the bytes read.</summary>
    public static async Task<(string Sha256, long ByteLength)> HashAndCopyAsync(
        Stream source,
        Stream destination,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(destination);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[81920];
        long length = 0;
        int read;
        while ((read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
        {
            await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
            hash.AppendData(buffer, 0, read);
            length += read;
        }

        var digest = hash.GetHashAndReset();
        return (Convert.ToHexString(digest).ToLowerInvariant(), length);
    }

    /// <summary>Computes the lowercase SHA-256 hex digest of a file without loading it into memory.</summary>
    public static async Task<(string Sha256, long ByteLength)> HashFileAsync(string path, CancellationToken cancellationToken = default)
    {
        await using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 81920,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[81920];
        long length = 0;
        int read;
        while ((read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
        {
            hash.AppendData(buffer, 0, read);
            length += read;
        }

        return (Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant(), length);
    }
}
