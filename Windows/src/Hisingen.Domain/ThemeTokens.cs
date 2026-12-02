using System.Globalization;

namespace Hisingen.Domain;

/// <summary>The nine shipped palettes. Values are the stable identifiers used in persisted settings.</summary>
public enum ThemeId
{
    Hisingen,
    MonochromePrecision,
    HeritageBlue,
    NordicNight,
    AuroraBorealis,
    CharcoalGold,
    CircuitBlue,
    GothenburgForest,
    SandDune
}

/// <summary>A stored theme choice: one of the nine shipped palettes or a reader-made id.</summary>
public readonly record struct ThemeSelection
{
    private ThemeSelection(ThemeId? shipped, string? customId)
    {
        Shipped = shipped;
        CustomId = customId;
    }

    public ThemeId? Shipped { get; }
    public string? CustomId { get; }
    public bool IsCustom => CustomId is not null;

    public static ThemeSelection ForShipped(ThemeId id) => new(id, null);

    public static ThemeSelection ForCustom(string id)
    {
        ArgumentException.ThrowIfNullOrEmpty(id);
        return new ThemeSelection(null, id);
    }

    /// <summary>The AppTheme raw value, as stored in preferences and settings exports.</summary>
    public string RawId => Shipped is { } shipped
        ? ThemeCatalog.SourceId(shipped)
        : ThemeCatalog.CustomPrefix + CustomId;
}

/// <summary>Stable identifiers and the compatibility resolver for shipped theme choices.</summary>
public static class ThemeCatalog
{
    /// <summary>Prefix that marks a stored value as a reader-made theme id.</summary>
    public const string CustomPrefix = "custom:";

    public static readonly IReadOnlyList<ThemeId> All = new[]
    {
        ThemeId.Hisingen,
        ThemeId.MonochromePrecision,
        ThemeId.HeritageBlue,
        ThemeId.NordicNight,
        ThemeId.AuroraBorealis,
        ThemeId.CharcoalGold,
        ThemeId.CircuitBlue,
        ThemeId.GothenburgForest,
        ThemeId.SandDune
    };

    public static string Id(ThemeId theme) => theme switch
    {
        ThemeId.Hisingen => "hisingen",
        ThemeId.MonochromePrecision => "monochrome-precision",
        ThemeId.HeritageBlue => "heritage-blue",
        ThemeId.NordicNight => "nordic-night",
        ThemeId.AuroraBorealis => "aurora-borealis",
        ThemeId.CharcoalGold => "charcoal-gold",
        ThemeId.CircuitBlue => "circuit-blue",
        ThemeId.GothenburgForest => "gothenburg-forest",
        ThemeId.SandDune => "sand-dune",
        _ => throw new ArgumentOutOfRangeException(nameof(theme))
    };

    /// <summary>The persisted raw values from the macOS AppTheme enum, for migration.</summary>
    public static string SourceId(ThemeId theme) => theme switch
    {
        ThemeId.Hisingen => "hisingen",
        ThemeId.MonochromePrecision => "polestar",
        ThemeId.HeritageBlue => "volvo",
        ThemeId.NordicNight => "nordicNight",
        ThemeId.AuroraBorealis => "aurora",
        ThemeId.CharcoalGold => "charcoalGold",
        ThemeId.CircuitBlue => "circuitBlue",
        ThemeId.GothenburgForest => "forest",
        ThemeId.SandDune => "sandDune",
        _ => throw new ArgumentOutOfRangeException(nameof(theme))
    };

    /// <summary>
    /// Reads a stored choice. Source raw values, Windows display ids and the two renamed
    /// identifiers all resolve so an older settings export keeps the palette the reader picked.
    /// </summary>
    public static ThemeId? Resolve(string? id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return null;
        }

