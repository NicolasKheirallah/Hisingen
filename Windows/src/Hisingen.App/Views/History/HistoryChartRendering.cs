using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;

namespace Hisingen.App.Views.History;

internal readonly record struct HistoryChartScale(
    double Minimum,
    double Maximum,
    double Step,
    IReadOnlyList<double> Ticks);

internal enum HistoryChartLegendKind
{
    Line,
    Points,
    Bars,
    Band
}

internal sealed record HistoryChartLegendItem(
    string Title,
    Brush Brush,
    HistoryChartLegendKind Kind,
    HistoryChartMarkerShape MarkerShape = HistoryChartMarkerShape.Circle,
    IReadOnlyList<double>? Dashes = null);

internal static class HistoryChartRendering
{
    private static readonly string[] SeriesBrushKeys =
    {
        "HisingenChartInfoBrush",
        "HisingenChartPositiveBrush",
        "HisingenChartAttentionBrush",
        "HisingenChartHealthBrush"
    };

    public static Brush SeriesBrush(int index) =>
        Brush(SeriesBrushKeys[Math.Abs(index) % SeriesBrushKeys.Length], 0xff);

    public static double[] LinePattern(int index, bool explicitlyDashed) =>
        explicitlyDashed
            ? new[] { 6d, 4d }
            : (index % 4) switch
            {
                0 => Array.Empty<double>(),
                1 => new[] { 2d, 3d },
                2 => new[] { 8d, 3d, 2d, 3d },
                _ => new[] { 10d, 3d }
            };

    public static HistoryChartMarkerShape MarkerShape(
        HistoryChartSeries series,
        int index)
    {
        if (series.MarkerShape != HistoryChartMarkerShape.Auto)
        {
            return series.MarkerShape;
        }

        if (series.SquareMarker)
        {
            return HistoryChartMarkerShape.Square;
        }

        return (HistoryChartMarkerShape)(1 + index % 4);
    }

    public static HistoryChartScale Scale(
        IEnumerable<double> values,
        bool includeZero,
        int targetIntervals = 4,
        double padding = 0.06)
    {
        var finite = values.Where(double.IsFinite).ToArray();
        if (finite.Length == 0)
        {
            return new HistoryChartScale(-1, 1, 0.5, new[] { -1d, -0.5d, 0d, 0.5d, 1d });
        }

        var minimum = finite.Min();
        var maximum = finite.Max();
        var nonNegative = minimum >= 0;
        var nonPositive = maximum <= 0;
        var span = maximum - minimum;
        var edge = span > 0
            ? span * Math.Clamp(padding, 0, 0.25)
            : Math.Max(1, Math.Max(Math.Abs(minimum), Math.Abs(maximum)) * 0.5);
        minimum -= edge;
        maximum += edge;
        if (includeZero)
        {
            minimum = nonNegative ? 0 : Math.Min(0, minimum);
            maximum = nonPositive ? 0 : Math.Max(0, maximum);
        }

        if (Math.Abs(maximum - minimum) < 1e-9)
        {
            minimum -= 1;
            maximum += 1;
        }

        var rawStep = (maximum - minimum) / Math.Max(2, targetIntervals);
        var step = NiceNumber(rawStep);
        var niceMinimum = Math.Floor(minimum / step) * step;
        var niceMaximum = Math.Ceiling(maximum / step) * step;
        var count = Math.Max(1, (int)Math.Round((niceMaximum - niceMinimum) / step));
        niceMaximum = niceMinimum + count * step;
        var ticks = Enumerable.Range(0, count + 1)
            .Select(index => NormaliseZero(niceMinimum + index * step))
            .ToArray();
        return new HistoryChartScale(niceMinimum, niceMaximum, step, ticks);
    }

    public static IReadOnlyList<double> XTicks(
        IEnumerable<double> values,
        int targetCount)
    {
        var distinct = values.Where(double.IsFinite).Distinct().Order().ToArray();
        if (distinct.Length <= targetCount)
        {
            return distinct;
        }

        var ticks = new List<double>(targetCount);
        for (var index = 0; index < targetCount; index++)
        {
            var source = (int)Math.Round(index * (distinct.Length - 1d) / (targetCount - 1d));
            ticks.Add(distinct[source]);
        }

        return ticks.Distinct().ToArray();
    }

