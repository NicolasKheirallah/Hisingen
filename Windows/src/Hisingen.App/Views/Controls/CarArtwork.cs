using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Hisingen.App.Platform;
using Hisingen.Domain;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using ShapePath = Microsoft.UI.Xaml.Shapes.Path;

namespace Hisingen.App.Views.Controls;

/// <summary>
/// The car picture: the downloaded render when there is one, otherwise the model's outline.
/// A reported model with no Polestar outline of its own (Polestar 1/5/6, saloons and any
/// other name) falls back to the outline its openings-schematic spec selects — the Polestar 2
/// silhouette macOS draws for every other model — so the hero is never blank for a known car.
/// No model name at all (the Car page's interior placeholder, or a hidden picture) still draws
/// nothing. The outline paths come from the same SVG files the macOS app ships and take the
/// theme's muted ink, so they follow light, dark and high contrast. It fills whatever its parent
/// gives it (upright-tailed Volvos draw <see cref="IsUtilityBody"/>'s line drawing), and collapses when there is neither a render nor an outline.
/// </summary>
public sealed class CarArtwork : UserControl
{
    /// <summary>
    /// Decoded renders are several thousand pixels wide but the hero is drawn a few hundred
    /// DIP tall, so decode at display size: a full-resolution surface is tens of megabytes
    /// and retaining a few of them (one per visit that re-assigns the image) is the stepwise
    /// working-set growth seen on repeated Car visits.
    /// </summary>
    private const int HeroDecodePixelWidth = 1920;

    /// <summary>At most this many decoded hero surfaces are retained at once.</summary>
    private const int MaxCachedHeroImages = 4;

    private static readonly BoundedLruCache<BitmapImage> HeroImages = new(MaxCachedHeroImages);

    /// <summary>
    /// One cached outline path: the XAML geometry markup ("F0 …"/"F1 …" plus the SVG path
    /// data) and its baked group transform as plain numbers. The markup is what is cached,
    /// never a Geometry: a WinUI Geometry is a DependencyObject that can be parented to only
    /// one Shape, so assigning one shared instance to a second drawing throws E_INVALIDARG
    /// on the second assignment. Every assignment therefore parses a fresh Geometry (and a
    /// fresh transform) from the cached spec; the SVG read, XML walk and transform parse
    /// happen once per asset, which is the part worth caching. WinUI has no
    /// PathGeometry.Parse, StreamGeometry or Geometry.Clone, so the XAML type converter is
    /// the native string parse used for that fresh geometry.
    /// </summary>
    internal readonly record struct OutlinePathSpec(string Markup, OutlineMatrix? Transform);

    /// <summary>A baked group transform as matrix numbers, mirroring <see cref="Matrix"/>.</summary>
    internal readonly record struct OutlineMatrix(
        double M11, double M12, double M21, double M22, double OffsetX, double OffsetY);

    /// <summary>
    /// Parsed model outlines by asset (markup specs, not geometries). The same outline is
    /// redrawn on every page realization (hero fallback plus the three openings diagrams),
    /// so each asset's SVG is read and parsed once and its path specs are shared read-only.
    /// Bounded by construction: keys come only from <see cref="PolestarOutlines.AssetFor"/>,
    /// the three shipped model assets.
    /// </summary>
    private static readonly Dictionary<string, (double Width, double Height, IReadOnlyList<OutlinePathSpec> Paths)>
        OutlineCache = new(StringComparer.Ordinal);

    /// <summary>
    /// Assets whose outline failure has already been logged. A malformed asset is redrawn
    /// on every realization, so logging per draw floods the log; once per asset is enough.
    /// Bounded by the same three shipped assets as <see cref="OutlineCache"/>.
    /// </summary>
    private static readonly HashSet<string> LoggedOutlineFailures = new(StringComparer.Ordinal);

    private string? drawnKey;

