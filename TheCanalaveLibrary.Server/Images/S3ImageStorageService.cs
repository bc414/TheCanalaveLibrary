using System.Diagnostics;
using System.Runtime.CompilerServices;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using Microsoft.Extensions.Options;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Server;

/// <summary>
/// S3-compatible implementation of <see cref="IImageStorageService"/> — one implementation, two
/// endpoints: Garage in dev (via Aspire), Cloudflare R2 in production (spec §3.17's "same AWS SDK
/// code, different endpoint config", with the wire-format constraints below that make that claim
/// actually hold). Bucket keys follow <see cref="ImageUploadRules.BuildKey"/>; the returned stored
/// value is <c>/uploads/{key}</c> — identical in shape to <see cref="LocalImageStorageService"/>'s,
/// so entity rows never care which provider wrote them. In S3 mode those URLs are served by the
/// <c>/uploads/{**key}</c> endpoint (ImageEndpoints.cs).
///
/// <b>R2 interchangeability constraints (verified 2026-07-05):</b>
/// <list type="bullet">
/// <item><c>UseChunkEncoding = false</c> on every upload — R2 does not implement SigV4 streaming
/// (aws-chunked) payloads, which the SDK otherwise emits by default; unchunked signed payloads
/// work on both R2 and Garage, over both http and https.</item>
/// <item><c>RequestChecksumCalculation/ResponseChecksumValidation = WHEN_REQUIRED</c> — opts out
/// of the SDK v4 "default integrity protections" trailers; keeps one deterministic wire format
/// across providers (Garage ≥ 2.0 would tolerate the defaults; R2's support is header-only).</item>
/// <item><c>ForcePathStyle = true</c> — required for Garage on localhost, harmless on R2.</item>
/// </list>
/// </summary>
public class S3ImageStorageService(
    IAmazonS3 s3,
    IOptions<S3ImageStorageOptions> options,
    ImageUploadProcessor processor,
    ILogger<S3ImageStorageService> logger) : ImageStorageServiceBase(processor, logger)
{
    protected override string Provider => "s3";

    /// <summary>
    /// Builds the one client configuration that works against both Garage and R2. Static and
    /// public so Program.cs (DI singleton) and the integration-test fixture construct byte-for-byte
    /// the same client the app runs — the interchangeability constraints live in exactly one place.
    /// </summary>
    public static AmazonS3Client CreateClient(S3ImageStorageOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.ServiceUrl) ||
            string.IsNullOrWhiteSpace(options.AccessKey) ||
            string.IsNullOrWhiteSpace(options.SecretKey) ||
            string.IsNullOrWhiteSpace(options.BucketName))
        {
            throw new InvalidOperationException(
                $"ImageStorage:Provider is 'S3' but '{S3ImageStorageOptions.SectionName}' is incomplete — " +
                "ServiceUrl, AccessKey, SecretKey, and BucketName are all required.");
        }

        return new AmazonS3Client(
            new BasicAWSCredentials(options.AccessKey, options.SecretKey),
            new AmazonS3Config
            {
                ServiceURL = options.ServiceUrl,
                AuthenticationRegion = options.Region,
                ForcePathStyle = true,
                RequestChecksumCalculation = RequestChecksumCalculation.WHEN_REQUIRED,
                ResponseChecksumValidation = ResponseChecksumValidation.WHEN_REQUIRED,
            });
    }

    protected override async Task<long> StoreAsync(string key, ProcessedImage processed)
    {
        // The processed buffer is seekable with a fixed size, which the unchunked signed payload
        // needs up front. The object ContentType follows the SNIFFED format.
        await s3.PutObjectAsync(new PutObjectRequest
        {
            BucketName = options.Value.BucketName,
            Key = key,
            InputStream = processed.Content,
            ContentType = processed.ContentType,
            AutoCloseStream = false,       // the caller's using block owns the buffer
            UseChunkEncoding = false,      // R2: no SigV4 streaming — see class doc
        });
        return processed.Content.Length;
    }

    // S3 DeleteObject is idempotent: deleting a nonexistent key succeeds (204), which matches the
    // interface's "no-ops if not found" contract without a HEAD round-trip.
    protected override Task DeleteKeyAsync(string key, Activity? activity) =>
        s3.DeleteObjectAsync(options.Value.BucketName, key);

    /// <summary>
    /// Pages <c>ListObjectsV2</c> once per upload prefix (<see cref="ImageUploadRules.KeyPrefixes"/>,
    /// never the whole bucket: sprites may share it) at <see cref="S3ImageStorageOptions.ListPageSize"/>
    /// keys a page, following the continuation token until the listing is no longer truncated. No span:
    /// the orphan sweep's span covers the listing (owner ruling).
    /// </summary>
    public override async IAsyncEnumerable<StoredImage> EnumerateAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        foreach (string prefix in ImageUploadRules.KeyPrefixes)
        {
            string? continuationToken = null;
            do
            {
                ListObjectsV2Response page = await s3.ListObjectsV2Async(new ListObjectsV2Request
                {
                    BucketName = options.Value.BucketName,
                    Prefix = prefix,
                    MaxKeys = options.Value.ListPageSize,
                    ContinuationToken = continuationToken,
                }, cancellationToken);

                // AWSSDK.S3 v4 leaves collections null when a page is empty, and makes IsTruncated
                // and LastModified nullable.
                foreach (S3Object obj in page.S3Objects ?? [])
                {
                    // An unknown age reads as "just written", so the sweep's grace window skips it
                    // (fail-safe: never delete a blob whose age the store did not report).
                    DateTime lastModifiedUtc = obj.LastModified is DateTime reported
                        ? reported.ToUniversalTime()
                        : DateTime.UtcNow;
                    yield return new StoredImage(ImageUploadRules.UploadsPrefix + obj.Key, lastModifiedUtc);
                }

                continuationToken = page.IsTruncated == true ? page.NextContinuationToken : null;
            }
            while (continuationToken is not null);
        }
    }
}
