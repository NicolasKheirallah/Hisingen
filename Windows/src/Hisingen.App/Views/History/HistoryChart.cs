using System.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.System;

namespace Hisingen.App.Views.History;

/// <summary>How the values of one chart are encoded.</summary>
public enum HistoryChartKind
{
    Line,
    Bars,
    Points
}

/// <summary>A shape used for series markers. Auto keeps a stable per-series default.</summary>
public enum HistoryChartMarkerShape
{
    Auto,
    Circle,
    Square,
    Triangle,
    Diamond,
    None
}

/// <summary>One plotted value. X is a chart-space value; a timestamp is kept for the readout.</summary>
public readonly record struct HistoryChartPoint(double X, double Y, DateTimeOffset? Timestamp = null);

/// <summary>A named series distinguished by colour, dash pattern, and marker shape.</summary>
public sealed record HistoryChartSeries(
    string Title,
    IReadOnlyList<HistoryChartPoint> Points,
    bool Dashed = false,
    bool SquareMarker = false,
    double? MaxGapX = null,
    HistoryChartMarkerShape MarkerShape = HistoryChartMarkerShape.Auto);

/// <summary>A shaded interval behind the series, such as a cheapest slot or a paused band.</summary>
public readonly record struct HistoryChartBand(double From, double To, string Label);

/// <summary>Everything the chart draws and reads aloud, assembled from real readings.</summary>
public sealed record HistoryChartSpec(
    string Name,
    string Description,
    HistoryChartKind Kind,
    IReadOnlyList<HistoryChartSeries> Series,
    IReadOnlyList<HistoryChartBand> Bands,
    Func<double, string> FormatX,
    Func<double, string> FormatY,
    string DataTableText,
    double? MaxGapX = null,
    string? XAxisLabel = null,
    string? YAxisLabel = null,
    bool Loading = false,
    double? YFloor = null,
    double? YCeiling = null,
    bool IntegerYAxis = false);

/// <summary>
/// A no-animation WinUI chart with grid, unit labels, legend, accessible summary/table text, and
/// pointer/keyboard scrubbing.
/// </summary>
public sealed class HistoryChart : Canvas
{
    private const double DataChartHeight = 224;
    private const double EmptyChartHeight = 82;
    private const double LeftMargin = 58;
    private const double RightMargin = 14;
    private const double TopMargin = 52;
    private const double BottomMargin = 42;

    private HistoryChartSpec? spec;
    private readonly Line cursor = new();
    private readonly Border callout = new();
    private readonly TextBlock calloutText = new();
    private readonly List<(HistoryChartSeries Series, HistoryChartPoint Point)> scrubPoints = new();
    private double[] scrubXs = Array.Empty<double>();
    private IReadOnlyList<double> xTicks = Array.Empty<double>();
    private double plotLeft = LeftMargin;
    private double plotTop;
    private double plotWidth;
    private double plotHeight;
    private double minX;
    private double maxX;
    private double minY;
    private double maxY;
    private int scrubIndex = -1;
    private bool hasPlot;