    /// <summary>
    /// A draw was requested while this artwork had no size to draw into (not loaded yet, or an
    /// explicitly sized box inside a collapsed parent). It flushes on the first SizeChanged
    /// that gives the sized dimensions a non-zero extent. The Car page's openings section
    /// carries all three model schematic grids in XAML and only the selected spec's grid is
    /// visible, so the other two artworks used to parse their SVG outlines and materialize
    /// geometries on every page load for a drawing nobody could see.
    /// </summary>
    private bool drawPending;

    public static readonly DependencyProperty ModelNameProperty = DependencyProperty.Register(
        nameof(ModelName), typeof(string), typeof(CarArtwork),
        new PropertyMetadata(null, (sender, _) => ((CarArtwork)sender).Draw()));

    public static readonly DependencyProperty ImageProperty = DependencyProperty.Register(
        nameof(Image), typeof(Uri), typeof(CarArtwork),
        new PropertyMetadata(null, (sender, _) => ((CarArtwork)sender).Draw()));

    public CarArtwork()
    {
        IsTabStop = false;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
        Visibility = Visibility.Collapsed;
        SizeChanged += OnArtworkSizeChanged;
        Loaded += (_, _) =>
        {
            if (!drawPending)
            {
                return;
            }

            if (IsSizedForDraw(Width, Height, ActualWidth, ActualHeight))
            {
                drawPending = false;
                Draw();
            }
            else
            {
                RevealForLayout();
            }
        };
    }

    /// <summary>
    /// An explicitly sized artwork waits for a non-zero actual size, and a collapsed element never
    /// gets one. It must therefore be visible (and empty) while the draw is pending; the schematic
    /// and Car hero outlines were never drawn without this. Inside a collapsed parent it still
    /// measures zero, so hidden schematics stay unparsed.
    /// </summary>
    private void RevealForLayout()
    {
        if (NeedsRevealForLayout(Width, Height))
        {
            Visibility = Visibility.Visible;
        }
    }

    internal static bool NeedsRevealForLayout(double width, double height) =>
        !double.IsNaN(width) || !double.IsNaN(height);

