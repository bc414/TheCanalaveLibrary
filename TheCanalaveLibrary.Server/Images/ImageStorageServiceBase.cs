using System.Diagnostics;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Server;

/// <summary>
/// The provider-independent half of <see cref="IImageStorageService"/>, so the span, tag, metric
/// and log shape around a save or delete is written once for every provider: the shared upload
/// hardening (<see cref="ImageUploadProcessor"/>), the key (<see cref="ImageUploadRules.BuildKey"/>)
/// and the no-op on a value this service family never produced. A provider supplies only where
/// the bytes go.
/// </summary>
public abstract class ImageStorageServiceBase(ImageUploadProcessor processor, ILogger logger) : IImageStorageService
{
    protected ILogger Logger => logger;

    /// <summary>The <c>canalave.image.provider</c> tag and metric value.</summary>
    protected abstract string Provider { get; }

    /// <summary>Writes the processed image under <paramref name="key"/>; returns the stored size in bytes.</summary>
    protected abstract Task<long> StoreAsync(string key, ProcessedImage processed);

    /// <summary>Deletes the blob under <paramref name="key"/>, a no-op when there is none.</summary>
    protected abstract Task DeleteKeyAsync(string key, Activity? activity);

    public abstract IAsyncEnumerable<StoredImage> EnumerateAsync(CancellationToken cancellationToken = default);

    public async Task<string> SaveAsync(Stream content, string contentType, ImageKind kind, int ownerId)
    {
        // Custom span: no auto-instrument names one image save as a unit — filesystem I/O is
        // invisible to all of them, and HttpClient sees only S3's raw PUT (logging.md §"Custom
        // Instrumentation").
        using Activity? activity = CanalaveTelemetry.ImageStorage.Source.StartActivity("ImageStorage.Save");
        activity?.SetTag("canalave.image.provider", Provider);
        activity?.SetTag("canalave.image.kind", kind.ToString());

        try
        {
            // Sniff + re-encode + size/dimension caps — the shared hardening step; never write
            // caller-supplied bytes (security.md "Upload Content Pipeline"). The stored
            // extension follows the SNIFFED format, not the browser's claimed content type.
            using ProcessedImage processed = await processor.ProcessAsync(content, contentType);

            string key = ImageUploadRules.BuildKey(kind, ownerId, processed.Extension);
            long sizeBytes = await StoreAsync(key, processed);

            activity?.SetTag("canalave.image.size_bytes", sizeBytes);
            CanalaveTelemetry.ImageStorage.RecordUpload(kind, Provider, sizeBytes);
            logger.LogInformation(
                "Saved {ImageKind} image {ImageKey} ({SizeBytes} bytes) to {ImageProvider} storage",
                kind, key, sizeBytes, Provider);

            // Host-relative — never a full URL (spec §3.17 explicitly rejected storing one).
            return ImageUploadRules.UploadsPrefix + key;
        }
        catch (Exception ex)
        {
            // Recorded on the span; not logged here — the exception propagates and is logged
            // (with this scope's trace context) wherever it surfaces (logging.md: no double-log).
            activity?.AddException(ex);
            activity?.SetStatus(ActivityStatusCode.Error, ex.Message);
            throw;
        }
    }

    public async Task DeleteAsync(string relativePath)
    {
        using Activity? activity = CanalaveTelemetry.ImageStorage.Source.StartActivity("ImageStorage.Delete");
        activity?.SetTag("canalave.image.provider", Provider);

        // TryExtractKey rejects non-/uploads/ values and any ".." traversal segment.
        string? key = ImageUploadRules.TryExtractKey(relativePath);
        if (key is null)
        {
            // Not a value this service family produced — no-op, per the interface contract. Still
            // a data-shape surprise worth a trace (a stored URL nothing here wrote).
            logger.LogWarning(
                "Image delete no-op: {ImagePath} is not an uploads key this service family produces",
                relativePath);
            activity?.SetTag("canalave.image.delete_noop", true);
            return;
        }

        try
        {
            await DeleteKeyAsync(key, activity);
        }
        catch (Exception ex)
        {
            activity?.AddException(ex);
            activity?.SetStatus(ActivityStatusCode.Error, ex.Message);
            throw;
        }
    }
}
