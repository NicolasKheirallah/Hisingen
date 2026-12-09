using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Hisingen.Domain;
using Hisingen.Persistence.Http;

namespace Hisingen.Persistence.Providers;

/// <summary>One studio render of a car.</summary>
public sealed record CarImage(byte[] Bytes, string Extension, int Angle);

/// <summary>
/// Names one render in the service's catalog by a single number: the angle for a picture with no
/// background, and 100 plus the angle for a picture with one.
/// </summary>
public static class CarRenderCode
{
    public const int OpaqueBase = 100;
    public const int Highest = 199;

    public static bool IsOpaque(int code) => code >= OpaqueBase;

    public static int Angle(int code) => IsOpaque(code) ? code - OpaqueBase : code;
}

/// <summary>
/// Reads Polestar's studio renders, as the macOS app does: a lookup on the public image service by
/// factory specification, build week and model year, then a download of the HTTPS render. The
/// lookup carries the service key from the environment and nothing about the account or the VIN.
/// </summary>
public sealed class PolestarImageClient
{
    public const string Endpoint = "https://pc-api.polestar.com/eu-north-1/mystar-public/";
    public const string ApiKeyVariable = "POLESTAR_IMAGE_API_KEY";

    /// <summary>Front three-quarter, the macOS default.</summary>
    public const int DefaultAngle = 1;

    private const int MaxMetadataBytes = 256_000;
    private const int MaxImageBytes = 8 * 1024 * 1024;

    private const string Query =
        "query GetCarImages($pno: String!, $week: String!, $year: String!, $locale: String) { "
        + "getCarImages(pno34: $pno, structureWeek: $week, modelYear: $year, locale: $locale) { "
        + "transparent { url angle } opaque { url angle } } }";

    private readonly HttpClient http;
    private readonly string? apiKey;

    public PolestarImageClient(HttpClient http, string? apiKey = null)
    {
        this.http = http ?? throw new ArgumentNullException(nameof(http));
        var configured = apiKey ?? Environment.GetEnvironmentVariable(ApiKeyVariable);
        this.apiKey = string.IsNullOrWhiteSpace(configured) ? null : configured.Trim();
    }

    /// <summary>Uses the short-lived image client from the shared policy.</summary>
    public PolestarImageClient(Func<string, HttpClient> clientFactory, string? apiKey = null)
        : this((clientFactory ?? throw new ArgumentNullException(nameof(clientFactory)))(ClientNames.Image), apiKey)
    {
    }

    /// <summary>False until a key is supplied. No key ships in the Windows source.</summary>
    public bool IsConfigured => apiKey is not null;

