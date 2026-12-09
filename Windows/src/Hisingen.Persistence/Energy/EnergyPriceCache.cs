using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Hisingen.Persistence.Energy;

/// <summary>The cache names one provider row, never a UI label.</summary>
public static class EnergyPriceKinds
{
    public const string SwedishSpot = "sv-spot";
    public const string EuropeanSpot = "eu-spot";
    public const string Tibber = "tibber";
}

/// <summary>One durable price series with the identity it belongs to. CheckedAt is when the
/// series was last verified with the provider; the slots keep their own starts and ends.</summary>
public sealed record EnergyPriceSeries(
    string Kind,
    string Identity,
    string? Currency,
    DateTimeOffset CheckedAt,
    IReadOnlyList<PriceSlot> Slots)
{
    /// <summary>True only when a finite slot actually covers the instant. An old series remains
    /// useful for backfill, but it is never treated as the current price.</summary>
    public bool Covers(DateTimeOffset at) =>
        Slots.Any(slot => slot.Start <= at && slot.End > at && double.IsFinite(slot.SekPerKwh));
}

/// <summary>
/// The disk half of the planner's price cache. Each series is keyed by its provider, zone or home
/// and a non-secret token fingerprint, so a new token or zone cannot read an earlier answer. The
/// file is bounded, validated on read, replaced atomically, and ignored as a whole when malformed.
/// </summary>
public sealed class EnergyPriceCache
{
    private const int Version = 1;
    private const int MaximumSeries = 16;
    private const int MaximumSlots = 10_000;
    private const long MaximumBytes = 4 * 1024 * 1024;
    private static readonly TimeSpan MaximumAge = TimeSpan.FromDays(7);
    private static readonly TimeSpan PruneAge = TimeSpan.FromDays(30);
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private readonly string filePath;
    private readonly Func<DateTimeOffset> now;
    private readonly object gate = new();

    public EnergyPriceCache(string filePath, Func<DateTimeOffset>? now = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        this.filePath = filePath;
        this.now = now ?? (() => DateTimeOffset.UtcNow);
    }

    public string FilePath => filePath;

    /// <summary>The stored series only when its kind, identity and currency match and it was
    /// checked within the last seven days. Everything else is a miss.</summary>
    public EnergyPriceSeries? Read(string kind, string identity, string? currency = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(kind);
        ArgumentException.ThrowIfNullOrWhiteSpace(identity);
        lock (gate)
        {
            var document = Load();
            if (document is null)
            {
                return null;
            }

            var saved = document.Series.FirstOrDefault(series =>
                string.Equals(series.Kind, kind, StringComparison.Ordinal)
                && string.Equals(series.Identity, identity, StringComparison.Ordinal));
            if (saved is null
                || (currency is not null
                    && !string.Equals(saved.Currency, currency, StringComparison.OrdinalIgnoreCase)))
            {
                return null;
            }

            var age = now() - saved.CheckedAt;
            return age >= TimeSpan.FromMinutes(-5) && age <= MaximumAge
                ? ToSeries(saved)
                : null;
        }
    }

    public void Write(EnergyPriceSeries series)
    {
        ArgumentNullException.ThrowIfNull(series);
        ArgumentException.ThrowIfNullOrWhiteSpace(series.Kind);
        ArgumentException.ThrowIfNullOrWhiteSpace(series.Identity);
        lock (gate)
        {
            var document = Load() ?? new Document(Version, []);
            var kept = document.Series
                .Where(saved => !(string.Equals(saved.Kind, series.Kind, StringComparison.Ordinal)
                    && string.Equals(saved.Identity, series.Identity, StringComparison.Ordinal)))
                .Where(saved => now() - saved.CheckedAt <= PruneAge)
                .Append(ToStored(series))
                .OrderByDescending(saved => saved.CheckedAt)
                .Take(MaximumSeries)
                .ToArray();
            Save(new Document(Version, kept));
        }
    }