        return id switch
        {
            "hisingen" => ThemeId.Hisingen,
            "monochrome-precision" => ThemeId.MonochromePrecision,
            "heritage-blue" => ThemeId.HeritageBlue,
            "nordic-night" => ThemeId.NordicNight,
            "aurora-borealis" => ThemeId.AuroraBorealis,
            "charcoal-gold" => ThemeId.CharcoalGold,
            "circuit-blue" => ThemeId.CircuitBlue,
            "gothenburg-forest" => ThemeId.GothenburgForest,
            "sand-dune" => ThemeId.SandDune,
            "polestar" => ThemeId.MonochromePrecision,
            "volvo" => ThemeId.HeritageBlue,
            "nordicNight" => ThemeId.NordicNight,
            "aurora" => ThemeId.AuroraBorealis,
            "charcoalGold" => ThemeId.CharcoalGold,
            "circuitBlue" => ThemeId.CircuitBlue,
            "forest" => ThemeId.GothenburgForest,
            "sandDune" => ThemeId.SandDune,
            "swedishGold" => ThemeId.CharcoalGold,
            "cyanRacing" => ThemeId.CircuitBlue,
            _ => null
        };
    }

    /// <summary>
    /// Reads a stored scope, including <c>custom:&lt;id&gt;</c> values. A custom id must be
    /// non-empty; the shipped-only resolver above keeps its original contract for callers that
    /// can only display one of the nine palettes.
    /// </summary>
    public static ThemeSelection? ResolveSelection(string? id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return null;
        }

        if (id.StartsWith(CustomPrefix, StringComparison.Ordinal))
        {
            var customId = id[CustomPrefix.Length..];
            return customId.Length == 0 ? null : ThemeSelection.ForCustom(customId);
        }

        return Resolve(id) is { } shipped ? ThemeSelection.ForShipped(shipped) : null;
    }
}

/// <summary>An explicit in-app light/dark preference. <see cref="Unset"/> follows the system.</summary>
public enum AppearancePreference
{
    Unset,
    Light,
    Dark
}

/// <summary>
/// Resolves the effective dark mode from an in-app preference, the system colour mode and the
/// high-contrast state. High contrast always wins: XAML ignores RequestedTheme there, so the
/// system palette is used. Unset (or no preference) follows the system colour mode.
/// </summary>
public static class AppearanceResolver
{
    public static bool ResolveAppearance(
        AppearancePreference? requested,
        bool systemDark,
        bool highContrast)
    {
        if (highContrast)
        {
            return systemDark;
        }

        return requested switch
        {
            AppearancePreference.Dark => true,
            AppearancePreference.Light => false,
            _ => systemDark
        };
    }
}

/// <summary>An sRGB colour in 0...1, with the WCAG arithmetic used by the custom theme editor.</summary>
public readonly record struct ThemeRgb
{
    public ThemeRgb(double r, double g, double b)
    {
        R = Math.Clamp(r, 0, 1);
        G = Math.Clamp(g, 0, 1);
        B = Math.Clamp(b, 0, 1);
    }

    public ThemeRgb(byte r, byte g, byte b) : this(r / 255.0, g / 255.0, b / 255.0)
    {
    }

    public double R { get; }
    public double G { get; }
    public double B { get; }

    public static ThemeRgb White => new(1d, 1d, 1d);
    public static ThemeRgb Black => new(0d, 0d, 0d);

    public static ThemeRgb FromHex(string hex)
    {
        ArgumentNullException.ThrowIfNull(hex);
        var text = hex.Trim();
        if (text.StartsWith('#'))
        {
            text = text[1..];
        }

        if (text.Length != 6)
        {
            throw new ArgumentException("Expected a six-digit RGB hex colour.", nameof(hex));
        }

        var value = int.Parse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        return new ThemeRgb((byte)(value >> 16), (byte)(value >> 8), (byte)value);
    }

    /// <summary>
    /// Relative luminance: linearise each channel, then weight it. The Swift palette uses the
    /// older 0.03928 cut-off; this contract deliberately keeps WCAG 2.x's 0.04045. The two
    /// formulas differ by at most ~5e-7 in luminance, so contrast verdicts stay identical, and
    /// the Windows domain keeps a single arithmetic path.
    /// </summary>
    public double Luminance
    {
        get
        {
            static double Linear(double channel) =>
                channel <= 0.04045 ? channel / 12.92 : Math.Pow((channel + 0.055) / 1.055, 2.4);

            return 0.2126 * Linear(R) + 0.7152 * Linear(G) + 0.0722 * Linear(B);
        }
    }

    /// <summary>`t` of the way from this colour to another, matching the palette stepper.</summary>
    public ThemeRgb Mix(ThemeRgb other, double t) =>
        new(R + (other.R - R) * t, G + (other.G - G) * t, B + (other.B - B) * t);

    /// <summary>The card/chip surface arithmetic used by the custom palette.</summary>
    public ThemeRgb Surface(double lift, double sink)
    {
        double Channel(double value) => (value + (1 - value) * lift) * (1 - sink);
        return new ThemeRgb(Channel(R), Channel(G), Channel(B));
    }

    /// <summary>The picker's <c>#RRGGBB</c> spelling, rounding halves away from zero.</summary>
    public string Hex =>
        "#"
        + ((int)Math.Round(R * 255, MidpointRounding.AwayFromZero)).ToString("X2", CultureInfo.InvariantCulture)
        + ((int)Math.Round(G * 255, MidpointRounding.AwayFromZero)).ToString("X2", CultureInfo.InvariantCulture)
        + ((int)Math.Round(B * 255, MidpointRounding.AwayFromZero)).ToString("X2", CultureInfo.InvariantCulture);

    /// <summary>A permissive parse for stored picks: exactly six hex digits, with an optional hash.</summary>
    public static bool TryFromHex(string? hex, out ThemeRgb value)
    {
        value = default;
        if (hex is null)
        {
            return false;
        }

        var text = hex.Trim();
        if (text.StartsWith('#'))
        {
            text = text[1..];
        }

        if (text.Length != 6
            || !uint.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var parsed))
        {
            return false;
        }

        value = new ThemeRgb((byte)(parsed >> 16), (byte)(parsed >> 8), (byte)parsed);
        return true;
    }
}

