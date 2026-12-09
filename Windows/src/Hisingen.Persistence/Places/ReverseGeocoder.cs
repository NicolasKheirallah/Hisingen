using System.Globalization;
using System.Text.Json;

namespace Hisingen.Persistence.Places;

/// <summary>
/// Turns the car's reported coordinates into one human-readable parking address. The request
/// carries no identity, only the rounded position, and the caller decides whether sharing the
/// location is allowed. A failure stays unknown: no part of the address is invented.
/// </summary>
public sealed class ReverseGeocoder
{
    public static readonly Uri DefaultEndpoint = new("https://nominatim.openstreetmap.org/reverse");

    private const int MaximumAddressLength = 200;
    private readonly HttpClient http;
    private readonly Func<string> language;

    public ReverseGeocoder(HttpClient http, Func<string>? language = null)
    {
        this.http = http ?? throw new ArgumentNullException(nameof(http));
        this.language = language ?? DefaultLanguage;
    }

    public async Task<string?> LookupAsync(
        double latitude, double longitude, CancellationToken cancellationToken = default)
    {
        if (!double.IsFinite(latitude) || !double.IsFinite(longitude)
            || latitude is < -90 or > 90 || longitude is < -180 or > 180
            || (Math.Abs(latitude) < 0.0001 && Math.Abs(longitude) < 0.0001))
        {
            return null;
        }

        // Nominatim asks for no more than one request per second and a cached answer; the app
        // calls this at most once per refresh and keeps the result for the day.
        var languageTag = Uri.EscapeDataString(language());
        var url = FormattableString.Invariant(
            $"{DefaultEndpoint}?format=jsonv2&lat={latitude:0.00000}&lon={longitude:0.00000}&zoom=18&addressdetails=1&accept-language={languageTag}");
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.ParseAdd("Hisingen/1.0 (Windows)");
        request.Headers.Accept.ParseAdd("application/json");

        try
        {
            using var response = await http
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken)
                .ConfigureAwait(false);
            using var document = await JsonDocument.ParseAsync(
                stream, cancellationToken: cancellationToken).ConfigureAwait(false);
            return Compose(document.RootElement);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested
            && exception is HttpRequestException or OperationCanceledException or JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Street, city and country when the service breaks the place down; otherwise its display
    /// name. A value with a control character is refused rather than scrubbed into a new place.
    /// </summary>
    internal static string? Compose(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        if (root.TryGetProperty("address", out var address)
            && address.ValueKind == JsonValueKind.Object)
        {
            var parts = new List<string>(3);
            var road = Text(address, "road") ?? Text(address, "pedestrian")
                ?? Text(address, "footway") ?? Text(address, "neighbourhood");
            var number = Text(address, "house_number");
            if (road is not null)
            {
                parts.Add(number is null ? road : road + " " + number);
            }

            var city = Text(address, "city") ?? Text(address, "town")
                ?? Text(address, "village") ?? Text(address, "municipality");
            if (city is not null)
            {
                parts.Add(city);
            }

            if (Text(address, "country") is { } country)
            {
                parts.Add(country);
            }

            if (parts.Count >= 2 && Clean(string.Join(", ", parts)) is { } composed)
            {
                return composed;
            }
        }

        return Clean(Text(root, "display_name"));
    }

    private static string DefaultLanguage()
    {
        var name = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
        return name.Length == 2 && name.All(char.IsAsciiLetterLower) ? name : "en";
    }

    private static string? Text(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var element) && element.ValueKind == JsonValueKind.String
            ? element.GetString() : null;

    private static string? Clean(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var text = string.Join(' ', value.Split(
            (char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        if (text.Length == 0 || text.Any(char.IsControl))
        {
            return null;
        }

        if (text.Length > MaximumAddressLength)
        {
            var cut = text.LastIndexOf(' ', MaximumAddressLength - 1);
            text = text[..(cut > 20 ? cut : MaximumAddressLength - 1)].TrimEnd() + "…";
        }

        return text;
    }
}
