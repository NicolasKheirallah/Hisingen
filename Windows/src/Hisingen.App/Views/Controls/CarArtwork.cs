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

    private void Draw()
    {
        Content = null;
        Visibility = Visibility.Collapsed;
        AutomationProperties.SetName(this, ModelName ?? string.Empty);
        if (Image is { } render)
        {
            var picture = new Image
            {
                Source = new BitmapImage(render),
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
            var svg = XDocument.Load(System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "Cars", asset)).Root;
            if (svg is null || ViewSize(svg) is not var (width, height))
            {
                return;
            }

            var canvas = new Canvas { Width = width, Height = height };
            var ink = Application.Current.Resources["HisingenMutedBrush"] as Brush;
            foreach (var element in svg.Descendants().Where(node => node.Name.LocalName == "path"))
            {
                if (element.Attribute("d")?.Value is not { Length: > 0 } data)
                {
                    continue;
                }

                var rule = element.Attribute("fill-rule")?.Value == "evenodd" ? "F0 " : "F1 ";
                var geometry = (Geometry)XamlBindingHelper.ConvertValue(typeof(Geometry), rule + data);
                if (TransformOf(element.Parent) is { } transform)
                {
                    geometry.Transform = transform;
                }

                canvas.Children.Add(new ShapePath { Data = geometry, Fill = ink });
            }

            Content = new Viewbox { Child = canvas, Stretch = Stretch.Uniform };
            Visibility = Visibility.Visible;
        }
        catch (Exception exception)
        {
            // A missing or unreadable outline leaves the space empty; the readings still show.
            StartupLog.Write("car-outline", exception);
        }
    }

    private static (double Width, double Height)? ViewSize(XElement svg)
    {
        var parts = svg.Attribute("viewBox")?.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts is { Length: 4 }
            ? (Number(parts[2]), Number(parts[3]))
            : null;
    }

    /// <summary>The traced files wrap their paths in one "translate(x,y) scale(sx,sy)" group.</summary>
    private static MatrixTransform? TransformOf(XElement? group)
    {
        if (group?.Attribute("transform")?.Value is not { } text)
        {
            return null;
        }

        var match = Regex.Match(
            text, @"translate\(([-\d.]+),([-\d.]+)\)\s*scale\(([-\d.]+),([-\d.]+)\)",
            RegexOptions.CultureInvariant);
        return match.Success
            ? new MatrixTransform
            {
                Matrix = new Matrix(
                    Number(match.Groups[3].Value), 0, 0, Number(match.Groups[4].Value),
                    Number(match.Groups[1].Value), Number(match.Groups[2].Value))
            }
            : null;
    }

    private static double Number(string value) => double.Parse(value, CultureInfo.InvariantCulture);
}
