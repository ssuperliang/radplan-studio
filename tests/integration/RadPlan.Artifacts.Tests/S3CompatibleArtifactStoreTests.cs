using Xunit;
using System.Text;
using Microsoft.Extensions.Options;
using RadPlan.Artifacts.Storage;

namespace RadPlan.Artifacts.Tests;

public sealed class S3CompatibleArtifactStoreTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "radplan-s3-artifacts-" + Guid.NewGuid().ToString("N"));
    private readonly FakeS3BlobClient _client = new();
    private readonly S3CompatibleArtifactStore _store;

    public S3CompatibleArtifactStoreTests()
    {
        _store = new S3CompatibleArtifactStore(
            _client,
            Options.Create(new ArtifactStoreOptions { Backend = "S3", RootDirectory = _root, Bucket = "test" }),
            TimeProvider.System);
    }

    [Fact]
    public async Task Publish_uploads_to_staging_then_copies_to_content_key_and_cleans_staging()
    {
        var content = Encoding.UTF8.GetBytes("s3 payload");
        var staged = await _store.StageAsync(new MemoryStream(content));
        var descriptor = await _store.PublishAsync(staged, "application/dicom");

        Assert.Equal($"sha256/{staged.Sha256}/content", descriptor.StorageKey);
        Assert.True(_client.Objects.ContainsKey(descriptor.StorageKey));
        Assert.DoesNotContain(_client.Objects.Keys, key => key.StartsWith("staging/", StringComparison.Ordinal));
        await using var stream = await _store.OpenReadAsync(staged.Sha256);
        using var copy = new MemoryStream();
        await stream.CopyToAsync(copy);
        Assert.Equal(content, copy.ToArray());
    }

    [Fact]
    public async Task Failed_copy_leaves_no_addressable_artifact_and_removes_staging()
    {
        _client.FailNextCopy = true;
        var staged = await _store.StageAsync(new MemoryStream([1, 2, 3]));

        await Assert.ThrowsAsync<ArtifactIntegrityException>(() => _store.PublishAsync(staged, "text/plain"));

        Assert.DoesNotContain(_client.Objects.Keys, key => key.StartsWith("sha256/", StringComparison.Ordinal));
        Assert.DoesNotContain(_client.Objects.Keys, key => key.StartsWith("staging/", StringComparison.Ordinal));
        await Assert.ThrowsAsync<ArtifactNotFoundException>(() => _store.OpenReadAsync(staged.Sha256));
    }

    [Fact]
    public async Task Truncated_upload_is_rejected_and_never_copied()
    {
        _client.TruncateNextUpload = true;
        var staged = await _store.StageAsync(new MemoryStream([1, 2, 3, 4]));

        await Assert.ThrowsAsync<ArtifactIntegrityException>(() => _store.PublishAsync(staged, "text/plain"));

        Assert.DoesNotContain(_client.Objects.Keys, key => key.StartsWith("sha256/", StringComparison.Ordinal));
        Assert.DoesNotContain(_client.Objects.Keys, key => key.StartsWith("staging/", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Corrupt_stored_object_is_quarantined_and_never_served()
    {
        var staged = await _store.StageAsync(new MemoryStream(Encoding.UTF8.GetBytes("good")));
        var descriptor = await _store.PublishAsync(staged, "text/plain");
        _client.Tamper(descriptor.StorageKey);

        await Assert.ThrowsAsync<ArtifactIntegrityException>(() => _store.OpenReadAsync(staged.Sha256));

        Assert.False(_client.Objects.ContainsKey(descriptor.StorageKey));
        Assert.Contains(_client.Objects.Keys, key => key.StartsWith("quarantine/", StringComparison.Ordinal));
        await Assert.ThrowsAsync<ArtifactNotFoundException>(() => _store.OpenReadAsync(staged.Sha256));
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, recursive: true);
            }
        }
        catch
        {
            // best effort test cleanup
        }
    }
}
