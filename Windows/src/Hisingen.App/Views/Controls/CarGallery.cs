using System.Globalization;
using Hisingen.App.Platform;
using Hisingen.Persistence.Providers;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace Hisingen.App.Views.Controls;

/// <summary>One downloaded picture of the selected car.</summary>
internal sealed record CarRender(int Code, Uri Image);

/// <summary>
/// Every downloaded picture of the selected car, two or more to a row. Choosing one makes it the
/// picture Now and Car draw. The control needs no wiring from its page: the host supplies the
/// pictures and the choice through the static members, so it can be placed anywhere.
/// </summary>
public sealed class CarGallery : UserControl
{
    private const double TileWidth = 200;

    /// <summary>
    /// Decoded tile surfaces by render URI, bounded: every gallery redraw used to mint a fresh
    /// <see cref="BitmapImage"/> per tile, and the redraw runs on every download and selection.
    /// </summary>
    private static readonly BoundedLruCache<BitmapImage> TileImages = new(capacity: 32);

    private static event Action? Changed;

    internal static Func<IReadOnlyList<CarRender>>? Source { get; set; }

    internal static Func<int>? Selected { get; set; }

    internal static Action<int>? Choose { get; set; }

    public CarGallery()
    {
        IsTabStop = false;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        Loaded += (_, _) =>
        {
            Changed -= Draw;
            Changed += Draw;
            Draw();
        };
        Unloaded += (_, _) => Changed -= Draw;
    }

    /// <summary>Redraws every gallery on screen. Call on the UI thread.</summary>
    internal static void Invalidate() => Changed?.Invoke();

    private void Draw()
    {
        try
        {
            var panel = new StackPanel { Spacing = 12 };
            panel.Children.Add(Text(AppStrings.Get("CarGalleryHeading", "All pictures"), "HisBodyStrongTextStyle"));
            var renders = Source?.Invoke() ?? [];
            if (renders.Count == 0)
            {
                panel.Children.Add(Text(
                    AppStrings.Get("CarGalleryEmpty", "No pictures downloaded yet."), "HisLabelTextStyle"));
                Content = panel;
                return;
            }

            var chosen = Selected?.Invoke();
            var grid = new NowWrapPanel { HorizontalSpacing = 8, VerticalSpacing = 8 };
            foreach (var render in renders)
            {
                grid.Children.Add(Tile(render, render.Code == chosen));
            }

            panel.Children.Add(grid);
            Content = panel;
        }
        catch (Exception exception)
        {
            StartupLog.Write("car-gallery-view", exception);
        }
    }

    private static ToggleButton Tile(CarRender render, bool chosen)
    {
        var name = NameOf(render.Code);
        var content = new StackPanel { Spacing = 4 };
        var image = new Image
        {
            Width = TileWidth,
            Height = TileWidth * 9 / 16,
            Stretch = Stretch.Uniform
        };
        // Decode lazily (agent 135): a cache hit reuses its surface at once, but a miss stays
        // undecoded until the tile is actually on screen. The renders are several thousand
        // pixels wide, so minting every tile's BitmapImage at Draw time started every decode
        // even for tiles below the fold; now only the visible tiles (a windowful at most)
        // decode, and off-screen tiles follow when layout brings them into view. Decodes stay
        // bounded by the tile cache either way.
        if (TileImages.Get(render.Image.AbsoluteUri) is { } cached)
        {
            image.Source = cached;
        }
        else
        {
            image.Loaded += OnTileLoaded;
        }

        content.Children.Add(image);
        content.Children.Add(Text(name, "HisLabelTextStyle"));
        var tile = new ToggleButton
        {
            Content = content,
            IsChecked = chosen,
            Padding = new Thickness(8),
            CornerRadius = new CornerRadius(0),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(chosen ? 2 : 1),
            BorderBrush = Brush(chosen ? "HisingenInkBrush" : "HisingenHairlineBrush")
        };
        // The 2 DIP ink edge marks the choice; the system accent fill would hide the picture.
        tile.Resources["ToggleButtonBackgroundChecked"] = Brush("HisingenCanvasBrush");
        tile.Resources["ToggleButtonBackgroundCheckedPointerOver"] = Brush("HisingenStudioBrush");
        tile.Resources["ToggleButtonBackgroundCheckedPressed"] = Brush("HisingenStudioBrush");
        tile.Resources["ToggleButtonForegroundChecked"] = Brush("HisingenInkBrush");
        tile.Resources["ToggleButtonForegroundCheckedPointerOver"] = Brush("HisingenInkBrush");
        tile.Resources["ToggleButtonBorderBrushChecked"] = Brush("HisingenInkBrush");
        tile.Resources["ToggleButtonBorderBrushCheckedPointerOver"] = Brush("HisingenInkBrush");
        AutomationProperties.SetName(tile, name);
        tile.Click += (_, _) =>
        {
            // Pressing the chosen picture again keeps it chosen.
            tile.IsChecked = true;
            Choose?.Invoke(render.Code);
        };

        void OnTileLoaded(object sender, RoutedEventArgs e)
        {
            image.Loaded -= OnTileLoaded;
            // Loaded fires before the first arrange, when on-screen bounds are not yet
            // meaningful; the low-priority pass after it sees the laid-out tile.
            if (image.DispatcherQueue is { } queue
                && queue.TryEnqueue(
                    Microsoft.UI.Dispatching.DispatcherQueuePriority.Low,
                    () => TryDecodeTile(image, render)))
            {
                return;
            }

            TryDecodeTile(image, render);
        }

        return tile;
    }

