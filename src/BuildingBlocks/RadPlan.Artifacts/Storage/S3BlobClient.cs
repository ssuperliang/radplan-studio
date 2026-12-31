using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using Microsoft.Extensions.Options;

namespace RadPlan.Artifacts.Storage;

/// <summary>Minimal object-operations abstraction used by <see cref="S3CompatibleArtifactStore"/>; replaceable in tests.</summary>
public interface IS3BlobClient
{
    Task PutAsync(string key, Stream content, string contentType, long byteLength, string sha256Base64, CancellationToken cancellationToken = default);

    Task<Stream> OpenReadAsync(string key, CancellationToken cancellationToken = default);

    Task CopyAsync(string sourceKey, string destinationKey, string contentType, CancellationToken cancellationToken = default);

    Task DeleteAsync(string key, CancellationToken cancellationToken = default);

    Task<S3BlobInfo?> HeadAsync(string key, CancellationToken cancellationToken = default);
}

public sealed record S3BlobInfo(long ContentLength, string? ETag);

/// <summary>AWS SDK implementation for S3-compatible object storage (Amazon S3, MinIO, on-prem gateways).</summary>
public sealed class AwsS3BlobClient : IS3BlobClient, IDisposable
{
    private readonly IAmazonS3 _client;
    private readonly string _bucket;

    public AwsS3BlobClient(IOptions<ArtifactStoreOptions> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var value = options.Value;
        _bucket = value.Bucket ?? throw new InvalidOperationException("Artifacts:Bucket is required for the S3 backend.");
        var config = new AmazonS3Config
        {
            ServiceURL = value.ServiceUrl,
            ForcePathStyle = true,
            AuthenticationRegion = value.Region,
        };
        var credentials = new BasicAWSCredentials(value.AccessKey, value.SecretKey);
        _client = new AmazonS3Client(credentials, config);
    }

    public async Task PutAsync(
        string key,
        Stream content,
        string contentType,
        long byteLength,
        string sha256Base64,
        CancellationToken cancellationToken = default)
    {
        var request = new PutObjectRequest
        {
            BucketName = _bucket,
            Key = key,
            InputStream = content,
            ContentType = contentType,
            AutoCloseStream = false,
            ChecksumSHA256 = sha256Base64,
        };
        request.Headers.ContentLength = byteLength;
        await _client.PutObjectAsync(request, cancellationToken).ConfigureAwait(false);
    }

    public async Task<Stream> OpenReadAsync(string key, CancellationToken cancellationToken = default)
    {
        var response = await _client.GetObjectAsync(
            new GetObjectRequest { BucketName = _bucket, Key = key },
            cancellationToken).ConfigureAwait(false);
        return new ResponseOwnedStream(response.ResponseStream, response);
    }

    public async Task CopyAsync(string sourceKey, string destinationKey, string contentType, CancellationToken cancellationToken = default)
    {
        var request = new CopyObjectRequest
        {
            SourceBucket = _bucket,
            SourceKey = sourceKey,
            DestinationBucket = _bucket,
            DestinationKey = destinationKey,
            ContentType = contentType,
            MetadataDirective = S3MetadataDirective.REPLACE,
        };
        await _client.CopyObjectAsync(request, cancellationToken).ConfigureAwait(false);
    }

    public async Task DeleteAsync(string key, CancellationToken cancellationToken = default)
    {
        await _client.DeleteObjectAsync(
            new DeleteObjectRequest { BucketName = _bucket, Key = key },
            cancellationToken).ConfigureAwait(false);
    }

    public async Task<S3BlobInfo?> HeadAsync(string key, CancellationToken cancellationToken = default)
    {
        try
        {
            var response = await _client.GetObjectMetadataAsync(
                new GetObjectMetadataRequest { BucketName = _bucket, Key = key },
                cancellationToken).ConfigureAwait(false);
            return new S3BlobInfo(response.Headers.ContentLength, response.ETag);
        }
        catch (AmazonS3Exception exception) when (exception.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    public void Dispose() => _client.Dispose();

    private sealed class ResponseOwnedStream : Stream
    {
        private readonly Stream _inner;
        private readonly IDisposable _owner;

        public ResponseOwnedStream(Stream inner, IDisposable owner)
        {
            _inner = inner;
            _owner = owner;
        }

        public override bool CanRead => _inner.CanRead;
        public override bool CanSeek => _inner.CanSeek;
        public override bool CanWrite => false;
        public override long Length => _inner.Length;
        public override long Position { get => _inner.Position; set => _inner.Position = value; }

        public override void Flush() => _inner.Flush();
        public override int Read(byte[] buffer, int offset, int count) => _inner.Read(buffer, offset, count);
        public override long Seek(long offset, SeekOrigin origin) => _inner.Seek(offset, origin);
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => _inner.ReadAsync(buffer, cancellationToken);

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _inner.Dispose();
                _owner.Dispose();
            }

            base.Dispose(disposing);
        }

        public override async ValueTask DisposeAsync()
        {
            await _inner.DisposeAsync().ConfigureAwait(false);
            _owner.Dispose();
            GC.SuppressFinalize(this);
        }
    }
}
