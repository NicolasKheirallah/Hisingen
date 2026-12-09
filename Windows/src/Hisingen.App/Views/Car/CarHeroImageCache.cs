using System.IO;

namespace Hisingen.App.Views.Car;

/// <summary>
/// Resolves the hero image to a local file for the clipboard, save picker and launcher. The
/// provider's pictures are HTTPS and have no local file, so each one is downloaded once into a
/// bounded temp file. A file URI is already local and is returned as-is.
/// </summary>
public sealed class CarHeroImageCache
{
    /// <summary>Enough for a full-size studio render; a response above this is not accepted.</summary>
    public const long MaxBytes = 16 * 1024 * 1024;

    private readonly Func<Uri, Task<byte[]>> download;
    private readonly string directory;
    private readonly Dictionary<Uri, string> resolved = new();

    public CarHeroImageCache(Func<Uri, Task<byte[]>> download, string? directory = null)
    {
        ArgumentNullException.ThrowIfNull(download);
        this.download = download;
        this.directory = directory ?? Path.Combine(Path.GetTempPath(), "Hisingen", "hero-images");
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

        if (resolved.TryGetValue(uri, out var cached) && File.Exists(cached))
        {
            return cached;
        }

        var bytes = await download(uri).ConfigureAwait(false);
        if (bytes.Length == 0 || bytes.LongLength > MaxBytes)
        {
            return null;
        }

        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, $"hero-{Guid.NewGuid():N}{ExtensionOf(uri)}");
        await File.WriteAllBytesAsync(path, bytes).ConfigureAwait(false);
        resolved[uri] = path;
        return path;
    }

    private static string ExtensionOf(Uri uri)
    {
        var extension = Path.GetExtension(uri.AbsolutePath).ToLowerInvariant();
        return extension is ".jpg" or ".jpeg" or ".png" or ".webp" or ".gif" or ".bmp"
            ? extension
            : ".png";
    }
}