    /// <summary>
    /// Decodes one deferred tile when it is on screen. Off-screen tiles stay pending and are
    /// re-checked on layout passes until they scroll or resize into view, then decode exactly
    /// once (a concurrent redraw may have cached the surface meanwhile, which is reused).
    /// </summary>
    private static void TryDecodeTile(Image image, CarRender render)
    {
        if (image.Source is not null)
        {
            return;
        }

        if (TileImages.Get(render.Image.AbsoluteUri) is { } cached)
        {
            image.Source = cached;
            return;
        }

        if (image.XamlRoot is null)
        {
            return;
        }

        if (IsTileOnScreen(image))
        {
            DecodeTileInto(image, render);
            return;
        }

        void OnLayout(object? sender, object args)
        {
            if (image.XamlRoot is null)
            {
                image.LayoutUpdated -= OnLayout;
                return;
            }

            if (IsTileOnScreen(image))
            {
                image.LayoutUpdated -= OnLayout;
                DecodeTileInto(image, render);
            }
        }

        image.LayoutUpdated += OnLayout;
        image.Unloaded += (_, _) => image.LayoutUpdated -= OnLayout;
    }

    /// <summary>Assigns the tile's bounded decode: display size, shared through the tile cache.</summary>
    private static void DecodeTileInto(Image image, CarRender render)
    {
        if (image.Source is null)
        {
            image.Source = TileImages.GetOrAdd(
                render.Image.AbsoluteUri,
                () => new BitmapImage { DecodePixelWidth = (int)TileWidth * 2, UriSource = render.Image });
        }
    }

    /// <summary>
    /// True when the tile's bounds intersect the XamlRoot bounds. Any failure to measure
    /// (not connected, no visual root) reports on-screen, so a tile decodes rather than
    /// staying blank because measurement was unavailable.
    /// </summary>
    private static bool IsTileOnScreen(Image image)
    {
        try
        {
            var root = image.XamlRoot;
            if (root is null)
            {
                return false;
            }

            var origin = image.TransformToVisual(null)
                .TransformPoint(new Windows.Foundation.Point(0, 0));
            var width = image.ActualWidth > 0 ? image.ActualWidth : TileWidth;
            var height = image.ActualHeight > 0 ? image.ActualHeight : TileWidth * 9 / 16;
            return TileOnScreen(origin.X, origin.Y, width, height, root.Size.Width, root.Size.Height);
        }
        catch (Exception)
        {
            return true;
        }
    }

    /// <summary>The pure intersection test behind <see cref="IsTileOnScreen"/>.</summary>
    internal static bool TileOnScreen(
        double left, double top, double width, double height, double rootWidth, double rootHeight) =>
        left < rootWidth && top < rootHeight && left + width > 0 && top + height > 0;

    /// <summary>The view's name, as the picker above lists it; an angle the app has no name for
    /// keeps its number.</summary>
    private static string NameOf(int code)
    {
        var angle = CarRenderCode.Angle(code);
        var view = angle switch
        {
            0 => AppStrings.Get("Settings.VehicleImage.SideProfile", "Side Profile"),
            1 => AppStrings.Get("Settings.VehicleImage.FrontThreeQuarter", "Front Three-Quarter"),
            2 => AppStrings.Get("Settings.VehicleImage.FrontDirect", "Front Direct"),
            3 => AppStrings.Get("Settings.VehicleImage.RearThreeQuarter", "Rear Three-Quarter"),
            4 => AppStrings.Get("Settings.VehicleImage.RearProfile", "Rear Profile"),
            5 => AppStrings.Get("Settings.VehicleImage.Overhead", "Overhead (Top-Down)"),
            _ => string.Format(CultureInfo.CurrentCulture, AppStrings.Get("CarGalleryPlain", "Angle {0}"), angle)
        };
        return CarRenderCode.IsOpaque(code)
            ? string.Format(
                CultureInfo.CurrentCulture,
                AppStrings.Get("CarGalleryBackground", "{0}, with background"), view)
            : view;
    }

    private static TextBlock Text(string value, string style)
    {
        var block = new TextBlock { Text = value, TextWrapping = TextWrapping.Wrap };
        if (Application.Current.Resources.TryGetValue(style, out var found))
        {
            block.Style = found as Style;
        }

        return block;
    }

    private static Brush? Brush(string key) =>
        Application.Current.Resources.TryGetValue(key, out var found) ? found as Brush : null;
}
