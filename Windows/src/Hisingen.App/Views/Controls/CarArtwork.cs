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
/// The car picture: the downloaded render when there is one, otherwise the outline of a Polestar
/// 2, 3 or 4. The outline paths come from the same SVG files the macOS app ships and take the
/// theme's muted ink, so they follow light, dark and high contrast. It fills whatever its parent
/// gives it, and collapses when there is neither a render nor an outline.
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

    private void Draw()
    {
        var key = DrawKey(Image, ModelName);
        if (string.Equals(key, drawnKey, StringComparison.Ordinal))
        {
            return;
        }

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
        if (PolestarOutlines.AssetFor(ModelName) is not { } asset)
        {
            return;
        }

        try
        {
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
            var ink = Application.Current.Resources["HisingenMutedBrush"] as Brush;
            foreach (var geometry in MaterializeGeometries(paths, CreateGeometry))
            {
                canvas.Children.Add(new ShapePath { Data = geometry, Fill = ink });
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