/// <summary>WCAG contrast checks for reader text and the fills behind it.</summary>
public static class ThemeContrast
{
    /// <summary>The custom theme editor's text floor plus a margin for stored hex rounding.</summary>
    public const double TextFloor = 4.7;

    public static double Ratio(ThemeRgb a, ThemeRgb b)
    {
        var lighter = Math.Max(a.Luminance, b.Luminance);
        var darker = Math.Min(a.Luminance, b.Luminance);
        return (lighter + 0.05) / (darker + 0.05);
    }

    public static bool IsReadable(ThemeRgb foreground, ThemeRgb surface) =>
        Ratio(foreground, surface) >= TextFloor;

    /// <summary>The higher-contrast choice for text on a fill, as the source palette editor uses.</summary>
    public static ThemeRgb ReadableOn(ThemeRgb surface) =>
        Ratio(ThemeRgb.White, surface) >= Ratio(ThemeRgb.Black, surface) ? ThemeRgb.White : ThemeRgb.Black;
}

/// <summary>A reader-made theme: a name and three picked colours. The rest is derived.</summary>
public readonly record struct CustomThemeDefinition(
    string Id,
    string Name,
    string AccentHex,
    string LightBackgroundHex,
    string DarkBackgroundHex)
{
    public static CustomThemeDefinition Blank(string name) =>
        new(Guid.NewGuid().ToString("N"), name, "#B5770F", "#FFFFFF", "#000000");
}