    public void ClearKind(string kind)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(kind);
        lock (gate)
        {
            var document = Load();
            if (document is null)
            {
                return;
            }

            var kept = document.Series
                .Where(series => !string.Equals(series.Kind, kind, StringComparison.Ordinal))
                .ToArray();
            if (kept.Length == 0)
            {
                Delete();
            }
            else
            {
                Save(new Document(Version, kept));
            }
        }
    }

    public void Clear()
    {
        lock (gate)
        {
            Delete();
        }
    }

    /// <summary>A non-secret stable key for one provider identity and token. The token itself is
    /// never written; only its SHA-256 digest enters the cache key.</summary>
    public static string Identity(string key, string token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        return key.Trim() + "|" + TokenFingerprint(token);
    }

    public static string TokenFingerprint(string token)
    {
        ArgumentNullException.ThrowIfNull(token);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
    }

    private Document? Load()
    {
        try
        {
            if (!File.Exists(filePath))
            {
                return null;
            }

            var info = new FileInfo(filePath);
            if (info.Length is <= 0 or > MaximumBytes)
            {
                return null;
            }

            var document = JsonSerializer.Deserialize<Document>(File.ReadAllBytes(filePath), Json);
            if (document is null || document.Version != Version || document.Series is null
                || document.Series.Count > MaximumSeries)
            {
                return null;
            }

            foreach (var series in document.Series)
            {
                if (!Valid(series))
                {
                    return null;
                }
            }

            return document;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or JsonException or NotSupportedException)
        {
            return null;
        }
    }

    private static bool Valid(StoredSeries? series) =>
        series is not null
        && !string.IsNullOrWhiteSpace(series.Kind) && series.Kind.Length <= 64
        && !string.IsNullOrWhiteSpace(series.Identity) && series.Identity.Length <= 256
        && (series.Currency is null || series.Currency.Length is >= 3 and <= 8)
        && series.CheckedAt > DateTimeOffset.UnixEpoch
        && series.Slots is { Count: <= MaximumSlots }
        && series.Slots.All(slot => slot is not null && slot.End > slot.Start
            && double.IsFinite(slot.Price)
            && slot.Source is { Length: <= 256 });

    private void Save(Document document)
    {
        var directory = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var bytes = JsonSerializer.SerializeToUtf8Bytes(document, Json);
        if (bytes.Length > MaximumBytes)
        {
            throw new IOException("The energy price cache would exceed its size bound.");
        }

        var temporary = filePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temporary, bytes);
            File.Move(temporary, filePath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary))
            {
                try
                {
                    File.Delete(temporary);
                }
                catch (IOException)
                {
                }
            }
        }
    }

    private void Delete()
    {
        try
        {
            if (File.Exists(filePath))
            {
                File.Delete(filePath);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static EnergyPriceSeries ToSeries(StoredSeries series) => new(
        series.Kind, series.Identity, series.Currency, series.CheckedAt,
        series.Slots.Select(slot => new PriceSlot(
            slot.Start, slot.End, slot.Price,
            slot.Level is >= 0 and <= 4 ? (PriceLevel)slot.Level : null,
            slot.Source)).ToArray());

    private static StoredSeries ToStored(EnergyPriceSeries series) => new(
        series.Kind, series.Identity, series.Currency, series.CheckedAt,
        series.Slots.Where(slot => slot.End > slot.Start && double.IsFinite(slot.SekPerKwh))
            .Take(MaximumSlots)
            .Select(slot => new StoredSlot(
                slot.Start, slot.End, slot.SekPerKwh,
                slot.Level is { } level && (int)level is >= 0 and <= 4 ? (int)level : null,
                slot.Source ?? string.Empty))
            .ToArray());

    private sealed record Document(int Version, IReadOnlyList<StoredSeries> Series);

    private sealed record StoredSeries(
        string Kind,
        string Identity,
        string? Currency,
        DateTimeOffset CheckedAt,
        IReadOnlyList<StoredSlot> Slots);

    private sealed record StoredSlot(
        DateTimeOffset Start,
        DateTimeOffset End,
        double Price,
        int? Level,
        string Source);
}
