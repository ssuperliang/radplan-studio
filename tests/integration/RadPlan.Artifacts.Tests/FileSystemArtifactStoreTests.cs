using Xunit;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using RadPlan.Artifacts.Storage;

namespace RadPlan.Artifacts.Tests;

public sealed class FileSystemArtifactStoreTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "radplan-artifacts-" + Guid.NewGuid().ToString("N"));
    private readonly FileSystemArtifactStore _store;

    public FileSystemArtifactStoreTests()
    {
        _store = new FileSystemArtifactStore(
            Options.Create(new ArtifactStoreOptions { Backend = "FileSystem", RootDirectory = _root }),
            TimeProvider.System);
    }

    [Fact]
    public async Task Publish_and_open_round_trip_content_addressed_bytes()
    {
        var content = Encoding.UTF8.GetBytes("clinical artifact payload");
        var expectedHash = Convert.ToHexString(SHA256.HashData(content)).ToLowerInvariant();

        var staged = await _store.StageAsync(new MemoryStream(content));
        Assert.Equal(expectedHash, staged.Sha256);
        Assert.False(File.Exists(Path.Combine(_root, "sha256", expectedHash, "content")));

        var descriptor = await _store.PublishAsync(staged, "application/dicom");
        Assert.Equal(expectedHash, descriptor.Sha256);
        Assert.Equal(content.Length, descriptor.ByteLength);
        Assert.Equal($"sha256/{expectedHash}/content", descriptor.StorageKey);
        var storedPath = Path.Combine(_root, "sha256", expectedHash, "content");
        Assert.True(File.Exists(storedPath));
        if (!OperatingSystem.IsWindows())
        {
            var mode = File.GetUnixFileMode(storedPath);
            Assert.Equal(
                (UnixFileMode)0,
                mode & (UnixFileMode.UserWrite | UnixFileMode.GroupWrite | UnixFileMode.OtherWrite));
        }
        Assert.False(File.Exists(Path.Combine(_root, "staging", staged.StagingId)));

        await using var stream = await _store.OpenReadAsync(expectedHash);
        using var copy = new MemoryStream();
        await stream.CopyToAsync(copy);
        Assert.Equal(content, copy.ToArray());

        var verification = await _store.VerifyAsync(expectedHash);
        Assert.True(verification.Exists);
        Assert.True(verification.Valid);
        Assert.Equal(content.Length, verification.ByteLength);
    }

    [Fact]
    public async Task Staged_only_content_is_never_addressable_and_can_be_discarded()
    {
        var staged = await _store.StageAsync(new MemoryStream([1, 2, 3]));

        await Assert.ThrowsAsync<ArtifactNotFoundException>(() => _store.OpenReadAsync(staged.Sha256));
        Assert.False(Directory.Exists(Path.Combine(_root, "sha256")));

        await _store.DiscardStagedAsync(staged);
        Assert.False(File.Exists(Path.Combine(_root, "staging", staged.StagingId)));
    }

    [Fact]
    public async Task Tampered_staging_is_rejected_and_never_published()
    {
        var content = Encoding.UTF8.GetBytes("original bytes");
        var staged = await _store.StageAsync(new MemoryStream(content));
        await File.WriteAllBytesAsync(Path.Combine(_root, "staging", staged.StagingId), Encoding.UTF8.GetBytes("tampered bytes"));

        var exception = await Assert.ThrowsAsync<ArtifactIntegrityException>(() => _store.PublishAsync(staged, "text/plain"));

        Assert.Equal("artifact_integrity_failed", exception.Code);
        Assert.False(Directory.Exists(Path.Combine(_root, "sha256")));
        Assert.False(File.Exists(Path.Combine(_root, "staging", staged.StagingId)));
        Assert.Single(Directory.GetFiles(Path.Combine(_root, "quarantine")));
    }

    [Fact]
    public async Task Corrupt_stored_blob_is_quarantined_and_never_served()
    {
        var content = Encoding.UTF8.GetBytes("good bytes");
        var staged = await _store.StageAsync(new MemoryStream(content));
        await _store.PublishAsync(staged, "text/plain");
        var storedPath = Path.Combine(_root, "sha256", staged.Sha256, "content");
        await OverwriteStoredContentAsync(storedPath, "corrupt bytes");

        var exception = await Assert.ThrowsAsync<ArtifactIntegrityException>(() => _store.OpenReadAsync(staged.Sha256));

        Assert.Contains("quarantined", exception.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(storedPath));
        Assert.Single(Directory.GetFiles(Path.Combine(_root, "quarantine")));
        await Assert.ThrowsAsync<ArtifactNotFoundException>(() => _store.OpenReadAsync(staged.Sha256));
    }

    [Fact]
    public async Task Publish_is_idempotent_and_repairs_corrupt_existing_content()
    {
        var content = Encoding.UTF8.GetBytes("stable bytes");
        var first = await _store.StageAsync(new MemoryStream(content));
        var firstPublished = await _store.PublishAsync(first, "text/plain");
        var second = await _store.StageAsync(new MemoryStream(content));
        var secondPublished = await _store.PublishAsync(second, "text/plain");
        Assert.Equal(firstPublished.Sha256, secondPublished.Sha256);
        Assert.False(File.Exists(Path.Combine(_root, "staging", second.StagingId)));

        var storedPath = Path.Combine(_root, "sha256", firstPublished.Sha256, "content");
        await OverwriteStoredContentAsync(storedPath, "corrupted");
        var repair = await _store.StageAsync(new MemoryStream(content));
        var repaired = await _store.PublishAsync(repair, "text/plain");

        Assert.Equal(firstPublished.Sha256, repaired.Sha256);
        await using var stream = await _store.OpenReadAsync(repaired.Sha256);
        using var copy = new MemoryStream();
        await stream.CopyToAsync(copy);
        Assert.Equal(content, copy.ToArray());
        Assert.Single(Directory.GetFiles(Path.Combine(_root, "quarantine")));
    }

    [Fact]
    public void Invalid_sha_is_rejected()
    {
        Assert.Throws<ArgumentException>(() => ArtifactKeys.NormalizeSha256("../not-a-hash"));
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
            {
                if (!OperatingSystem.IsWindows())
                {
                    foreach (var file in Directory.GetFiles(_root, "*", SearchOption.AllDirectories))
                    {
                        File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                    }
                }

                Directory.Delete(_root, recursive: true);
            }
        }
        catch
        {
            // best effort test cleanup
        }
    }

    /// <summary>
    /// Published content is intentionally read-only, so a test simulating on-disk corruption has to
    /// make the file writable first (equivalent to an external process with filesystem access).
    /// </summary>
    private static async Task OverwriteStoredContentAsync(string path, string replacement)
    {
        if (OperatingSystem.IsWindows())
        {
            File.SetAttributes(path, FileAttributes.Normal);
        }
        else
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        await File.WriteAllBytesAsync(path, Encoding.UTF8.GetBytes(replacement));
    }
}