/// <summary>
/// The colours a reader-made theme resolves to before they become palette roles. Backgrounds,
/// muted text and accents are stepped toward a safe extreme until every text pair clears
/// <see cref="TextFloor"/> in both appearances.
/// </summary>
public readonly record struct CustomThemeColors(
    ThemeRgb CanvasLight,
    ThemeRgb CanvasDark,
    ThemeRgb InkLight,
    ThemeRgb InkDark,
    ThemeRgb MutedLight,
    ThemeRgb MutedDark,
    ThemeRgb AccentLight,
    ThemeRgb AccentDark,
    bool Adjusted)
{
    /// <summary>The text floor plus a margin for the rounding in stored hex colours.</summary>
    public const double TextFloor = ThemeContrast.TextFloor;

    private static readonly ThemeRgb FallbackAccent = new(0.71, 0.47, 0.06);
    private static readonly ThemeRgb LightInk = new(0.07, 0.07, 0.07);
    private static readonly ThemeRgb DarkInk = new(0.94, 0.94, 0.94);

    public static CustomThemeColors Resolve(CustomThemeDefinition definition)
    {
        var pickedAccent = ThemeRgb.TryFromHex(definition.AccentHex, out var accent)
            ? accent
            : FallbackAccent;
        var pickedLight = ThemeRgb.TryFromHex(definition.LightBackgroundHex, out var light)
            ? light
            : ThemeRgb.White;
        var pickedDark = ThemeRgb.TryFromHex(definition.DarkBackgroundHex, out var dark)
            ? dark
            : ThemeRgb.Black;

        // Backgrounds stay backgrounds: a light canvas is at least as bright as a pale tint,
        // a dark canvas at most a deep tint.
        var canvasLight = Step(pickedLight, ThemeRgb.White, color => color.Luminance >= 0.80);
        var canvasDark = Step(pickedDark, ThemeRgb.Black, color => color.Luminance <= 0.03);

        var lightSurfaces = Surfaces(canvasLight, 0.55, 0.05);
        var darkSurfaces = Surfaces(canvasDark, 0.16, 0.28);

        // Muted text starts as a soft mix of ink into the canvas and firms up until it reads
        // on canvas, card and chip alike.
        var mutedLight = Firmest(LightInk.Mix(canvasLight, 0.5), LightInk, lightSurfaces);
        var mutedDark = Firmest(DarkInk.Mix(canvasDark, 0.5), DarkInk, darkSurfaces);

        // Accents are text too, including on their own 12 % wash over the canvas.
        var accentLight = Step(pickedAccent, ThemeRgb.Black,
            value => ReadableOnAll(value, lightSurfaces, canvasLight.Mix(value, 0.12)));
        var accentDark = Step(pickedAccent, ThemeRgb.White,
            value => ReadableOnAll(value, darkSurfaces, canvasDark.Mix(value, 0.12)));

        var adjusted = canvasLight != pickedLight || canvasDark != pickedDark
            || accentLight != pickedAccent || accentDark != pickedAccent;
        return new CustomThemeColors(canvasLight, canvasDark, LightInk, DarkInk,
            mutedLight, mutedDark, accentLight, accentDark, adjusted);
    }

    /// <summary>The resolved colours expressed as the four palette roles.</summary>
    public ThemeTokens ToTokens() => new(
        CanvasLight,
        CanvasDark,
        InkLight,
        InkDark,
        Surfaces(CanvasLight, 0.55, 0.05)[1],
        Surfaces(CanvasDark, 0.16, 0.28)[1],
        AccentLight,
        AccentDark);

    private static ThemeRgb[] Surfaces(ThemeRgb canvas, double cardLift, double chipSink) =>
        [canvas, canvas.Surface(cardLift, 0), canvas.Surface(cardLift, chipSink)];

    private static bool ReadableOnAll(ThemeRgb text, ThemeRgb[] surfaces, ThemeRgb wash)
    {
        foreach (var surface in surfaces)
        {
            if (ThemeContrast.Ratio(text, surface) < TextFloor)
            {
                return false;
            }
        }

        return ThemeContrast.Ratio(text, wash) >= TextFloor;
    }

    private static ThemeRgb Firmest(ThemeRgb start, ThemeRgb ink, ThemeRgb[] surfaces) =>
        Step(start, ink, color =>
        {
            foreach (var surface in surfaces)
            {
                if (ThemeContrast.Ratio(color, surface) < TextFloor)
                {
                    return false;
                }
            }

            return true;
        });

    /// <summary>Moves toward the target in small steps until safe, or until the target is reached.</summary>
    private static ThemeRgb Step(ThemeRgb color, ThemeRgb target, Func<ThemeRgb, bool> done)
    {
        var current = color;
        for (var i = 0; i < 40 && !done(current); i++)
        {
            current = current.Mix(target, 0.08);
        }

        return done(current) ? current : target;
    }
}