    public HistoryChart()
    {
        Height = EmptyChartHeight;
        MinWidth = 220;
        HorizontalAlignment = HorizontalAlignment.Stretch;
        IsTabStop = true;
        // A Canvas with no background is hit-tested only where its children are drawn, so
        // hover used to die between lines/markers and only worked exactly on the ink. A
        // transparent background makes the whole plot area receive pointer events.
        Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0, 0, 0, 0));
        PointerMoved += OnPointerMoved;
        PointerPressed += OnPointerPressed;
        PointerExited += OnPointerExited;
        PointerCanceled += OnPointerExited;
        KeyDown += OnKeyDown;
        GotFocus += OnGotFocus;
        LostFocus += (_, _) => HideCursor();
        SizeChanged += (_, args) => Draw(args.NewSize.Width, args.NewSize.Height);
        cursor.IsHitTestVisible = false;
        callout.IsHitTestVisible = false;
        callout.Background = Brush("HisingenCanvasBrush");
        callout.BorderBrush = Brush("HisingenHairlineBrush");
        callout.BorderThickness = new Thickness(1);
        callout.Padding = new Thickness(5, 3, 5, 3);
        callout.Child = calloutText;
        calloutText.FontSize = 11;
        calloutText.Foreground = Brush("HisingenInkBrush");
        calloutText.TextWrapping = TextWrapping.Wrap;
        AutomationProperties.SetLiveSetting(this, AutomationLiveSetting.Polite);
        SetAccessibleState(null);
    }

    /// <summary>Replaces the whole drawing. Null and loading specs render explicit unavailable states.</summary>
    public void Render(HistoryChartSpec? value)
    {
        spec = value;
        Height = HasData(value) ? DataChartHeight : EmptyChartHeight;
        SetAccessibleState(value);
        if (ActualWidth > 0)
        {
            Draw(ActualWidth, Height);
        }
        else
        {
            // No layout yet: drop any cursor/readout left over from the previous spec.
            ResetCursor();
            scrubPoints.Clear();
            scrubXs = Array.Empty<double>();
            hasPlot = false;
        }
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        base.MeasureOverride(availableSize);
        var width = double.IsFinite(availableSize.Width) ? availableSize.Width : MinWidth;
        return new Size(Math.Max(MinWidth, width), Height);
    }

    private void Draw(double width, double height)
    {
        Children.Clear();
        ResetCursor();
        hasPlot = false;
        scrubPoints.Clear();
        scrubXs = Array.Empty<double>();
        plotLeft = LeftMargin;
        plotTop = TopMargin;
        plotWidth = Math.Max(1, width - LeftMargin - RightMargin);
        plotHeight = Math.Max(1, height - TopMargin - BottomMargin);
        if (width <= 0 || height <= 0)
        {
            return;
        }

        if (spec is { Loading: true })
        {
            DrawState(Text("LogChartLoading", "Loading chart…"));
            return;
        }

        if (!HasData(spec))
        {
            DrawState(Text("LogChartNotReported", "Not reported by this vehicle"));
            return;
        }

        var points = spec!.Series.SelectMany(series => series.Points)
            .Where(point => double.IsFinite(point.X) && double.IsFinite(point.Y))
            .ToArray();
        if (points.Length == 0)
        {
            DrawState(Text("LogChartNotReported", "Not reported by this vehicle"));
            return;
        }

        minX = points.Min(point => point.X);
        maxX = points.Max(point => point.X);
        if (Math.Abs(maxX - minX) < 1e-12)
        {
            minX -= 0.5;
            maxX += 0.5;
        }

        var yScale = HistoryChartRendering.Scale(
            points.Select(point => point.Y),
            includeZero: spec.Kind == HistoryChartKind.Bars,
            targetIntervals: plotHeight < 100 ? 3 : 4,
            floor: spec.YFloor,
            ceiling: spec.YCeiling,
            integerSteps: spec.IntegerYAxis);
        minY = yScale.Minimum;
        maxY = yScale.Maximum;
        // Wide labels (1 234 kWh) widen the gutter instead of being cut with an ellipsis.
        plotLeft = Math.Clamp(
            MeasureYLabels(yScale.Ticks) + 14, LeftMargin, Math.Max(LeftMargin, Math.Min(120, width * 0.4)));
        plotWidth = Math.Max(1, width - plotLeft - RightMargin);
        xTicks = HistoryChartRendering.XTicks(points.Select(point => point.X), width < 440 ? 3 : 5);
        hasPlot = true;
        IsTabStop = true;

        DrawBands();
        DrawGrid(yScale.Ticks);
        for (var index = 0; index < spec.Series.Count; index++)
        {
            var series = spec.Series[index];
            var colour = HistoryChartRendering.SeriesBrush(index);
            var valid = series.Points.Where(point => double.IsFinite(point.X) && double.IsFinite(point.Y));
            if (spec.Kind == HistoryChartKind.Bars)
            {
                DrawBars(series, index, valid, colour);
            }
            else
            {
                DrawLineOrPoints(series, index, valid, colour);
            }
        }

        DrawXAxis();
        DrawAxisTitles();
        DrawLegend();
        DrawCursor();

        scrubPoints.AddRange(spec.Series
            .SelectMany(series => series.Points
                .Where(point => double.IsFinite(point.X) && double.IsFinite(point.Y))
                .Select(point => (series, point))));
        scrubPoints.Sort(static (left, right) =>
        {
            var x = left.Point.X.CompareTo(right.Point.X);
            return x != 0 ? x : StringComparer.Ordinal.Compare(left.Series.Title, right.Series.Title);
        });
        scrubXs = scrubPoints.Select(entry => entry.Point.X).ToArray();
    }

    private double MeasureYLabels(IReadOnlyList<double> ticks)
    {
        var widest = 0d;
        foreach (var text in AxisTexts(ticks))
        {
            var probe = new TextBlock { Text = text, FontSize = 10, MaxLines = 1 };
            probe.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            widest = Math.Max(widest, probe.DesiredSize.Width);
        }

        return widest;
    }

    private IReadOnlyList<string> AxisTexts(IReadOnlyList<double> ticks) =>
        HistoryChartRendering.TrimZeroDecimals(
            ticks.Select(value => spec!.FormatY(value)).ToArray(),
            System.Globalization.CultureInfo.CurrentCulture.NumberFormat.NumberDecimalSeparator);

    private void OnGotFocus(object sender, RoutedEventArgs args)
    {
        // Keyboard focus has no visual of its own on a Canvas, so land on the latest reading:
        // the cursor and readout show where the chart is focused and what it holds.
        if (FocusState == FocusState.Keyboard && hasPlot && scrubIndex < 0 && scrubPoints.Count > 0)
        {
            Scrub(scrubPoints.Count - 1);
        }
    }

    private void DrawState(string text)
    {
        IsTabStop = false;
        var label = new TextBlock
        {
            Text = text,
            Foreground = Brush("HisingenMutedBrush"),
            FontSize = 13,
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = Math.Max(120, plotWidth),
            HorizontalAlignment = HorizontalAlignment.Left
        };
        Canvas.SetLeft(label, plotLeft);
        Canvas.SetTop(label, TopMargin / 2);
        Children.Add(label);
    }

    private void DrawBands()
    {
        foreach (var band in spec!.Bands)
        {
            if (!double.IsFinite(band.From) || !double.IsFinite(band.To) || band.To <= band.From)
            {
                continue;
            }

            var from = X(Math.Clamp(band.From, minX, maxX));
            var to = X(Math.Clamp(band.To, minX, maxX));
            if (to <= from)
            {
                continue;
            }

            if (to - from < 3)
            {
                // A marker (a software change) is a sliver of pale wash: draw it as a muted rule
                // so it stays visible against the canvas.
                var marker = (from + to) / 2;
                Children.Add(new Line
                {
                    X1 = marker,
                    X2 = marker,
                    Y1 = plotTop,
                    Y2 = plotTop + plotHeight,
                    Stroke = Brush("HisingenMutedBrush"),
                    StrokeThickness = 1.5,
                    StrokeDashArray = HistoryChartRendering.DoubleCollectionFrom(new[] { 3d, 2d })
                });
                continue;
            }

            var shade = new Rectangle
            {
                Width = to - from,
                Height = plotHeight,
                Fill = Brush("HisingenLiveWashBrush"),
                Opacity = 0.72
            };
            Canvas.SetLeft(shade, from);
            Canvas.SetTop(shade, plotTop);
            Children.Add(shade);
        }
    }

    private void DrawGrid(IReadOnlyList<double> ticks)
    {
        var labelsToShow = new HashSet<int>(
            HistoryChartRendering.LabelIndexesToShow(ticks.Select(Y).ToArray()));
        var axisTexts = AxisTexts(ticks);
        for (var index = 0; index < ticks.Count; index++)
        {
            var value = ticks[index];
            var y = Y(value);
            var major = Math.Abs(value) < minY - 1 ? false : Math.Abs(value) < 1e-12;
            AddRule(plotLeft, y, plotLeft + plotWidth, y, major ? 1.25 : 1, major ? 0.42 : 0.18);
            if (labelsToShow.Contains(index))
            {
                AddYAxisLabel(axisTexts[index], y);
            }
            var guide = plotTop + plotHeight * 0.5;
            if (Math.Abs(y - guide) < 1.5 || ticks.Count <= 4)
            {
                AddRule(plotLeft, y - 0.5, plotLeft + plotWidth, y - 0.5, 0.5, 0.08);
            }
        }

        foreach (var value in xTicks)
        {
            var x = X(value);
            AddRule(x, plotTop, x, plotTop + plotHeight, 0.75, 0.1);
        }
    }

    private void DrawLineOrPoints(
        HistoryChartSeries series,
        int index,
        IEnumerable<HistoryChartPoint> points,
        Brush brush)
    {
        var gap = series.MaxGapX ?? spec!.MaxGapX;
        var segments = HistoryChartRendering.Segments(points, gap);
        var shape = HistoryChartRendering.MarkerShape(series, index);
        var pattern = HistoryChartRendering.LinePattern(index, series.Dashed);
        foreach (var segment in segments)
        {
            if (segment.Count == 0)
            {
                continue;
            }

            if (spec!.Kind == HistoryChartKind.Line && segment.Count > 1)
            {
                var figure = new PathFigure
                {
                    StartPoint = new Point(X(segment[0].X), Y(segment[0].Y)),
                    IsClosed = false
                };
                for (var pointIndex = 1; pointIndex < segment.Count; pointIndex++)
                {
                    figure.Segments.Add(new LineSegment
                    {
                        Point = new Point(X(segment[pointIndex].X), Y(segment[pointIndex].Y))
                    });
                }

                var geometry = new PathGeometry();
                geometry.Figures.Add(figure);
                var path = new Microsoft.UI.Xaml.Shapes.Path
                {
                    Data = geometry,
                    Stroke = brush,
                    StrokeThickness = 2,
                    StrokeLineJoin = PenLineJoin.Round,
                    StrokeDashArray = ToCollection(pattern)
                };
                Children.Add(path);
            }

            var markerLimit = spec.Kind == HistoryChartKind.Points ? 500 : 80;
            var markerStride = Math.Max(1, (int)Math.Ceiling(segment.Count / (double)markerLimit));
            for (var pointIndex = 0; pointIndex < segment.Count; pointIndex += markerStride)
            {
                var point = segment[pointIndex];
                HistoryChartRendering.Marker(
                    this, new Point(X(point.X), Y(point.Y)), shape, brush,
                    spec.Kind == HistoryChartKind.Points ? 6 : 4.75);
            }

            if (segment.Count > 0 && (segment.Count - 1) % markerStride != 0)
            {
                var last = segment[^1];
                HistoryChartRendering.Marker(
                    this, new Point(X(last.X), Y(last.Y)), shape, brush,
                    spec.Kind == HistoryChartKind.Points ? 6 : 4.75);
            }
        }
    }

    private void DrawBars(
        HistoryChartSeries series,
        int seriesIndex,
        IEnumerable<HistoryChartPoint> points,
        Brush brush)
    {
        var groups = points.OrderBy(point => point.X).ToArray();
        if (groups.Length == 0)
        {
            return;
        }

        var allX = spec!.Series.SelectMany(item => item.Points)
            .Select(point => point.X)
            .Where(double.IsFinite)
            .Distinct()
            .Order()
            .ToArray();
        var groupWidth = plotWidth / Math.Max(1, allX.Length);
        var seriesWidth = groupWidth * 0.76 / Math.Max(1, spec.Series.Count);
        var barWidth = Math.Max(2, Math.Min(24, seriesWidth));
        var baseline = Y(0);
        var drawSeries = spec.Series.Where(item => item.Points.Count > 0).ToList();
        var drawIndex = drawSeries.IndexOf(series);
        foreach (var point in groups)
        {
            if (point.Y == 0)
            {
                continue;
            }

            var top = Math.Min(baseline, Y(point.Y));
            var bottom = Math.Max(baseline, Y(point.Y));
            var x = X(point.X);
            if (drawSeries.Count > 1)
            {
                x += (drawIndex - (drawSeries.Count - 1) / 2d) * Math.Max(2, barWidth + 1);
            }

            var bar = new Rectangle
            {
                Width = barWidth,
                Height = Math.Max(1, bottom - top),
                Fill = brush,
                Opacity = 0.88,
                RadiusX = 0,
                RadiusY = 0
            };
            Canvas.SetLeft(bar, x - barWidth / 2);
            Canvas.SetTop(bar, top);
            Children.Add(bar);
        }

        _ = seriesIndex;
    }

    private void DrawXAxis()
    {
        if (xTicks.Count > 0)
        {
            // Ticks sit on readings, which cluster: a label that would repeat its neighbour or
            // crowd it is left out, and the gridline stays.
            var texts = xTicks.Select(value => spec!.FormatX(value)).ToArray();
            var positions = xTicks.Select(X).ToArray();
            var shown = HistoryChartRendering.VisibleAxisLabels(positions, texts, 64);
            var spacing = double.PositiveInfinity;
            for (var index = 1; index < shown.Count; index++)
            {
                spacing = Math.Min(spacing, Math.Abs(positions[shown[index]] - positions[shown[index - 1]]));
            }

            var labelWidth = double.IsInfinity(spacing) ? 94 : Math.Clamp(spacing - 4, 32, 94);
            foreach (var index in shown)
            {
                AddXLabel(
                    texts[index],
                    index == 0 ? TextAlignment.Left : index == xTicks.Count - 1
                        ? TextAlignment.Right
                        : TextAlignment.Center,
                    positions[index],
                    labelWidth);
            }
        }
    }

    private void DrawAxisTitles()
    {
        if (!string.IsNullOrWhiteSpace(spec!.YAxisLabel))
        {
            var yLabel = new TextBlock
            {
                Text = spec.YAxisLabel,
                FontSize = 10.5,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = Brush("HisingenMutedBrush"),
                TextAlignment = TextAlignment.Left,
                Width = Math.Max(80, plotWidth)
            };
            Canvas.SetLeft(yLabel, 0);
            Canvas.SetTop(yLabel, 2);
            Children.Add(yLabel);
        }

        if (!string.IsNullOrWhiteSpace(spec.XAxisLabel))
        {
            var xLabel = new TextBlock
            {
                Text = spec.XAxisLabel,
                FontSize = 10.5,
                Foreground = Brush("HisingenMutedBrush"),
                TextAlignment = TextAlignment.Right,
                Width = Math.Min(180, plotWidth)
            };
            Canvas.SetLeft(xLabel, plotLeft + plotWidth - xLabel.Width);
            Canvas.SetTop(xLabel, plotTop + plotHeight + 23);
            Children.Add(xLabel);
        }
    }

    private void DrawLegend()
    {
        var entries = new List<HistoryChartLegendItem>();
        var kind = spec!.Kind switch
        {
            HistoryChartKind.Bars => HistoryChartLegendKind.Bars,
            HistoryChartKind.Points => HistoryChartLegendKind.Points,
            _ => HistoryChartLegendKind.Line
        };
        for (var index = 0; index < spec.Series.Count; index++)
        {
            var series = spec.Series[index];
            if (string.IsNullOrWhiteSpace(series.Title) || series.Points.Count == 0)
            {
                continue;
            }

            entries.Add(new HistoryChartLegendItem(
                series.Title,
                HistoryChartRendering.SeriesBrush(index),
                kind,
                HistoryChartRendering.MarkerShape(series, index),
                HistoryChartRendering.LinePattern(index, series.Dashed)));
        }

        foreach (var band in spec.Bands.Where(band => !string.IsNullOrWhiteSpace(band.Label)))
        {
            entries.Add(new HistoryChartLegendItem(
                band.Label,
                Brush("HisingenLiveWashBrush"),
                HistoryChartLegendKind.Band));
        }

        HistoryChartRendering.DrawLegend(this, entries, plotLeft, 26, plotWidth);
    }

    private void DrawCursor()
    {
        cursor.Stroke = Brush("HisingenInkBrush");
        cursor.StrokeThickness = 1;
        cursor.Opacity = 0.65;
        cursor.Visibility = Visibility.Collapsed;
        Children.Add(cursor);
        callout.Visibility = Visibility.Collapsed;
        Children.Add(callout);
    }

    private void AddYAxisLabel(string text, double y)
    {
        var label = new TextBlock
        {
            Text = text,
            FontSize = 10,
            Foreground = Brush("HisingenMutedBrush"),
            TextAlignment = TextAlignment.Right,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Width = plotLeft - 9,
            MaxLines = 1
        };
        Canvas.SetLeft(label, 0);
        Canvas.SetTop(label, y - 7);
        Children.Add(label);
    }

    private void AddXLabel(string text, TextAlignment alignment, double x, double width)
    {
        var left = alignment switch
        {
            TextAlignment.Left => x,
            TextAlignment.Right => x - width,
            _ => x - width / 2
        };
        var label = new TextBlock
        {
            Text = text,
            FontSize = 10,
            Foreground = Brush("HisingenMutedBrush"),
            TextAlignment = alignment,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1,
            Width = width
        };
        Canvas.SetLeft(label, Math.Clamp(left, plotLeft, Math.Max(plotLeft, plotLeft + plotWidth - width)));
        Canvas.SetTop(label, plotTop + plotHeight + 5);
        Children.Add(label);
    }

    private void AddRule(double x1, double y1, double x2, double y2, double thickness, double opacity)
    {
        Children.Add(new Line
        {
            X1 = x1,
            X2 = x2,
            Y1 = y1,
            Y2 = y2,
            Stroke = Brush("HisingenHairlineBrush"),
            StrokeThickness = thickness,
            Opacity = opacity
        });
    }

    private void OnPointerPressed(object sender, PointerRoutedEventArgs args)
    {
        if (hasPlot)
        {
            Focus(FocusState.Pointer);
            ScrubToX(args.GetCurrentPoint(this).Position.X);
            args.Handled = true;
        }
    }

    private void OnPointerMoved(object sender, PointerRoutedEventArgs args)
    {
        if (hasPlot)
        {
            ScrubToX(args.GetCurrentPoint(this).Position.X);
        }
    }

    private void OnPointerExited(object sender, PointerRoutedEventArgs args)
    {
        // A tap lifts the finger straight into PointerExited; keep the readout it just opened
        // until focus moves elsewhere.
        if (args.Pointer.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Touch)
        {
            return;
        }

        HideCursor();
    }

    private void OnKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (!hasPlot || scrubPoints.Count == 0)
        {
            return;
        }

        var from = scrubIndex < 0 ? -1 : scrubIndex;
        var next = args.Key switch
        {
            VirtualKey.Left or VirtualKey.Up =>
                Math.Max(0, (from < 0 ? scrubPoints.Count : from) - 1),
            VirtualKey.Right or VirtualKey.Down =>
                Math.Min(scrubPoints.Count - 1, from + 1),
            VirtualKey.PageUp => Math.Max(0, (from < 0 ? scrubPoints.Count : from) - 10),
            VirtualKey.PageDown => Math.Min(scrubPoints.Count - 1, (from < 0 ? -1 : from) + 10),
            VirtualKey.Home => 0,
            VirtualKey.End => scrubPoints.Count - 1,
            _ => -1
        };
        if (next < 0)
        {
            return;
        }

        args.Handled = true;
        Scrub(next);
    }

    private void ScrubToX(double x)
    {
        if (scrubPoints.Count == 0 || scrubXs.Length == 0)
        {
            return;
        }

        // Position is in this element's DIP space (WinUI applies DPI/ancestor transforms), the
        // same space the plot was drawn in. Clamping to the plot means every position inside
        // the plot resolves to the nearest displayed point; no dead zones at the edges.
        var targetX = HistoryChartRendering.DataValueForPosition(x, plotLeft, plotWidth, minX, maxX);
        var index = HistoryChartRendering.NearestIndex(scrubXs, targetX);
        if (index >= 0)
        {
            Scrub(index);
        }
    }

    private void Scrub(int index)
    {
        if ((uint)index >= (uint)scrubPoints.Count || spec is null)
        {
            return;
        }

        if (index == scrubIndex && cursor.Visibility == Visibility.Visible)
        {
            return;
        }

        scrubIndex = index;
        var selected = scrubPoints[index];
        var atX = X(selected.Point.X);
        var atY = Y(selected.Point.Y);
        cursor.X1 = atX;
        cursor.X2 = atX;
        cursor.Y1 = plotTop;
        cursor.Y2 = plotTop + plotHeight;
        cursor.Visibility = Visibility.Visible;
        calloutText.Text = Readout(selected);
        callout.MaxWidth = Math.Max(100, plotWidth * 0.72);
        callout.Measure(new Size(Math.Max(100, plotWidth), ActualHeight));
        var width = Math.Max(96, callout.DesiredSize.Width);
        Canvas.SetLeft(callout, Math.Clamp(
            atX - width / 2, plotLeft, Math.Max(plotLeft, plotLeft + plotWidth - width)));
        var calloutTopMax = Math.Max(
            plotTop + 4, plotTop + plotHeight - Math.Max(18, callout.DesiredSize.Height));
        Canvas.SetTop(callout, Math.Clamp(
            atY - callout.DesiredSize.Height - 7,
            plotTop + 4,
            calloutTopMax));
        callout.Visibility = Visibility.Visible;
        AutomationProperties.SetItemStatus(
            this,
            calloutText.Text + ". " + Text(
                "LogChartScrubHelp",
                "Use Left and Right arrows to inspect readings; Home and End jump to the edges."));
    }

    private string Readout((HistoryChartSeries Series, HistoryChartPoint Point) selected)
    {
        // Every series plotted at this X belongs in the readout. Several series share an X
        // (reported vs smoothed, four tyre pressures at one timestamp, the air-quality
        // threshold at the ends); showing only the first sorted point hid the rest.
        var (start, count) = HistoryChartRendering.EqualValueRange(scrubXs, scrubIndex);
        if (count <= 1)
        {
            return ReadoutOne(selected);
        }

        // One entry per series at this X: duplicate points of the same series carrying the
        // same value (replayed readings, shared buckets) must not repeat "Charge level: 62 %"
        // a dozen times. Distinct series values are preserved by the dedupe key.
        var entries = HistoryChartRendering.DistinctReadoutEntries(
            Enumerable.Range(start, count).Select(index =>
                (scrubPoints[index].Series.Title, spec!.FormatY(scrubPoints[index].Point.Y))));

        var text = new StringBuilder();
        text.Append(ReadoutPrefix(selected.Point));
        for (var index = 0; index < entries.Count; index++)
        {
            text.Append(index == 0 ? " · " : "; ");
            text.Append(entries[index].SeriesTitle);
            text.Append(": ");
            text.Append(entries[index].ValueText);
        }

        return text.ToString();
    }

    private string ReadoutOne((HistoryChartSeries Series, HistoryChartPoint Point) selected)
    {
        var text = new StringBuilder();
        text.Append(ReadoutPrefix(selected.Point));
        text.Append(" · ");
        text.Append(selected.Series.Title);
        text.Append(": ");
        text.Append(spec!.FormatY(selected.Point.Y));
        return text.ToString();
    }

    private string ReadoutPrefix(HistoryChartPoint point) =>
        point.Timestamp is { } timestamp
            ? HistoryChartRendering.InZone(timestamp, HistoryChartRendering.DisplayZone)
                .ToString("g", System.Globalization.CultureInfo.CurrentCulture)
            : spec!.FormatX(point.X);

    private void HideCursor()
    {
        cursor.Visibility = Visibility.Collapsed;
        callout.Visibility = Visibility.Collapsed;
        scrubIndex = -1;
        AutomationProperties.SetItemStatus(this, string.Empty);
    }

    private void ResetCursor()
    {
        scrubIndex = -1;
        cursor.Visibility = Visibility.Collapsed;
        callout.Visibility = Visibility.Collapsed;
    }

    private void SetAccessibleState(HistoryChartSpec? value)
    {
        if (value is null)
        {
            AutomationProperties.SetName(this, Text("LogHistoryChartName", "History chart"));
            AutomationProperties.SetHelpText(
                this,
                JoinAccessible(
                    Text("LogHistoryChartEmpty", "No readings are available."),
                    Text("LogChartScrubHelp",
                        "Use Left and Right arrows to inspect readings; Home and End jump to the edges.")));
            return;
        }

        AutomationProperties.SetName(this, value.Name);
        AutomationProperties.SetHelpText(
            this,
            JoinAccessible(
                value.Description,
                RangeSummary(value),
                HistoryChartRendering.TruncateTable(value.DataTableText),
                Text("LogChartScrubHelp",
                    "Use Left, Right, PageUp and PageDown arrows to inspect readings; Home and End jump to the edges.")));
    }

    /// <summary>Series, period and value range for the accessibility descriptor (LOG-22).</summary>
    private static string RangeSummary(HistoryChartSpec value)
    {
        var points = value.Series
            .SelectMany(series => series.Points)
            .Where(point => double.IsFinite(point.X) && double.IsFinite(point.Y))
            .ToArray();
        if (points.Length == 0)
        {
            return string.Empty;
        }

        var titles = value.Series
            .Where(series => series.Points.Count > 0 && !string.IsNullOrWhiteSpace(series.Title))
            .Select(series => series.Title)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var minPoint = points.MinBy(point => point.Y)!;
        var maxPoint = points.MaxBy(point => point.Y)!;
        return string.Format(
            System.Globalization.CultureInfo.CurrentCulture,
            Text("LogChartRangeSummary", "{0}. {1} to {2}. {3} to {4}."),
            string.Join(", ", titles),
            value.FormatX(points.Min(point => point.X)),
            value.FormatX(points.Max(point => point.X)),
            value.FormatY(minPoint.Y),
            value.FormatY(maxPoint.Y));
    }

    private double X(double value) =>
        plotLeft + Math.Clamp((value - minX) / (maxX - minX), -0.05, 1.05) * plotWidth;

    private double Y(double value) =>
        plotTop + plotHeight - Math.Clamp((value - minY) / (maxY - minY), -0.05, 1.05) * plotHeight;

    private static bool HasData(HistoryChartSpec? value) =>
        value is { Loading: false }
        && value.Series.Count > 0
        && value.Series.Any(series => series.Points.Any(point =>
            double.IsFinite(point.X) && double.IsFinite(point.Y)));

    private static DoubleCollection? ToCollection(IReadOnlyList<double> pattern) =>
        pattern.Count == 0 ? null : HistoryChartRendering.DoubleCollectionFrom(pattern);

    private static string JoinAccessible(params string?[] values) =>
        string.Join(". ", values.Where(value => !string.IsNullOrWhiteSpace(value)));

    private static Brush Brush(string key) =>
        HistoryChartRendering.Brush(
            key,
            key is "HisingenCanvasBrush" ? (byte)0xff : (byte)0xff);

    private static string Text(string key, string fallback) =>
        Platform.AppStrings.Get(key, fallback);
}
