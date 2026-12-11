using System.Net;
using System.Security.Cryptography;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using Microsoft.Extensions.Logging;
using SmartSolar.Modules.Files;

namespace SmartSolar.Infrastructure.Storage;

/// <summary>
/// Server-side S3 object access (Business V3): writes the finalized contract PDF with a SHA-256 checksum S3 verifies, and reads signature images to embed them.
/// Only the configured buckets; bounded reads; no client-supplied URL is ever followed. Errors are logged without contents or credentials.
/// </summary>
public sealed class S3ServerStorageObjects : IServerStorageObjects, IDisposable
{
    private readonly IAmazonS3 _s3;
    private readonly StorageOptions _options;
    private readonly ILogger<S3ServerStorageObjects> _logger;

    public S3ServerStorageObjects(StorageOptions options, ILogger<S3ServerStorageObjects> logger)
    {
        _s3 = S3StorageObjectVerifier.CreateClient(options.S3);
        _options = options;
        _logger = logger;
    }

    public bool IsEnabled => true;

    public async Task<StorageObjectLocation> PutAsync(string bucket, string objectKey, byte[] content, string contentType, CancellationToken cancellationToken)
    {
        if (!_options.Buckets().Contains(bucket)) throw new InvalidOperationException("Bucket is not allowed.");
        using var body = new MemoryStream(content, writable: false);
        var response = await _s3.PutObjectAsync(new PutObjectRequest
        {
            BucketName = bucket, Key = objectKey, InputStream = body, ContentType = contentType, ChecksumAlgorithm = ChecksumAlgorithm.SHA256,
            ChecksumSHA256 = Convert.ToBase64String(SHA256.HashData(content)),
        }, cancellationToken);
        return new StorageObjectLocation(bucket, objectKey, string.IsNullOrEmpty(response.VersionId) || response.VersionId == "null" ? null : response.VersionId);
    }

    public async Task<byte[]?> GetAsync(StorageObjectLocation location, long maxBytes, CancellationToken cancellationToken)
    {
        if (!_options.Buckets().Contains(location.Bucket)) return null;
        try
        {
            using var response = await _s3.GetObjectAsync(new GetObjectRequest { BucketName = location.Bucket, Key = location.ObjectKey, VersionId = location.VersionId },
                cancellationToken);
            if (response.ContentLength > maxBytes) return null;
            using var buffer = new MemoryStream();
            await response.ResponseStream.CopyToAsync(buffer, cancellationToken);
            return buffer.Length > maxBytes ? null : buffer.ToArray();
        }
        catch (AmazonS3Exception ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
        catch (Exception ex) when (ex is AmazonServiceException or AmazonClientException or HttpRequestException && !cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning("Server-side storage read failed ({ExceptionType}).", ex.GetType().Name);
            return null;
        }
    }

    public async Task DeleteAsync(StorageObjectLocation location, CancellationToken cancellationToken)
    {
        if (!_options.Buckets().Contains(location.Bucket)) return;
        await _s3.DeleteObjectAsync(new DeleteObjectRequest { BucketName = location.Bucket, Key = location.ObjectKey, VersionId = location.VersionId }, cancellationToken);
    }

    public void Dispose() => _s3.Dispose();
}

/// <summary>Storage disabled: nothing can be written or read server-side (generation stays FAILED with STORAGE_NOT_CONFIGURED).</summary>
public sealed class DisabledServerStorageObjects : IServerStorageObjects
{
    public bool IsEnabled => false;

    public Task<StorageObjectLocation> PutAsync(string bucket, string objectKey, byte[] content, string contentType, CancellationToken cancellationToken)
        => throw new InvalidOperationException("File storage is not configured.");

    public Task<byte[]?> GetAsync(StorageObjectLocation location, long maxBytes, CancellationToken cancellationToken) => Task.FromResult<byte[]?>(null);

    public Task DeleteAsync(StorageObjectLocation location, CancellationToken cancellationToken) => Task.CompletedTask;
}