/// <summary>
/// The four role colours in both appearances. A role keeps its meaning across themes; the shipped
/// values come from the Windows design adaptation.
/// </summary>
public readonly record struct ThemeTokens(
    ThemeRgb CanvasLight,
    ThemeRgb CanvasDark,
    ThemeRgb InkLight,
    ThemeRgb InkDark,
    ThemeRgb StudioLight,
    ThemeRgb StudioDark,
    ThemeRgb LiveLight,
    ThemeRgb LiveDark,
    ChartSeries? ChartLight = null,
    ChartSeries? ChartDark = null)
{
    public static ThemeTokens Shipped { get; } = new(
        ThemeRgb.FromHex("#FFFFFF"),
        ThemeRgb.FromHex("#000000"),
        ThemeRgb.FromHex("#000000"),
        ThemeRgb.FromHex("#FFFFFF"),
        ThemeRgb.FromHex("#EFEFEF"),
        ThemeRgb.FromHex("#1A1A1A"),
        ThemeRgb.FromHex("#B5770F"),
        ThemeRgb.FromHex("#E8A93A"),
        ShippedPalettes.MonochromePrecision.Light.Chart,
        ShippedPalettes.MonochromePrecision.Dark.Chart);

    /// <summary>
    /// Holds every reader foreground to the custom theme editor's 4.7:1 floor: ink on the canvas
    /// and studio surfaces, and automatically chosen text on each live fill.
    /// </summary>
    public bool HasValidReaderContrast() =>
        ThemeContrast.IsReadable(InkLight, CanvasLight)
        && ThemeContrast.IsReadable(InkDark, CanvasDark)
        && ThemeContrast.IsReadable(InkLight, StudioLight)
        && ThemeContrast.IsReadable(InkDark, StudioDark)
        && ThemeContrast.IsReadable(ThemeContrast.ReadableOn(LiveLight), LiveLight)
        && ThemeContrast.IsReadable(ThemeContrast.ReadableOn(LiveDark), LiveDark);
}

/// <summary>The stored choices a car's theme is resolved from. Null means the scope is unset.</summary>
public readonly record struct ThemeResolutionInput(
    string? Vin,
    string? VinThemeId,
    string? BrandThemeId,
    string? GlobalThemeId,
    ThemeId BrandDefault);

/// <summary>Resolves a car's theme without reaching into platform storage.</summary>
public static class ThemeResolver
{
    /// <summary>
    /// Resolution order: an explicit VIN override, then the brand theme, then the global theme,
    /// then the brand's shipped default. A blank VIN has no override, and unset or unrecognised
    /// identifiers fall through to the next scope.
    /// </summary>
    public static ThemeId Resolve(ThemeResolutionInput input)
    {
        if (!string.IsNullOrWhiteSpace(input.Vin)
            && ThemeCatalog.Resolve(input.VinThemeId) is { } vinTheme)
        {
            return vinTheme;
        }

        if (ThemeCatalog.Resolve(input.BrandThemeId) is { } brandTheme)
        {
            return brandTheme;
        }

        if (ThemeCatalog.Resolve(input.GlobalThemeId) is { } globalTheme)
        {
            return globalTheme;
        }

        return input.BrandDefault;
    }

    /// <summary>
    /// The same scope order as <see cref="Resolve"/>, but custom themes resolve as real choices
    /// instead of falling through to the next scope.
    /// </summary>
    public static ThemeSelection ResolveSelection(ThemeResolutionInput input)
    {
        if (!string.IsNullOrWhiteSpace(input.Vin)
            && ThemeCatalog.ResolveSelection(input.VinThemeId) is { } vinTheme)
        {
            return vinTheme;
        }

        if (ThemeCatalog.ResolveSelection(input.BrandThemeId) is { } brandTheme)
        {
            return brandTheme;
        }

        if (ThemeCatalog.ResolveSelection(input.GlobalThemeId) is { } globalTheme)
        {
            return globalTheme;
        }

        return ThemeSelection.ForShipped(input.BrandDefault);
    }
}

/// <summary>A palette colour with the alpha its source gives it. The Swift hairlines are translucent.</summary>
public readonly record struct PaletteColor(ThemeRgb Rgb, double Alpha = 1d);

/// <summary>The chart series of a palette, as the Swift chart tokens name them.</summary>
public readonly record struct ChartSeries(ThemeRgb Positive, ThemeRgb Info, ThemeRgb Attention, ThemeRgb Health);

