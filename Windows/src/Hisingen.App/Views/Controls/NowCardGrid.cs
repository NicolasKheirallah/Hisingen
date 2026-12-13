using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace Hisingen.App.Views;

/// <summary>
/// Lays the control cards out as DESIGN.md describes: three across, exactly four as two by two,
/// two columns when the panel is narrow, and one column at a very narrow width or a large text scale. Collapsed cards take no
/// cell, and a row is as tall as its tallest card, so a long translation grows the row.
/// </summary>
public sealed class NowCardGrid : Panel
{
    private const double NarrowWidth = 560d;
    private const double SingleColumnWidth = 360d;
    private const double LargeTextScale = 1.5d;
    private const double FallbackWidth = 640d;

    public static readonly DependencyProperty SpacingProperty = DependencyProperty.Register(
        nameof(Spacing), typeof(double), typeof(NowCardGrid),
        new PropertyMetadata(8d, (d, _) => ((NowCardGrid)d).InvalidateMeasure()));

    // The cards that take a cell, in order. Measure rebuilds it into this one buffer (a child's
    // visibility change invalidates the measure, so nothing is stale), and Arrange reuses it
    // instead of filtering the children a second time on every pass.
    private readonly List<UIElement> drawn = new();
    private double[] rowHeights = new double[0];
    private double cellWidth;
    private int columns = 1;

    /// <summary>Gap between cards, both ways.</summary>
    public double Spacing
    {
        get => (double)GetValue(SpacingProperty);
        set => SetValue(SpacingProperty, value);
    }

    internal static int ColumnsFor(int count, double width, double textScale)
    {
        if (width < SingleColumnWidth || textScale >= LargeTextScale)
        {
            return 1;
        }

        return width < NarrowWidth || count == 4 ? 2 : 3;
    }

    /// <summary>
    /// How many columns the card at <paramref name="index"/> covers. A lone card left on the last
    /// row of a multi-column grid (three cards in two columns) takes the whole row rather than
    /// sitting beside an empty cell.
    /// </summary>
    internal static int SpanFor(int index, int count, int columns) =>
        columns > 1 && index == count - 1 && index % columns == 0 ? columns : 1;

    protected override Size MeasureOverride(Size availableSize)
    {
        drawn.Clear();
        foreach (var child in Children)
        {
            if (child.Visibility != Visibility.Collapsed)
            {
                drawn.Add(child);
            }
        }

        if (drawn.Count == 0)
        {
            rowHeights = new double[0];
            return new Size(0, 0);
        }

        var width = double.IsInfinity(availableSize.Width) ? FallbackWidth : availableSize.Width;
        columns = ColumnsFor(drawn.Count, width, NowMotion.TextScaleFactor);
        cellWidth = Math.Max(0d, (width - Spacing * (columns - 1)) / columns);

        var rows = (drawn.Count + columns - 1) / columns;
        rowHeights = new double[rows];
        for (var index = 0; index < drawn.Count; index++)
        {
            var span = SpanFor(index, drawn.Count, columns);
            drawn[index].Measure(new Size(cellWidth * span + Spacing * (span - 1), double.PositiveInfinity));
            var row = index / columns;
            rowHeights[row] = Math.Max(rowHeights[row], drawn[index].DesiredSize.Height);
        }

        return new Size(width, rowHeights.Sum() + Spacing * (rows - 1));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var y = 0d;
        for (var row = 0; row < rowHeights.Length; row++)
        {
            for (var column = 0; column < columns; column++)
            {
                var index = row * columns + column;
                if (index >= drawn.Count)
                {
                    break;
                }

                var span = SpanFor(index, drawn.Count, columns);
                var width = cellWidth * span + Spacing * (span - 1);
                drawn[index].Arrange(new Rect(column * (cellWidth + Spacing), y, width, rowHeights[row]));
            }

            y += rowHeights[row] + Spacing;
        }

        return finalSize;
    }
}
