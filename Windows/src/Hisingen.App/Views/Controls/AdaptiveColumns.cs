using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace Hisingen.App.Views;

/// <summary>
/// Page layout that follows the window: as many equal columns as fit, up to
/// <see cref="MaxColumns"/>. Each child goes to the shortest column in document order, so one
/// column reads exactly like a stack. The minimum column width grows with the system text scale,
/// so large text reflows before labels or controls are compressed. A <c>FullSpan</c> child takes a
/// row of its own, and a child with no height takes neither space nor spacing.
/// </summary>
public sealed class AdaptiveColumns : Panel
{
    public static readonly DependencyProperty MinColumnWidthProperty = Register(nameof(MinColumnWidth), 420d);
    public static readonly DependencyProperty ColumnSpacingProperty = Register(nameof(ColumnSpacing), 48d);
    public static readonly DependencyProperty RowSpacingProperty = Register(nameof(RowSpacing), 24d);

    public static readonly DependencyProperty MaxColumnsProperty = DependencyProperty.Register(
        nameof(MaxColumns), typeof(int), typeof(AdaptiveColumns),
        new PropertyMetadata(2, (d, _) => ((AdaptiveColumns)d).InvalidateMeasure()));

    public static readonly DependencyProperty FullSpanProperty = DependencyProperty.RegisterAttached(
        "FullSpan", typeof(bool), typeof(AdaptiveColumns), new PropertyMetadata(false));

    private readonly Dictionary<UIElement, Rect> slots = [];

    public double MinColumnWidth
    {
        get => (double)GetValue(MinColumnWidthProperty);
        set => SetValue(MinColumnWidthProperty, value);
    }

    public int MaxColumns
    {
        get => (int)GetValue(MaxColumnsProperty);
        set => SetValue(MaxColumnsProperty, value);
    }

    public double ColumnSpacing
    {
        get => (double)GetValue(ColumnSpacingProperty);
        set => SetValue(ColumnSpacingProperty, value);
    }

    public double RowSpacing
    {
        get => (double)GetValue(RowSpacingProperty);
        set => SetValue(RowSpacingProperty, value);
    }

    public static bool GetFullSpan(UIElement element) => (bool)element.GetValue(FullSpanProperty);

    public static void SetFullSpan(UIElement element, bool value) => element.SetValue(FullSpanProperty, value);

    protected override Size MeasureOverride(Size availableSize)
    {
        slots.Clear();
        var drawn = Children.Where(child => child.Visibility != Visibility.Collapsed).ToList();
        var width = double.IsInfinity(availableSize.Width) ? MinColumnWidth : availableSize.Width;
        var textScale = Math.Max(1d, NowMotion.TextScaleFactor);
        var minimum = MinColumnWidth * textScale;
        var fitting = (int)((width + ColumnSpacing) / (minimum + ColumnSpacing));
        var placed = drawn.Count(child => !GetFullSpan(child));
        var columns = Math.Clamp(fitting, 1, Math.Max(1, Math.Min(MaxColumns, placed)));
        var columnWidth = Math.Max(0d, (width - ColumnSpacing * (columns - 1)) / columns);
        var bottoms = new double[columns];

        foreach (var child in drawn)
        {
            var full = GetFullSpan(child);
            var childWidth = full ? width : columnWidth;
            child.Measure(new Size(childWidth, double.PositiveInfinity));
            var height = child.DesiredSize.Height;
            if (height <= 0d)
            {
                continue;
            }

            var column = full ? 0 : Array.IndexOf(bottoms, bottoms.Min());
            var edge = full ? bottoms.Max() : bottoms[column];
            var top = edge > 0d ? edge + RowSpacing : 0d;
            slots[child] = new Rect(column * (columnWidth + ColumnSpacing), top, childWidth, height);
            if (full)
            {
                Array.Fill(bottoms, top + height);
            }
            else
            {
                bottoms[column] = top + height;
            }
        }

        return new Size(width, bottoms.Max());
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var remeasure = false;
        foreach (var child in Children)
        {
            if (slots.TryGetValue(child, out var slot))
            {
                child.Arrange(slot);
            }
            else if (child.Visibility != Visibility.Collapsed && child.DesiredSize.Height > 0d)
            {
                // The child became visible after the last measure, so it has no slot. Draw it
                // full-width for this pass and ask for a measure that can place it properly;
                // otherwise it would be arranged at zero size until something forces a resize.
                child.Arrange(new Rect(0d, 0d, finalSize.Width, child.DesiredSize.Height));
                remeasure = true;
            }
            else
            {
                child.Arrange(new Rect(0d, 0d, 0d, 0d));
            }
        }

        if (remeasure)
        {
            InvalidateMeasure();
        }

        return finalSize;
    }

    private static DependencyProperty Register(string name, double fallback) => DependencyProperty.Register(
        name, typeof(double), typeof(AdaptiveColumns),
        new PropertyMetadata(fallback, (d, _) => ((AdaptiveColumns)d).InvalidateMeasure()));
}