    public static IReadOnlyList<double> TimeTicks(double maximum, int targetIntervals)
    {
        if (!double.IsFinite(maximum) || maximum <= 0)
        {
            return new[] { 0d };
        }

        var step = NiceNumber(maximum / Math.Max(2, targetIntervals));
        var ticks = new List<double> { 0 };
        for (var value = step; value < maximum - step * 0.2; value += step)
        {
            ticks.Add(value);
        }

        ticks.Add(maximum);
        return ticks.Distinct().ToArray();
    }

    /// <summary>
    /// Indexes of the axis labels to draw when ticks are closer than <paramref name="minimumGap"/>
    /// pixels apart. Labels thin greedily along the axis, but the first and last labels are always
    /// kept (an interior label is dropped instead so the ends stay the required minimum apart).
    /// Returned indexes follow the input order, which may run either way along the axis.
    /// </summary>
    public static IReadOnlyList<int> LabelIndexesToShow(
        IReadOnlyList<double> labelPositions,
        double minimumGap = 16)
    {
        ArgumentNullException.ThrowIfNull(labelPositions);
        if (labelPositions.Count == 0 || minimumGap <= 0 || !double.IsFinite(minimumGap))
        {
            return Enumerable.Range(0, labelPositions.Count).ToArray();
        }

        var order = Enumerable.Range(0, labelPositions.Count)
            .OrderBy(index => labelPositions[index])
            .ThenBy(index => index)
            .ToList();
        var kept = new List<int>();
        foreach (var index in order)
        {
            if (kept.Count == 0 || labelPositions[index] - labelPositions[kept[^1]] >= minimumGap)
            {
                kept.Add(index);
            }
        }

        var last = order[^1];
        if (kept[^1] != last)
        {
            while (kept.Count > 1 && labelPositions[last] - labelPositions[kept[^1]] < minimumGap)
            {
                kept.RemoveAt(kept.Count - 1);
            }

            kept.Add(last);
        }

        kept.Sort();
        return kept;
    }