/// <summary>
/// The colour roles of one shipped palette in one appearance, copied from
/// Sources/Hisingen/UI/Theme/Palette.swift. Card, chip and studio fills are derived with the
/// same lifts the Swift palette applies, so each surface follows its own canvas.
/// </summary>
public readonly record struct ShippedPaletteAppearance(
    bool Dark,
    ThemeRgb Canvas,
    ThemeRgb Ink,
    ThemeRgb InkMuted,
    PaletteColor Hairline,
    ThemeRgb Accent,
    ThemeRgb AccentOn,
    ThemeRgb ActiveFill,
    ThemeRgb ActiveOn,
    ChartSeries Chart)
{
    /// <summary>The card fill: the canvas lifted toward white by 55 % (light) or 16 % (dark).</summary>
    public ThemeRgb Card => Dark ? Surface(Canvas, 0.16, 0) : Surface(Canvas, 0.55, 0);

    /// <summary>The chip fill: the card's lift, sunk toward black by 5 % (light) or 28 % (dark).</summary>
    public ThemeRgb Chip => Dark ? Surface(Canvas, 0.16, 0.28) : Surface(Canvas, 0.55, 0.05);

    /// <summary>The matte field behind the vehicle render: 6.3 % sunk (light) or 10 % lifted (dark).</summary>
    public ThemeRgb Studio => Dark ? Surface(Canvas, 0.10, 0) : Surface(Canvas, 0, 0.063);

    private static ThemeRgb Surface(ThemeRgb canvas, double lift, double sink) => new(
        Channel(canvas.R, lift, sink),
        Channel(canvas.G, lift, sink),
        Channel(canvas.B, lift, sink));

    private static double Channel(double value, double lift, double sink) =>
        (value + (1 - value) * lift) * (1 - sink);
}

/// <summary>One shipped palette with its light and dark appearances.</summary>
public readonly record struct ShippedPalette(
    ThemeId Theme,
    ShippedPaletteAppearance Light,
    ShippedPaletteAppearance Dark)
{
    public ShippedPaletteAppearance For(bool dark) => dark ? Dark : Light;
}

/// <summary>
/// The nine shipped palettes, light and dark. Every value is copied from the Swift source; none is
/// invented. High contrast is not a palette: the host keeps system colours there.
/// </summary>
public static class ShippedPalettes
{
    private static readonly ChartSeries ChartLight = new(
        new ThemeRgb(0.0824, 0.5569, 0.2824),
        new ThemeRgb(0.0235, 0.1961, 0.4392),
        new ThemeRgb(0.8392, 0.4118, 0.0431),
        new ThemeRgb(0.6863, 0.1725, 0.4275));

    private static readonly ChartSeries ChartDark = new(
        new ThemeRgb(0.2157, 0.7216, 0.3843),
        new ThemeRgb(0.2800, 0.5400, 0.9200),
        new ThemeRgb(1.0000, 0.9800, 0.5500),
        new ThemeRgb(0.9647, 0.3882, 0.7255));

    // Polestar's charts: ink for the primary series, greys for support, a deep gold for attention.
    private static readonly ChartSeries MonoChartLight = new(
        new ThemeRgb(0.4196, 0.4196, 0.4196),
        new ThemeRgb(0.0, 0.0, 0.0),
        new ThemeRgb(0.7098, 0.4667, 0.0588),
        new ThemeRgb(0.5412, 0.5412, 0.5412));

    private static readonly ChartSeries MonoChartDark = new(
        new ThemeRgb(0.6392, 0.6392, 0.6392),
        new ThemeRgb(1.0, 1.0, 1.0),
        new ThemeRgb(0.7098, 0.4667, 0.0588),
        new ThemeRgb(0.4784, 0.4784, 0.4784));

    // Polestar's live colour (amber while charging) in each appearance.
    private static readonly ThemeRgb PolestarActiveLight = new(0.7098, 0.4667, 0.0588);
    private static readonly ThemeRgb PolestarActiveDark = new(0.9098, 0.6627, 0.2275);

    private static readonly ThemeRgb White = new(1.0, 1.0, 1.0);
    private static readonly ThemeRgb Black = new(0.0, 0.0, 0.0);

