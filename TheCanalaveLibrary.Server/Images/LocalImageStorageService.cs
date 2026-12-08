using System.Diagnostics;
using System.Runtime.CompilerServices;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Server;

/// <summary>
/// Filesystem implementation of <see cref="IImageStorageService"/> — writes under
/// <c>wwwroot/uploads/</c>, served directly by <c>UseStaticFiles()</c>. Returns a host-relative URL
/// (e.g. <c>/uploads/stories/5/cover-{uuid}.jpg</c>) that resolves against whatever origin the app
/// is running on. The default provider
/// (<c>ImageStorage:Provider</c> = <c>Local</c>); <c>S3ImageStorageService</c> is the S3-compatible
/// alternative (Garage in dev via Aspire, Cloudflare R2 in prod) behind this same interface.
/// Validation rules and key convention are shared via <see cref="ImageUploadRules"/> so stored
/// paths stay interchangeable across implementations.
/// </summary>
public class LocalImageStorageService(
    IWebHostEnvironment env,
    ImageUploadProcessor processor,
    ILogger<LocalImageStorageService> logger) : ImageStorageServiceBase(processor, logger)
{
    protected override string Provider => "local";

    protected override async Task<long> StoreAsync(string key, ProcessedImage processed)
    {
        string fullPath = Path.Combine(env.WebRootPath, "uploads", key.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);

        await using FileStream fileStream = File.Create(fullPath);
        await processed.Content.CopyToAsync(fileStream);
        return fileStream.Length;
    }

    protected override Task DeleteKeyAsync(string key, Activity? activity)
    {
        string uploadsRoot = Path.GetFullPath(Path.Combine(env.WebRootPath, "uploads"));
        string fullPath = Path.GetFullPath(Path.Combine(uploadsRoot, key.Replace('/', Path.DirectorySeparatorChar)));

        // Belt-and-suspenders: even with TryExtractKey's segment validation, never delete outside uploads/.
        if (!fullPath.StartsWith(uploadsRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            Logger.LogWarning(
                "Image delete no-op: {ImagePath} resolved outside the uploads root", ImageUploadRules.UploadsPrefix + key);
            activity?.SetTag("canalave.image.delete_noop", true);
            return Task.CompletedTask;
        }

        if (File.Exists(fullPath))
        {
            File.Delete(fullPath);
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// Walks <c>{WebRootPath}/uploads/stories/</c> and <c>…/users/</c> lazily (never the rest of
    /// uploads/, never wwwroot) and yields each file as its stored <c>/uploads/…</c> path with its
    /// last-write time. A file deleted mid-walk is skipped, not reported. No span: the orphan sweep's
    /// span covers the walk (owner ruling).
    /// </summary>
    public override async IAsyncEnumerable<StoredImage> EnumerateAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        string uploadsRoot = Path.GetFullPath(Path.Combine(env.WebRootPath, "uploads"));
        EnumerationOptions walk = new() { RecurseSubdirectories = true, IgnoreInaccessible = true };

        foreach (string prefix in ImageUploadRules.KeyPrefixes)
        {
            // Yield the thread between prefixes: the walk is synchronous file-system I/O.
            await Task.Yield();

            string prefixDir = Path.Combine(uploadsRoot, prefix.TrimEnd('/'));
            if (!Directory.Exists(prefixDir)) continue;

            foreach (string file in Directory.EnumerateFiles(prefixDir, "*", walk))
            {
                cancellationToken.ThrowIfCancellationRequested();

                // FileInfo, not File.GetLastWriteTimeUtc: on a vanished file the latter returns
                // 1601-01-01, which would read as an ancient blob instead of a missing one.
                FileInfo info = new(file);
                if (!info.Exists) continue;

                string relative = Path.GetRelativePath(uploadsRoot, file).Replace(Path.DirectorySeparatorChar, '/');
                yield return new StoredImage(ImageUploadRules.UploadsPrefix + relative, info.LastWriteTimeUtc);
            }
        }
    }
}