    private void OnArtworkSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (drawPending && IsSizedForDraw(Width, Height, ActualWidth, ActualHeight))
        {
            drawPending = false;
            Draw();
        }
    }

    /// <summary>
    /// True when the dimensions this artwork was explicitly sized with have a non-zero actual
    /// extent. An auto-sized artwork (both NaN) is sized by any non-zero extent: its size
    /// comes from its content, so reporting it ready lets the pending draw create that content.
    /// </summary>
    internal static bool IsSizedForDraw(double width, double height, double actualWidth, double actualHeight)
    {
        var explicitWidth = !double.IsNaN(width);
        var explicitHeight = !double.IsNaN(height);
        return (actualWidth > 0 || actualHeight > 0)
            && (!explicitWidth || actualWidth > 0)
            && (!explicitHeight || actualHeight > 0);
    }

    /// <summary>
    /// True when a draw must wait for layout: always before the artwork is loaded, and after
    /// that only for an explicitly sized artwork whose actual extent is still zero (collapsed
    /// parent). A loaded auto-sized artwork draws at once, exactly as before this deferral.
    /// </summary>
    internal static bool ShouldDeferDraw(
        bool isLoaded, double width, double height, double actualWidth, double actualHeight)
    {
        if (!isLoaded)
        {
            return true;
        }

        if (double.IsNaN(width) && double.IsNaN(height))
        {
            return false;
        }

        return !IsSizedForDraw(width, height, actualWidth, actualHeight);
    }

    /// <summary>The downloaded render, or null while there is none.</summary>
    public Uri? Image
    {
        get => (Uri?)GetValue(ImageProperty);
        set => SetValue(ImageProperty, value);
    }

    public string? ModelName
    {
        get => (string?)GetValue(ModelNameProperty);
        set => SetValue(ModelNameProperty, value);
    }

    /// <summary>
    /// The drawing identity: the render URI by value (a fresh <see cref="Uri"/> for the same
    /// file is the same picture) plus the model it falls back to. Re-applying the same image
    /// and model — which every projection-driven rebuild does — must not redraw.
    /// </summary>
    internal static string DrawKey(Uri? image, string? modelName) =>
        (image?.AbsoluteUri ?? string.Empty) + "\u001f" + (modelName ?? string.Empty);

    /// <summary>
    /// The outline asset a reported model name draws when there is no usable render: the
    /// model's own Polestar asset when it has one, otherwise the asset its openings-schematic
    /// spec selects (<see cref="OpeningsSchematicSpecs.ForModel"/> maps every other model —
    /// Volvo included — to the Polestar 2 spec). A missing or blank model name selects
    /// nothing, so the Car page's interior placeholder and a switched-off picture keep
    /// drawing no exterior outline. Pure seam for the hero-fallback tests.
    /// </summary>
    internal static string? OutlineAssetFor(string? modelName)
    {
        if (string.IsNullOrWhiteSpace(modelName))
        {
            return null;
        }

        if (PolestarOutlines.AssetFor(modelName) is { } own)
        {
            return own;
        }

        var artworkName = OpeningsSchematicSpecs.Geometry(
            OpeningsSchematicSpecs.ForModel(modelName)).ArtworkModelName;
        return PolestarOutlines.AssetFor(artworkName);
    }

    /// <summary>
    /// The upright-tailed cars (Volvo SUVs and estates) that the Polestar 2 saloon outline
    /// misrepresents. Only the hero picture uses this; the openings schematic keeps the model
    /// specs macOS uses, whose panel zones are traced for those assets.
    /// </summary>
    internal static bool IsUtilityBody(string? modelName) =>
        !string.IsNullOrWhiteSpace(modelName)
        && !modelName.Contains("Polestar", StringComparison.OrdinalIgnoreCase)
        && modelName.Split(' ', '-').Any(word => UtilityModels.Contains(word, StringComparer.OrdinalIgnoreCase));

    private static readonly string[] UtilityModels =
        ["XC40", "XC60", "XC90", "EX30", "EX40", "EX90", "EC40", "C40", "V60", "V90"];

    /// <summary>
    /// The openings panels traced over the utility outline, in its 1000x410 space, each with the
    /// reading keys it answers to (one side view speaks for both sides of the car).
    /// </summary>
    internal static readonly (string[] Keys, string Data)[] UtilityZones =
    [
        (["hood"], "M 706,149 C 778,156 866,166 920,187 C 934,192 944,199 950,206 C 870,194 780,188 712,187 Z"),
        (["tailgate"], "M 122,66 C 92,92 68,134 62,174 L 55,238 C 54,252 55,264 57,274 L 108,274 L 122,152 C 126,120 134,90 148,72 C 140,66 130,62 122,66 Z"),
        (["frontLeftDoor", "frontRightDoor"], "M 405,148 L 667,145 C 690,192 690,260 671,303 L 405,303 Z"),
        (["rearLeftDoor", "rearRightDoor"], "M 253,149 L 405,148 L 405,303 L 331,303 C 264,260 240,191 253,149 Z"),
        (["frontLeftWindow", "frontRightWindow"], "M 405,52 C 460,51 505,54 540,58 C 580,67 634,104 664,140 L 405,144 Z"),
        (["rearLeftWindow", "rearRightWindow"], "M 242,59 C 290,53 350,50 405,52 L 405,144 L 252,145 C 252,118 249,90 242,59 Z M 180,64 C 195,61 215,60 232,59 C 241,90 245,118 245,145 L 130,147 C 136,110 151,76 180,64 Z"),
        (["sunroof"], "M 262,41 C 340,34 455,35 535,45 L 530,51 C 450,44 345,43 262,49 Z"),
        (["tankLid"], "M 138,188 L 162,188 Q 168,188 168,194 L 168,218 Q 168,224 162,224 L 138,224 Q 132,224 132,218 L 132,194 Q 132,188 138,188 Z"),
    ];

    private void Draw()
    {
        var key = DrawKey(Image, ModelName);
        if (string.Equals(key, drawnKey, StringComparison.Ordinal))
        {
            drawPending = false;
            return;
        }

        if (ShouldDeferDraw(IsLoaded, Width, Height, ActualWidth, ActualHeight))
        {
            // No size to draw into yet. The key is deliberately not recorded: the flush on
            // SizeChanged re-runs Draw and compares again, and a collapsed artwork must not
            // report itself drawn when its spec grid becomes visible with a new model.
            drawPending = true;
            if (IsLoaded)
            {
                RevealForLayout();
            }

            return;
        }

        drawPending = false;
        drawnKey = key;
        Content = null;
        Visibility = Visibility.Collapsed;
        AutomationProperties.SetName(this, ModelName ?? string.Empty);
        if (Image is { } render)
        {
            var picture = new Image
            {
                Source = HeroImages.GetOrAdd(
                    render.AbsoluteUri,
                    () => new BitmapImage { DecodePixelWidth = HeroDecodePixelWidth, UriSource = render }),
                Stretch = Stretch.Uniform
            };
            // A render that cannot be decoded falls back to the outline rather than a blank space.
            picture.ImageFailed += (_, _) => DrawOutline();
            Content = picture;
            Visibility = Visibility.Visible;
            return;
        }

        DrawOutline();
    }

    private void DrawOutline()
    {
        Content = null;
        Visibility = Visibility.Collapsed;
        if (OutlineAssetFor(ModelName) is not { } asset)
        {
            return;
        }

        try
        {
            if (IsUtilityBody(ModelName))
            {
                Content = new UtilityOutline();
                Visibility = Visibility.Visible;
                return;
            }

            if (!OutlineCache.TryGetValue(asset, out var outline))
            {
                var parsed = ParseOutline(asset);
                if (parsed is null)
                {
                    return;
                }

                outline = parsed.Value;
                OutlineCache[asset] = outline;
            }

            var (width, height, paths) = outline;
            var canvas = new Canvas { Width = width, Height = height };
            foreach (var geometry in MaterializeGeometries(paths, CreateGeometry))
            {
                canvas.Children.Add(OutlineShape(geometry));
            }

            Content = new Viewbox { Child = canvas, Stretch = Stretch.Uniform };
            Visibility = Visibility.Visible;
        }
        catch (Exception exception)
        {
            // A missing or unreadable outline leaves the space empty; the readings still show.
            // Logged once per asset, not per draw: realizations recur on every projection, so
            // per-draw logging of a malformed asset flooded the log.
            if (LoggedOutlineFailures.Add(asset))
            {
                StartupLog.Write("car-outline", exception);
            }
        }
    }

    /// <summary>
    /// The outline's ink as a theme resource, so a Light, Dark or High Contrast change repaints
    /// the drawing in place. A brush read once from the application resources went stale at the
    /// first theme change and, before the palette was applied, resolved to no brush at all and
    /// drew an invisible outline.
    /// </summary>
    private static readonly string OutlineShapeMarkup = new XElement(
        XName.Get(typeof(ShapePath).Name, "http://schemas.microsoft.com/winfx/2006/xaml/presentation"),
        new XAttribute(nameof(ShapePath.Fill), "{ThemeResource HisingenMutedBrush}")).ToString();

    private static ShapePath OutlineShape(Geometry geometry)
    {
        try
        {
            var shape = (ShapePath)XamlReader.Load(OutlineShapeMarkup);
            shape.Data = geometry;
            return shape;
        }
        catch (Exception)
        {
            // The resource is not parseable yet (palette not applied): draw with the live
            // fallback colour rather than a shape with no fill.
            return new ShapePath { Data = geometry, Fill = ThemeFallbackColors.Brush("HisingenMutedBrush") };
        }
    }

    /// <summary>
    /// Creates one fresh geometry per cached path spec by calling <paramref name="create"/>
    /// once per spec, in order. This is the ownership seam: whatever the factory returns, no
    /// two shapes in one draw share an instance, and two draws of the same cached outline
    /// never reuse an earlier draw's instance — a geometry parented to one Shape cannot be
    /// assigned to another (E_INVALIDARG). Generic so the rule is testable with a fake
    /// factory, without a WinUI host.
    /// </summary>
    internal static TGeometry[] MaterializeGeometries<TGeometry>(
        IReadOnlyList<OutlinePathSpec> paths, Func<OutlinePathSpec, TGeometry> create)
        where TGeometry : class
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(create);
        var geometries = new TGeometry[paths.Count];
        for (var i = 0; i < paths.Count; i++)
        {
            geometries[i] = create(paths[i]);
        }

        return geometries;
    }

    /// <summary>
    /// Parses one fresh geometry (and a fresh transform, when the spec carries one) from a
    /// cached path spec. The XAML type converter is WinUI's native markup-to-geometry parse;
    /// caching the markup keeps the SVG read, XML walk and transform regex off the per-draw
    /// path, but the parse itself must run per assignment because the result instance is
    /// single-use.
    /// </summary>
    private static Geometry CreateGeometry(OutlinePathSpec spec)
    {
        var geometry = (Geometry)XamlBindingHelper.ConvertValue(typeof(Geometry), spec.Markup);
        if (spec.Transform is { } transform)
        {
            geometry.Transform = new MatrixTransform
            {
                Matrix = new Matrix(
                    transform.M11, transform.M12, transform.M21, transform.M22,
                    transform.OffsetX, transform.OffsetY)
            };
        }

        return geometry;
    }

    /// <summary>
    /// Reads one shipped outline asset into cached path specs (group transforms baked in as
    /// numbers at parse time). Returns null when the asset is missing or has no usable
    /// viewBox; failures are not cached, so a later draw can retry.
    /// </summary>
    private static (double Width, double Height, IReadOnlyList<OutlinePathSpec> Paths)? ParseOutline(string asset)
    {
        var svg = XDocument.Load(System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "Cars", asset)).Root;
        return svg is null ? null : OutlineFromSvg(svg);
    }

    /// <summary>
    /// Extracts the view size and path specs (markup plus baked transform numbers) from one
    /// shipped outline document. Pure: no geometry is created here, so the cached result is
    /// safe to share across drawings.
    /// </summary>
    internal static (double Width, double Height, IReadOnlyList<OutlinePathSpec> Paths)? OutlineFromSvg(XElement svg)
    {
        if (ViewSize(svg) is not var (width, height))
        {
            return null;
        }

        var paths = new List<OutlinePathSpec>();
        foreach (var element in svg.Descendants().Where(node => node.Name.LocalName == "path"))
        {
            if (element.Attribute("d")?.Value is not { Length: > 0 } data)
            {
                continue;
            }

            var rule = element.Attribute("fill-rule")?.Value == "evenodd" ? "F0 " : "F1 ";
            paths.Add(new OutlinePathSpec(rule + data, TransformOf(element.Parent)));
        }

        return (width, height, paths);
    }

    private static (double Width, double Height)? ViewSize(XElement svg)
    {
        var parts = svg.Attribute("viewBox")?.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts is { Length: 4 }
            ? (Number(parts[2]), Number(parts[3]))
            : null;
    }

    /// <summary>The traced files wrap their paths in one "translate(x,y) scale(sx,sy)" group.</summary>
    private static OutlineMatrix? TransformOf(XElement? group)
    {
        if (group?.Attribute("transform")?.Value is not { } text)
        {
            return null;
        }

        var match = Regex.Match(
            text, @"translate\(([-\d.]+),([-\d.]+)\)\s*scale\(([-\d.]+),([-\d.]+)\)",
            RegexOptions.CultureInvariant);
        return match.Success
            ? new OutlineMatrix(
                Number(match.Groups[3].Value), 0, 0, Number(match.Groups[4].Value),
                Number(match.Groups[1].Value), Number(match.Groups[2].Value))
            : null;
    }

    private static double Number(string value) => double.Parse(value, CultureInfo.InvariantCulture);
}