    /// <summary>
    /// A palette whose live colour is its accent and whose text on that fill is the canvas: the
    /// Swift activeFill and activeOn for every theme except Polestar.
    /// </summary>
    private static ShippedPaletteAppearance Standard(
        bool dark,
        ThemeRgb canvas,
        ThemeRgb ink,
        ThemeRgb inkMuted,
        PaletteColor hairline,
        ThemeRgb accent,
        ThemeRgb accentOn) => new(
            dark,
            canvas,
            ink,
            inkMuted,
            hairline,
            accent,
            accentOn,
            accent,
            canvas,
            dark ? ChartDark : ChartLight);

    public static readonly ShippedPalette Hisingen = new(
        ThemeId.Hisingen,
        Standard(false,
            new ThemeRgb(0.969, 0.969, 0.969), new ThemeRgb(0.075, 0.075, 0.075),
            new ThemeRgb(0.33, 0.33, 0.33), new PaletteColor(Black, 0.16),
            new ThemeRgb(0.64, 0.225, 0.040), White),
        Standard(true,
            new ThemeRgb(0.082, 0.082, 0.082), new ThemeRgb(0.93, 0.93, 0.93),
            new ThemeRgb(0.69, 0.69, 0.69), new PaletteColor(White, 0.18),
            new ThemeRgb(1.0, 0.667, 0.478), Black));

    public static readonly ShippedPalette MonochromePrecision = new(
        ThemeId.MonochromePrecision,
        new ShippedPaletteAppearance(
            false, White, Black, new ThemeRgb(0.40, 0.40, 0.40), new PaletteColor(Black, 0.12),
            Black, White, PolestarActiveLight, Black, MonoChartLight),
        new ShippedPaletteAppearance(
            true, Black, White, new ThemeRgb(0.62, 0.62, 0.62), new PaletteColor(White, 0.16),
            White, Black, PolestarActiveDark, Black, MonoChartDark));

    public static readonly ShippedPalette HeritageBlue = new(
        ThemeId.HeritageBlue,
        Standard(false,
            new ThemeRgb(0.96, 0.97, 0.98), new ThemeRgb(0.06, 0.09, 0.15),
            new ThemeRgb(0.35, 0.42, 0.50), new PaletteColor(new ThemeRgb(0.86, 0.89, 0.93)),
            new ThemeRgb(0.0, 0.36, 0.58), White),
        Standard(true,
            new ThemeRgb(0.04, 0.05, 0.08), new ThemeRgb(0.97, 0.98, 1.0),
            new ThemeRgb(0.60, 0.68, 0.76), new PaletteColor(new ThemeRgb(0.16, 0.20, 0.28)),
            new ThemeRgb(0.2984, 0.7661, 0.9730), White));

    public static readonly ShippedPalette NordicNight = new(
        ThemeId.NordicNight,
        Standard(false,
            new ThemeRgb(0.95, 0.98, 1.0), new ThemeRgb(0.02, 0.12, 0.20),
            new ThemeRgb(0.08, 0.42, 0.58), new PaletteColor(new ThemeRgb(0.0, 0.60, 0.80), 0.35),
            new ThemeRgb(0.0, 0.4337, 0.5914), Black),
        Standard(true,
            Black, White,
            new ThemeRgb(0.30, 0.75, 0.95), new PaletteColor(new ThemeRgb(0.0, 0.90, 1.0), 0.25),
            new ThemeRgb(0.0, 0.90, 1.0), Black));

    public static readonly ShippedPalette AuroraBorealis = new(
        ThemeId.AuroraBorealis,
        Standard(false,
            new ThemeRgb(0.95, 0.99, 0.97), new ThemeRgb(0.02, 0.18, 0.12),
            new ThemeRgb(0.06, 0.45, 0.32), new PaletteColor(new ThemeRgb(0.0, 0.65, 0.35), 0.35),
            new ThemeRgb(0.0, 0.4645, 0.2710), Black),
        Standard(true,
            new ThemeRgb(0.04, 0.07, 0.12), White,
            new ThemeRgb(0.28, 0.82, 0.60), new PaletteColor(new ThemeRgb(0.0, 0.90, 0.46), 0.25),
            new ThemeRgb(0.0, 0.92, 0.50), Black));

