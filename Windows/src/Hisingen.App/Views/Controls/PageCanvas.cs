using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace Hisingen.App.Views;

/// <summary>
/// Holds one page. It keeps native measurements on ordinary desktop windows and only begins
/// scaling on very wide canvases, so controls and section spacing do not become oversized before
/// the available width warrants it. The page always spans the full width.
/// </summary>
public sealed class PageCanvas : Panel
{
    private const double ScaleFromWidth = 1800d;
    private const double MaximumScale = 1.25d;
    private const double FallbackWidth = 640d;

    private double scale = 1d;

    internal static double ScaleFor(double width) => Math.Clamp(width / ScaleFromWidth, 1d, MaximumScale);

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = double.IsInfinity(availableSize.Width) ? FallbackWidth : availableSize.Width;
        scale = ScaleFor(width);
        var height = 0d;
        foreach (var child in Children)
        {
            // A page in a scroller has unbounded height; one that fills the window scrolls itself.
            child.Measure(new Size(width / scale, availableSize.Height / scale));
            height = Math.Max(height, child.DesiredSize.Height * scale);
        }

        return new Size(width, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        foreach (var child in Children)
        {
            child.RenderTransform = scale > 1d ? new ScaleTransform { ScaleX = scale, ScaleY = scale } : null;
            child.Arrange(new Rect(0d, 0d, finalSize.Width / scale, finalSize.Height / scale));
        }

        return finalSize;
    }
}
