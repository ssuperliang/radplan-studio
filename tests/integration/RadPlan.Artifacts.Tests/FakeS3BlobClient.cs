using RadPlan.Artifacts.Storage;

namespace RadPlan.Artifacts.Tests;

internal sealed class FakeS3BlobClient : IS3BlobClient
{
    private readonly Dictionary<string, byte[]> _objects = new(StringComparer.Ordinal);

    public bool FailNextCopy { get; set; }

    public bool TruncateNextUpload { get; set; }

    public IReadOnlyDictionary<string, byte[]> Objects => _objects;

    public async Task PutAsync(string key, Stream content, string contentType, long byteLength, string sha256Base64, CancellationToken cancellationToken = default)
    {
        using var buffer = new MemoryStream();
        await content.CopyToAsync(buffer, cancellationToken);
        var bytes = buffer.ToArray();
        if (TruncateNextUpload)
        {
            TruncateNextUpload = false;
            bytes = bytes[..^1];
        }

        _objects[key] = bytes;
    }

    public Task<Stream> OpenReadAsync(string key, CancellationToken cancellationToken = default)
    {
        if (!_objects.TryGetValue(key, out var bytes))
        {
            throw new ArtifactNotFoundException(key);
        }

        return Task.FromResult<Stream>(new MemoryStream(bytes, writable: false));
    }

    public Task CopyAsync(string sourceKey, string destinationKey, string contentType, CancellationToken cancellationToken = default)
    {
        if (FailNextCopy)
        {
            FailNextCopy = false;
            throw new ArtifactIntegrityException("simulated copy failure");
        }

        _objects[destinationKey] = _objects[sourceKey].ToArray();
        return Task.CompletedTask;
    }

    public Task DeleteAsync(string key, CancellationToken cancellationToken = default)
    {
        _objects.Remove(key);
        return Task.CompletedTask;
    }

    public Task<S3BlobInfo?> HeadAsync(string key, CancellationToken cancellationToken = default) =>
        Task.FromResult(_objects.TryGetValue(key, out var bytes) ? new S3BlobInfo(bytes.Length, "etag") : null);

    public void Tamper(string key) => _objects[key] = [9, 9, 9];
}