    /// <summary>
    /// Index of the value in an ascending <paramref name="sortedValues"/> nearest to
    /// <paramref name="target"/>, or -1 for an empty set or a non-finite target. Targets outside
    /// the value range clamp to the first or last index, so a pointer anywhere inside the plot
    /// always resolves to a displayed point instead of a dead zone. Ties take the lower index.
    /// Pointer positions from WinUI are already in device-independent units relative to the
    /// element (the framework applies DPI and any ancestor render transform), so callers convert
    /// with <see cref="DataValueForPosition"/> in the same unit space the plot was drawn in;
    /// no physical-pixel scaling belongs here.
    /// </summary>
    public static int NearestIndex(IReadOnlyList<double> sortedValues, double target)
    {
        ArgumentNullException.ThrowIfNull(sortedValues);
        if (sortedValues.Count == 0 || !double.IsFinite(target))
        {
            return -1;
        }

        if (sortedValues.Count == 1)
        {
            return double.IsFinite(sortedValues[0]) ? 0 : -1;
        }

        // Lower bound: first index whose value is >= target (non-finite values sort last).
        var low = 0;
        var high = sortedValues.Count;
        while (low < high)
        {
            var middle = low + (high - low) / 2;
            if (sortedValues[middle] < target)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        var best = -1;
        var bestDistance = double.PositiveInfinity;
        foreach (var candidate in new[] { low - 1, low })
        {
            if (candidate < 0 || candidate >= sortedValues.Count)
            {
                continue;
            }

            var value = sortedValues[candidate];
            if (!double.IsFinite(value))
            {
                continue;
            }

            var distance = Math.Abs(value - target);
            if (distance < bestDistance)
            {
                best = candidate;
                bestDistance = distance;
            }
        }

        return best;
    }

    /// <summary>
    /// Converts a pointer position to a data value on a linear axis, clamping the position to
    /// the plot rectangle first. A degenerate plot or axis yields the axis minimum.
    /// </summary>
    public static double DataValueForPosition(
        double position,
        double plotLeft,
        double plotWidth,
        double minimum,
        double maximum)
    {
        if (!double.IsFinite(minimum) || !double.IsFinite(maximum) || maximum <= minimum)
        {
            return double.IsFinite(minimum) ? minimum : 0;
        }

        if (!double.IsFinite(position) || !double.IsFinite(plotLeft)
            || !double.IsFinite(plotWidth) || plotWidth <= 0)
        {
            return minimum;
        }

        var fraction = Math.Clamp((position - plotLeft) / plotWidth, 0d, 1d);
        return minimum + fraction * (maximum - minimum);
    }

    /// <summary>The plot position of a data value, clamped to the plot rectangle.</summary>
    public static double PositionForDataValue(
        double value,
        double plotLeft,
        double plotWidth,
        double minimum,
        double maximum)
    {
        if (!double.IsFinite(minimum) || !double.IsFinite(maximum) || maximum <= minimum
            || !double.IsFinite(plotLeft) || !double.IsFinite(plotWidth) || plotWidth <= 0)
        {
            return double.IsFinite(plotLeft) ? plotLeft : 0;
        }

        if (!double.IsFinite(value))
        {
            return plotLeft;
        }

        var fraction = Math.Clamp((value - minimum) / (maximum - minimum), 0d, 1d);
        return plotLeft + fraction * plotWidth;
    }

    /// <summary>
    /// The contiguous range of indexes in an ascending list sharing the value at
    /// <paramref name="index"/>. Multi-series charts plot several series at one X (same
    /// timestamp or bucket); hover must report every series in the group, not whichever point
    /// happened to sort first at that X.
    /// </summary>
    public static (int Start, int Count) EqualValueRange(IReadOnlyList<double> sortedValues, int index)
    {
        ArgumentNullException.ThrowIfNull(sortedValues);
        if ((uint)index >= (uint)sortedValues.Count)
        {
            return (0, 0);
        }

        var value = sortedValues[index];
        var start = index;
        while (start > 0 && sortedValues[start - 1] == value)
        {
            start--;
        }

        var end = index;
        while (end + 1 < sortedValues.Count && sortedValues[end + 1] == value)
        {
            end++;
        }

        return (start, end - start + 1);
    }

    /// <summary>
    /// The grouped hover readout entries with identical series-and-value repeats removed, in
    /// first-seen order. A series can contribute the same point several times at one X (the
    /// history store replays a reading, or several samples share a bucket); repeating
    /// "Charge level: 62 %" once per duplicate hid nothing but drowned the distinct series.
    /// Distinct values for the same series, and the same value under different series, stay.
    /// </summary>
    public static IReadOnlyList<(string SeriesTitle, string ValueText)> DistinctReadoutEntries(
        IEnumerable<(string SeriesTitle, string ValueText)> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var seen = new HashSet<(string SeriesTitle, string ValueText)>();
        var distinct = new List<(string SeriesTitle, string ValueText)>();
        foreach (var entry in entries)
        {
            if (seen.Add(entry))
            {
                distinct.Add(entry);
            }
        }

        return distinct;
    }

    /// <summary>
    /// Whether a day-based time axis should label ticks by time of day rather than date. Below
    /// a day of span every date label would be identical ("11 dec." three times), which says
    /// nothing about where along the day a tick sits.
    /// </summary>
    public static bool UsesTimeOfDayAxisLabels(double spanDays) =>
        double.IsFinite(spanDays) && spanDays >= 0 && spanDays < 1;

    /// <summary>
    /// One label of a day-based time axis: time of day when the whole span fits inside a day,
    /// the date otherwise. The caller picks the span once from its plotted range so every tick
    /// uses the same granularity.
    /// </summary>
    public static string DayAxisLabel(
        DateTimeOffset origin,
        double days,
        double spanDays,
        IFormatProvider provider) =>
        origin.AddDays(days).ToString(
            UsesTimeOfDayAxisLabels(spanDays) ? "HH:mm" : "d MMM",
            provider);

    public static IReadOnlyList<IReadOnlyList<HistoryChartPoint>> Segments(
        IEnumerable<HistoryChartPoint> source,
        double? maxGapX)
    {
        var ordered = source
            .Where(point => double.IsFinite(point.X) && double.IsFinite(point.Y))
            .OrderBy(point => point.X)
            .ThenBy(point => point.Timestamp)
            .ToArray();
        if (ordered.Length == 0)
        {
            return Array.Empty<IReadOnlyList<HistoryChartPoint>>();
        }

        var segments = new List<IReadOnlyList<HistoryChartPoint>>();
        var current = new List<HistoryChartPoint> { ordered[0] };
        var explicitGap = maxGapX is > 0 and double finite ? maxGapX : null;
        var inferredTimeGap = explicitGap is null ? InferredTimeGap(ordered) : null;
        var inferredXGap = explicitGap is null && inferredTimeGap is null
            ? InferredXGap(ordered)
            : null;
        for (var index = 1; index < ordered.Length; index++)
        {
            var previous = ordered[index - 1];
            var point = ordered[index];
            var split = explicitGap is { } gap && point.X - previous.X > gap;
            if (!split && inferredTimeGap is { } timeGap
                && previous.Timestamp is { } previousTime
                && point.Timestamp is { } pointTime)
            {
                split = pointTime - previousTime > timeGap;
            }

            if (!split && inferredXGap is { } xGap)
            {
                split = point.X - previous.X > xGap;
            }

            if (split)
            {
                segments.Add(current);
                current = new List<HistoryChartPoint>();
            }

            current.Add(point);
        }

        segments.Add(current);
        return segments;
    }

    public static double[]? DashArray(IReadOnlyList<double>? values)
    {
        if (values is null || values.Count == 0)
        {
            return null;
        }

        return values.ToArray();
    }

    public static DoubleCollection DoubleCollectionFrom(IEnumerable<double> values)
    {
        var result = new DoubleCollection();
        foreach (var value in values)
        {
            result.Add(value);
        }

        return result;
    }

    public static int DrawLegend(
        Canvas canvas,
        IReadOnlyList<HistoryChartLegendItem> entries,
        double left,
        double top,
        double width)
    {
        var x = 0d;
        var row = 0;
        foreach (var entry in entries)
        {
            if (string.IsNullOrWhiteSpace(entry.Title))
            {
                continue;
            }

            var itemWidth = Math.Min(width, Math.Max(78, 42 + entry.Title.Length * 6.2));
            if (x > 0 && x + itemWidth > width)
            {
                row++;
                x = 0;
            }

            DrawLegendSample(canvas, entry, left + x, top + row * 18);
            var label = new TextBlock
            {
                Text = entry.Title,
                FontSize = 10.5,
                Foreground = Brush("HisingenMutedBrush", 0xff),
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = Math.Max(44, itemWidth - 26)
            };
            Canvas.SetLeft(label, left + x + 25);
            Canvas.SetTop(label, top + row * 18 - 7);
            canvas.Children.Add(label);
            x += itemWidth;
        }

        return row + (entries.Count > 0 ? 1 : 0);
    }

    public static int LegendRows(
        IReadOnlyList<HistoryChartLegendItem> entries,
        double width)
    {
        var x = 0d;
        var row = 0;
        foreach (var entry in entries.Where(entry => !string.IsNullOrWhiteSpace(entry.Title)))
        {
            var itemWidth = Math.Min(width, Math.Max(78, 42 + entry.Title.Length * 6.2));
            if (x > 0 && x + itemWidth > width)
            {
                row++;
                x = 0;
            }

            x += itemWidth;
        }

        return entries.Count > 0 ? row + 1 : 0;
    }

    public static void Marker(
        Canvas canvas,
        Point point,
        HistoryChartMarkerShape shape,
        Brush brush,
        double size = 5)
    {
        if (shape == HistoryChartMarkerShape.None)
        {
            return;
        }

        Shape marker = shape switch
        {
            HistoryChartMarkerShape.Square => new Rectangle(),
            HistoryChartMarkerShape.Triangle => Triangle(point, size),
            HistoryChartMarkerShape.Diamond => Diamond(point, size),
            _ => new Ellipse()
        };
        marker.Fill = brush;
        marker.Stroke = Brush("HisingenCanvasBrush", 0xff);
        marker.StrokeThickness = 0.75;
        if (marker is FrameworkElement element)
        {
            element.Width = size;
            element.Height = size;
        }

        if (shape is HistoryChartMarkerShape.Circle or HistoryChartMarkerShape.Square)
        {
            Canvas.SetLeft(marker, point.X - size / 2);
            Canvas.SetTop(marker, point.Y - size / 2);
        }

        canvas.Children.Add(marker);
    }

    public static Brush Brush(string key, byte fallbackAlpha)
    {
        try
        {
            if (Application.Current.Resources.TryGetValue(key, out var resource) && resource is Brush brush)
            {
                return brush;
            }
        }
        catch (Exception)
        {
            // Drawing can run before a window applies the application theme.
        }

        return new SolidColorBrush(
            Windows.UI.Color.FromArgb(fallbackAlpha, 102, 102, 102));
    }

    private static TimeSpan? InferredTimeGap(IReadOnlyList<HistoryChartPoint> points)
    {
        var gaps = new List<double>();
        for (var index = 1; index < points.Count; index++)
        {
            if (points[index - 1].Timestamp is { } from && points[index].Timestamp is { } to)
            {
                var ticks = (to - from).Ticks;
                if (ticks > 0)
                {
                    gaps.Add(ticks);
                }
            }
        }

        var median = Median(gaps);
        return median is > 0 ? TimeSpan.FromTicks((long)(median.Value * 2.5)) : null;
    }

    private static double? InferredXGap(IReadOnlyList<HistoryChartPoint> points)
    {
        var gaps = new List<double>();
        for (var index = 1; index < points.Count; index++)
        {
            var gap = points[index].X - points[index - 1].X;
            if (gap > 0 && double.IsFinite(gap))
            {
                gaps.Add(gap);
            }
        }

        var median = Median(gaps);
        return median is > 0 ? median * 3 : null;
    }

    private static double? Median(List<double> values)
    {
        if (values.Count == 0)
        {
            return null;
        }

        values.Sort();
        var middle = values.Count / 2;
        return values.Count % 2 == 0
            ? (values[middle - 1] + values[middle]) / 2
            : values[middle];
    }

    private static double NiceNumber(double value)
    {
        if (!double.IsFinite(value) || value <= 0)
        {
            return 1;
        }

        var exponent = Math.Floor(Math.Log10(value));
        var fraction = value / Math.Pow(10, exponent);
        var nice = fraction switch
        {
            < 1.5 => 1,
            < 3 => 2,
            < 7 => 5,
            _ => 10
        };
        return nice * Math.Pow(10, exponent);
    }

    private static double NormaliseZero(double value) =>
        Math.Abs(value) < 1e-12 ? 0 : value;

    private static void DrawLegendSample(
        Canvas canvas,
        HistoryChartLegendItem entry,
        double left,
        double top)
    {
        if (entry.Kind is HistoryChartLegendKind.Bars or HistoryChartLegendKind.Band)
        {
            var sample = new Rectangle
            {
                Width = 16,
                Height = entry.Kind == HistoryChartLegendKind.Band ? 8 : 5,
                Fill = entry.Brush,
                Opacity = entry.Kind == HistoryChartLegendKind.Band ? 0.24 : 0.88
            };
            Canvas.SetLeft(sample, left);
            Canvas.SetTop(sample, top - sample.Height / 2);
            canvas.Children.Add(sample);
            return;
        }

        if (entry.Kind == HistoryChartLegendKind.Line)
        {
            var dashes = DashArray(entry.Dashes);
            var line = new Line
            {
                X1 = left,
                X2 = left + 16,
                Y1 = top,
                Y2 = top,
                Stroke = entry.Brush,
                StrokeThickness = 1.75,
                StrokeDashArray = dashes is null ? null : DoubleCollectionFrom(dashes)
            };
            canvas.Children.Add(line);
        }

        Marker(canvas, new Point(left + 8, top), entry.MarkerShape, entry.Brush, 4.5);
    }

    private static Microsoft.UI.Xaml.Shapes.Path Triangle(Point point, double size)
    {
        var half = size / 2;
        var figure = new PathFigure
        {
            StartPoint = new Point(point.X, point.Y - half),
            IsClosed = true
        };
        figure.Segments.Add(new LineSegment { Point = new Point(point.X - half, point.Y + half) });
        figure.Segments.Add(new LineSegment { Point = new Point(point.X + half, point.Y + half) });
        var geometry = new PathGeometry();
        geometry.Figures.Add(figure);
        return new Microsoft.UI.Xaml.Shapes.Path { Data = geometry };
    }

    private static Microsoft.UI.Xaml.Shapes.Path Diamond(Point point, double size)
    {
        var half = size / 2;
        var figure = new PathFigure
        {
            StartPoint = new Point(point.X, point.Y - half),
            IsClosed = true
        };
        figure.Segments.Add(new LineSegment { Point = new Point(point.X + half, point.Y) });
        figure.Segments.Add(new LineSegment { Point = new Point(point.X, point.Y + half) });
        figure.Segments.Add(new LineSegment { Point = new Point(point.X - half, point.Y) });
        var geometry = new PathGeometry();
        geometry.Figures.Add(figure);
        return new Microsoft.UI.Xaml.Shapes.Path { Data = geometry };
    }
}