    /// <summary>The render for this car, or null when the car lacks the factory fields the lookup
    /// needs or the service has no picture. Transport failures throw.</summary>
    public async Task<CarImage?> FetchAsync(
        FactoryBuild build, int angle = DefaultAngle, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(build);
        var metadata = await LookupAsync(build, cancellationToken).ConfigureAwait(false);
        return metadata is null || Pick(metadata, angle) is not var (url, served)
            ? null
            : await DownloadAsync(url, served, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Every render the service lists for this car, both lists, skipping the codes
    /// <paramref name="have"/> already holds. Each download is handed to <paramref name="save"/>;
    /// one failed picture does not stop the rest. Returns every code the service listed.
    /// </summary>
    public async Task<IReadOnlyList<int>> FetchAllAsync(
        FactoryBuild build, Func<int, bool> have, Action<int, CarImage> save,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(build);
        ArgumentNullException.ThrowIfNull(have);
        ArgumentNullException.ThrowIfNull(save);
        var metadata = await LookupAsync(build, cancellationToken).ConfigureAwait(false);
        if (metadata is null)
        {
            return [];
        }

        var listed = Catalog(metadata);
        foreach (var (code, url) in listed.Take(MaxGalleryRenders))
        {
            if (have(code))
            {
                continue;
            }

            try
            {
                if (await DownloadAsync(url, CarRenderCode.Angle(code), cancellationToken)
                        .ConfigureAwait(false) is { } image)
                {
                    save(code, image);
                }
            }
            catch (HttpRequestException)
            {
                // That picture is simply absent from the gallery until a later run.
            }
        }

        return listed.Select(entry => entry.Code).ToArray();
    }

    private const int MaxGalleryRenders = 24;

    private static List<(int Code, Uri Url)> Catalog(byte[] metadata)
    {
        using var document = JsonDocument.Parse(metadata);
        var entries = new List<(int Code, Uri Url)>();
        if (!document.RootElement.TryGetProperty("data", out var data)
            || data.ValueKind != JsonValueKind.Object
            || !data.TryGetProperty("getCarImages", out var images)
            || images.ValueKind != JsonValueKind.Object)
        {
            return entries;
        }

        foreach (var (name, offset) in new[] { ("transparent", 0), ("opaque", CarRenderCode.OpaqueBase) })
        {
            foreach (var (url, angle) in Renders(images, name))
            {
                if (angle is >= 0 and < CarRenderCode.OpaqueBase && entries.All(entry => entry.Code != angle + offset))
                {
                    entries.Add((angle + offset, url));
                }
            }
        }

        return entries;
    }

    private async Task<byte[]?> LookupAsync(FactoryBuild build, CancellationToken cancellationToken)
    {
        if (apiKey is null
            || string.IsNullOrWhiteSpace(build.FactorySpecificationCode)
            || string.IsNullOrWhiteSpace(build.StructureWeek)
            || string.IsNullOrWhiteSpace(build.ModelYear))
        {
            return null;
        }

        var body = JsonSerializer.Serialize(new
        {
            query = Query,
            variables = new
            {
                pno = build.FactorySpecificationCode,
                week = build.StructureWeek,
                year = build.ModelYear,
                locale = "en-GB"
            }
        });
        using var lookup = new HttpRequestMessage(HttpMethod.Post, Endpoint)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };
        lookup.Headers.Add("x-api-key", apiKey);

        using var answer = await http
            .SendAsync(lookup, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);
        answer.EnsureSuccessStatusCode();
        return await ReadLimitedAsync(answer.Content, MaxMetadataBytes, cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task<CarImage?> DownloadAsync(Uri url, int served, CancellationToken cancellationToken)
    {
        using var download = new HttpRequestMessage(HttpMethod.Get, url);
        using var picture = await http
            .SendAsync(download, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);
        picture.EnsureSuccessStatusCode();
        var extension = picture.Content.Headers.ContentType?.MediaType?.ToLowerInvariant() switch
        {
            "image/png" => ".png",
            "image/jpeg" => ".jpg",
            "image/webp" => ".webp",
            _ => null
        };
        if (extension is null)
        {
            return null;
        }

        var bytes = await ReadLimitedAsync(picture.Content, MaxImageBytes, cancellationToken)
            .ConfigureAwait(false);
        return bytes is { Length: > 0 } ? new CarImage(bytes, extension, served) : null;
    }

    /// <summary>Transparent renders first, then opaque ones; within them the wanted angle, then
    /// front three-quarter, then side, then whatever there is. Only HTTPS addresses qualify.</summary>
    private static (Uri Url, int Angle)? Pick(byte[] metadata, int angle)
    {
        using var document = JsonDocument.Parse(metadata);
        if (!document.RootElement.TryGetProperty("data", out var data)
            || data.ValueKind != JsonValueKind.Object
            || !data.TryGetProperty("getCarImages", out var images)
            || images.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        if (CarRenderCode.IsOpaque(angle))
        {
            // A picture with a background is only ever chosen by its exact angle.
            foreach (var render in Renders(images, "opaque"))
            {
                if (render.Angle == CarRenderCode.Angle(angle))
                {
                    return render;
                }
            }

            angle = DefaultAngle;
        }

        var pool = Renders(images, "transparent");
        if (pool.Count == 0)
        {
            pool = Renders(images, "opaque");
        }

        foreach (var wanted in new[] { angle, DefaultAngle, 0 })
        {
            foreach (var render in pool)
            {
                if (render.Angle == wanted)
                {
                    return render;
                }
            }
        }

        return pool.Count > 0 ? pool[0] : null;
    }

    private static List<(Uri Url, int Angle)> Renders(JsonElement images, string name)
    {
        var renders = new List<(Uri, int)>();
        if (!images.TryGetProperty(name, out var list) || list.ValueKind != JsonValueKind.Array)
        {
            return renders;
        }

        foreach (var entry in list.EnumerateArray())
        {
            if (entry.ValueKind == JsonValueKind.Object
                && entry.TryGetProperty("url", out var url)
                && url.ValueKind == JsonValueKind.String
                && Uri.TryCreate(url.GetString(), UriKind.Absolute, out var address)
                && address.Scheme == Uri.UriSchemeHttps)
            {
                var angle = entry.TryGetProperty("angle", out var value)
                    && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number)
                        ? number : -1;
                renders.Add((address, angle));
            }
        }

        return renders;
    }

    private static async Task<byte[]?> ReadLimitedAsync(
        HttpContent content, int limit, CancellationToken cancellationToken)
    {
        if (content.Headers.ContentLength > limit)
        {
            return null;
        }

        await using var stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        int read;
        while ((read = await stream.ReadAsync(chunk, cancellationToken).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + read > limit)
            {
                return null;
            }

            buffer.Write(chunk, 0, read);
        }

        return buffer.ToArray();
    }
}

/// <summary>Keeps one render per car on disk. File names are a hash, so no VIN reaches a path.</summary>
public sealed class VehicleImageCache
{
    private static readonly string[] Extensions = [".png", ".jpg", ".webp"];
    private readonly string directory;

    public VehicleImageCache(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        this.directory = directory;
    }

    /// <summary>The stored render for the wanted angle, or null when that angle was never fetched.
    /// A file saved before angles were kept apart counts as the default angle.</summary>
    public string? Find(string vin, int angle = PolestarImageClient.DefaultAngle) =>
        FindNamed(Name(vin, angle))
        ?? (angle == PolestarImageClient.DefaultAngle ? FindNamed(Name(vin)) : null);

    /// <summary>The wanted angle if stored, else any stored render of this car.</summary>
    public string? FindAny(string vin, int angle) =>
        Find(vin, angle)
        ?? Find(vin)
        ?? List(vin).Select(entry => entry.Path).FirstOrDefault();

    /// <summary>Every stored render of this car, by catalog code.</summary>
    public IReadOnlyList<(int Code, string Path)> List(string vin) => Enumerable
        .Range(0, CarRenderCode.Highest + 1)
        .Select(code => (Code: code, Path: Find(vin, code)))
        .Where(entry => entry.Path is not null)
        .Select(entry => (entry.Code, entry.Path!))
        .ToArray();

    private string? FindNamed(string name) => Extensions
        .Select(extension => Path.Combine(directory, name + extension))
        .FirstOrDefault(File.Exists);

    public string Save(string vin, CarImage image, int angle = PolestarImageClient.DefaultAngle)
    {
        ArgumentNullException.ThrowIfNull(image);
        if (!Extensions.Contains(image.Extension))
        {
            throw new ArgumentException("Unsupported image type.", nameof(image));
        }

        Directory.CreateDirectory(directory);
        // Kept under the angle asked for, even when the service answered with a fallback angle.
        var path = Path.Combine(directory, Name(vin, angle) + image.Extension);
        var temporary = path + ".tmp";
        File.WriteAllBytes(temporary, image.Bytes);
        File.Move(temporary, path, overwrite: true);
        return path;
    }

    public void Remove(string vin)
    {
        for (var angle = 0; angle <= CarRenderCode.Highest; angle++)
        {
            while (Find(vin, angle) is { } path)
            {
                File.Delete(path);
            }
        }
    }

    /// <summary>
    /// Deletes every cached render and any half-written file. Only the cache's own extensions are
    /// touched, so a misconfigured folder cannot take unrelated documents with it.
    /// </summary>
    public int RemoveAll()
    {
        if (!Directory.Exists(directory))
        {
            return 0;
        }

        var removed = 0;
        foreach (var path in Directory.EnumerateFiles(directory))
        {
            var extension = Path.GetExtension(path);
            if (!Extensions.Contains(extension, StringComparer.OrdinalIgnoreCase)
                && !string.Equals(extension, ".tmp", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            File.Delete(path);
            removed++;
        }

        return removed;
    }

    private static string Name(string vin, int angle) => Name(vin) + "-" + angle;

    private static string Name(string vin)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(vin);
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(vin.Trim().ToUpperInvariant()));
        return Convert.ToHexStringLower(hash)[..32];
    }
}
