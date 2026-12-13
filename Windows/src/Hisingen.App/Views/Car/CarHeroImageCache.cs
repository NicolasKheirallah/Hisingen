using System.IO;

namespace Hisingen.App.Views.Car;

/// <summary>
/// Resolves the hero image to a local file for the clipboard, save picker and launcher. The
/// provider's pictures are HTTPS and have no local file, so each one is downloaded once into a
/// bounded temp file. A file URI is already local and is returned as-is. The cache is bounded by
/// file count and total bytes; inserting past either limit evicts the oldest file first.
/// </summary>
public sealed class CarHeroImageCache
{
    /// <summary>Enough for a full-size studio render; a response above this is not accepted.</summary>
    public const long MaxBytes = 16 * 1024 * 1024;

    /// <summary>At most this many downloaded hero files are kept on disk at once.</summary>
    public const int MaxCachedFiles = 32;

    /// <summary>At most this many combined bytes of downloaded hero files are kept on disk.</summary>
    public const long MaxCachedBytes = 64 * 1024 * 1024;

    private readonly Func<Uri, Task<byte[]>> download;
    private readonly string directory;
    private readonly int maxCachedFiles;
    private readonly long maxCachedBytes;
    private readonly Dictionary<Uri, string> resolved = new();
    private readonly Dictionary<Uri, long> sizes = new();
    private readonly List<Uri> insertionOrder = [];
    private readonly object gate = new();
    private long cachedBytes;

    public CarHeroImageCache(
        Func<Uri, Task<byte[]>> download,
        string? directory = null,
        int maxCachedFiles = MaxCachedFiles,
        long maxCachedBytes = MaxCachedBytes)
    {
        ArgumentNullException.ThrowIfNull(download);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxCachedFiles, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxCachedBytes, 1);
        this.download = download;
        this.directory = directory ?? Path.Combine(Path.GetTempPath(), "Hisingen", "hero-images");
        this.maxCachedFiles = maxCachedFiles;
        this.maxCachedBytes = maxCachedBytes;
    }

    /// <summary>
    /// The local path for the image, or null when it cannot be used. HTTPS downloads are capped
    /// and written once per URI; failures are returned, not cached, so a later action can retry.
    /// </summary>
    public async Task<string?> ResolveAsync(Uri uri)
    {
        ArgumentNullException.ThrowIfNull(uri);
        if (!uri.IsAbsoluteUri)
        {
            return null;
        }

        if (uri.IsFile)
        {
            return uri.LocalPath;
        }

        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        lock (gate)
        {
            if (resolved.TryGetValue(uri, out var cached))
            {
                if (File.Exists(cached))
                {
                    return cached;
                }

                RemoveTrackedLocked(uri, deleteFile: false);
            }
        }

        var bytes = await download(uri).ConfigureAwait(false);
        if (bytes.Length == 0 || bytes.LongLength > MaxBytes)
        {
            return null;
        }

        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, $"hero-{Guid.NewGuid():N}{ExtensionOf(uri)}");
        await File.WriteAllBytesAsync(path, bytes).ConfigureAwait(false);
        lock (gate)
        {
            if (resolved.ContainsKey(uri))
            {
                RemoveTrackedLocked(uri, deleteFile: true);
            }

            resolved[uri] = path;
            sizes[uri] = bytes.LongLength;
            cachedBytes += bytes.LongLength;
            insertionOrder.Add(uri);
            EvictLocked(exempt: uri);
            PruneDirectoryLocked(exemptPath: path);
        }

        return path;
    }

    /// <summary>Deletes oldest tracked files until both bounds hold. The just-inserted URI is
    /// exempt: its path is the return value, so evicting it would hand back a deleted file.</summary>
    private void EvictLocked(Uri exempt)
    {
        while (insertionOrder.Count > 0
            && (insertionOrder.Count > maxCachedFiles || cachedBytes > maxCachedBytes))
        {
            var oldest = insertionOrder[0];
            if (oldest == exempt)
            {
                break;
            }

            RemoveTrackedLocked(oldest, deleteFile: true);
        }
    }

    /// <summary>Also sweeps hero files this instance did not write (an earlier session landed in
    /// the same temp directory), oldest first, so the on-disk total stays bounded across runs.</summary>
    private void PruneDirectoryLocked(string exemptPath)
    {
        try
        {
            if (!Directory.Exists(directory))
            {
                return;
            }

            var files = new List<(string Path, long Length, DateTime LastWriteTimeUtc)>();
            foreach (var path in Directory.EnumerateFiles(directory, "hero-*"))
            {
                try
                {
                    var info = new FileInfo(path);
                    files.Add((path, info.Length, info.LastWriteTimeUtc));
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    // A file removed concurrently is already gone; skip it.
                }
            }

            files.Sort((left, right) => left.LastWriteTimeUtc.CompareTo(right.LastWriteTimeUtc));
            var totalBytes = files.Sum(file => file.Length);
            var remaining = files.Count;
            foreach (var file in files)
            {
                if (remaining <= maxCachedFiles && totalBytes <= maxCachedBytes)
                {
                    break;
                }

                if (string.Equals(file.Path, exemptPath, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                try
                {
                    File.Delete(file.Path);
                    remaining--;
                    totalBytes -= file.Length;
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    // Best effort: an undeletable file is retried on the next insert.
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Pruning must not fail a resolution that already produced its file.
        }
    }

    private void RemoveTrackedLocked(Uri uri, bool deleteFile)
    {
        if (resolved.Remove(uri, out var path))
        {
            if (sizes.Remove(uri, out var length))
            {
                cachedBytes -= length;
            }

            insertionOrder.Remove(uri);
            if (deleteFile)
            {
                try
                {
                    File.Delete(path);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    // The entry is untracked either way; a later prune retries the file.
                }
            }
        }
    }

    private static string ExtensionOf(Uri uri)
    {
        var extension = Path.GetExtension(uri.AbsolutePath).ToLowerInvariant();
        return extension is ".jpg" or ".jpeg" or ".png" or ".webp" or ".gif" or ".bmp"
            ? extension
            : ".png";
    }
}