    public static readonly ShippedPalette CharcoalGold = new(
        ThemeId.CharcoalGold,
        Standard(false,
            new ThemeRgb(0.99, 0.98, 0.95), new ThemeRgb(0.14, 0.11, 0.04),
            new ThemeRgb(0.48, 0.36, 0.10), new PaletteColor(new ThemeRgb(0.72, 0.52, 0.05), 0.35),
            new ThemeRgb(0.5269, 0.3805, 0.0366), Black),
        Standard(true,
            new ThemeRgb(0.08, 0.08, 0.09), White,
            new ThemeRgb(0.90, 0.82, 0.55), new PaletteColor(new ThemeRgb(0.83, 0.69, 0.22), 0.30),
            new ThemeRgb(0.88, 0.72, 0.22), Black));

    public static readonly ShippedPalette CircuitBlue = new(
        ThemeId.CircuitBlue,
        Standard(false,
            new ThemeRgb(0.94, 0.98, 1.0), new ThemeRgb(0.03, 0.12, 0.22),
            new ThemeRgb(0.08, 0.42, 0.58), new PaletteColor(new ThemeRgb(0.0, 0.48, 0.78), 0.35),
            new ThemeRgb(0.0, 0.4184, 0.68), White),
        Standard(true,
            new ThemeRgb(0.04, 0.06, 0.10), White,
            new ThemeRgb(0.45, 0.80, 0.98), new PaletteColor(new ThemeRgb(0.0, 0.56, 0.82), 0.30),
            new ThemeRgb(0.3287, 0.7651, 0.9664), White));

    public static readonly ShippedPalette GothenburgForest = new(
        ThemeId.GothenburgForest,
        Standard(false,
            new ThemeRgb(0.95, 0.98, 0.95), new ThemeRgb(0.06, 0.16, 0.08),
            new ThemeRgb(0.18, 0.42, 0.22), new PaletteColor(new ThemeRgb(0.14, 0.48, 0.18), 0.35),
            new ThemeRgb(0.1355, 0.4646, 0.1742), White),
        Standard(true,
            new ThemeRgb(0.04, 0.09, 0.05), White,
            new ThemeRgb(0.52, 0.88, 0.65), new PaletteColor(new ThemeRgb(0.18, 0.49, 0.20), 0.25),
            new ThemeRgb(0.3849, 0.8067, 0.4288), White));

    public static readonly ShippedPalette SandDune = new(
        ThemeId.SandDune,
        Standard(false,
            new ThemeRgb(0.98, 0.97, 0.94), new ThemeRgb(0.14, 0.12, 0.09),
            new ThemeRgb(0.42, 0.36, 0.30), new PaletteColor(new ThemeRgb(0.65, 0.50, 0.25), 0.35),
            new ThemeRgb(0.4936, 0.3797, 0.1899), Black),
        Standard(true,
            new ThemeRgb(0.09, 0.08, 0.07), White,
            new ThemeRgb(0.82, 0.76, 0.70), new PaletteColor(new ThemeRgb(0.77, 0.63, 0.35), 0.30),
            new ThemeRgb(0.8355, 0.7076, 0.47), Black));

    /// <summary>Every shipped palette, in <see cref="ThemeCatalog.All"/> order.</summary>
    public static IReadOnlyList<ShippedPalette> All { get; } = new[]
    {
        Hisingen,
        MonochromePrecision,
        HeritageBlue,
        NordicNight,
        AuroraBorealis,
        CharcoalGold,
        CircuitBlue,
        GothenburgForest,
        SandDune
    };

    public static ShippedPalette Get(ThemeId theme) => theme switch
    {
        ThemeId.Hisingen => Hisingen,
        ThemeId.MonochromePrecision => MonochromePrecision,
        ThemeId.HeritageBlue => HeritageBlue,
        ThemeId.NordicNight => NordicNight,
        ThemeId.AuroraBorealis => AuroraBorealis,
        ThemeId.CharcoalGold => CharcoalGold,
        ThemeId.CircuitBlue => CircuitBlue,
        ThemeId.GothenburgForest => GothenburgForest,
        ThemeId.SandDune => SandDune,
        _ => throw new ArgumentOutOfRangeException(nameof(theme))
    };
}
