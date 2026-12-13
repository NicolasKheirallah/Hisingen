using System.Text;
using Hisingen.App.Platform;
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

/// <summary>One reading on a session's time axis. Minute is measured from the session start.</summary>
public readonly record struct SessionChartPoint(double Minute, double Value);

/// <summary>A cheapest-hours interval on the session's time axis, in minutes from the start.</summary>
public readonly record struct SessionChartBand(double From, double To);

/// <summary>
/// Everything the session chart draws. Power and price are only the readings the charger reported;
/// a missing series is left out, never zero-filled.
/// </summary>
public sealed record SessionChartData(
    string Name,
    string Description,
    double DurationMinutes,
    IReadOnlyList<SessionChartPoint> Power,
    IReadOnlyList<SessionChartPoint> Price,
    double? AveragePrice,
    IReadOnlyList<SessionChartBand> CheapestHours,
    Func<double, string> FormatTime,
    string DataTableText,
    Func<double, string>? FormatPower = null,
    Func<double, string>? FormatPrice = null,
    double? PowerLimitKw = null);

/// <summary>
/// Charging power and price on separate, labelled scales with a shared time scrub.
/// </summary>
public sealed class SessionPowerPriceChart : Canvas
{
    private const double DataChartHeight = 238;
    private const double EmptyChartHeight = 82;
    private const double LeftMargin = 58;
    private const double RightMargin = 14;
    private const double LegendTop = 12;
    private const double PowerTop = 48;
    private const double PowerBottom = 112;
    private const double PriceTop = 132;
    private const double PriceBottom = 194;
    private const double AxisY = 204;
    private const double LabelY = 211;
    private const double MaxSampleGapMinutes = 15;

    private SessionChartData? data;
    private readonly Line cursor = new();
    private readonly Border callout = new();
    private readonly TextBlock calloutText = new();
    private readonly List<(SessionChartPoint Point, bool IsPrice)> scrubPoints = [];
    private double[] scrubMinutes = [];
    private int scrubIndex = -1;
    private double endMinute;
    private double plotWidth;
    private bool hasData;

    public SessionPowerPriceChart()
    {
        Height = EmptyChartHeight;
        MinWidth = 220;
        HorizontalAlignment = HorizontalAlignment.Stretch;
        IsTabStop = false;
        // See HistoryChart: without a background the Canvas only receives pointer events
        // over drawn ink, so hover over the empty plot between the two lines was dead.
        Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0, 0, 0, 0));
        PointerMoved += OnPointerMoved;
        PointerPressed += OnPointerPressed;
        PointerExited += (_, args) =>
        {
            // A tap lifts straight into PointerExited; keep that readout until focus moves.
            if (args.Pointer.PointerDeviceType != Microsoft.UI.Input.PointerDeviceType.Touch)
            {
                HideCursor();
            }
        };
        PointerCanceled += (_, _) => HideCursor();
        KeyDown += OnKeyDown;
        GotFocus += (_, _) =>
        {
            // A Canvas draws no focus ring: show the latest reading so keyboard focus is visible.
            if (FocusState == FocusState.Keyboard && hasData && scrubIndex < 0 && scrubPoints.Count > 0)
            {
                Scrub(scrubPoints.Count - 1);
            }
        };
        LostFocus += (_, _) => HideCursor();
        SizeChanged += (_, args) => Draw(args.NewSize.Width);
        cursor.IsHitTestVisible = false;
        callout.IsHitTestVisible = false;
        callout.Background = Brush("HisingenCanvasBrush", 1);
        callout.BorderBrush = Brush("HisingenHairlineBrush", 1);
        callout.BorderThickness = new Thickness(1);
        callout.Padding = new Thickness(5, 3, 5, 3);
        callout.Child = calloutText;
        calloutText.FontSize = 11;
        calloutText.Foreground = Brush("HisingenInkBrush", 1);
        calloutText.TextWrapping = TextWrapping.Wrap;
        AutomationProperties.SetLiveSetting(this, AutomationLiveSetting.Polite);
        AutomationProperties.SetName(
            this, AppStrings.Get("LogSessionChartTitle", "Charging power and price"));
    }

    /// <summary>Replaces the drawing. A null value draws the explicit not-reported state.</summary>
    public void Render(SessionChartData? value)
    {
        data = value;
        hasData = value is not null && (value.Power.Count > 0 || value.Price.Count > 0);
        Height = hasData ? DataChartHeight : EmptyChartHeight;
        IsTabStop = hasData;
        AutomationProperties.SetName(
            this, value?.Name ?? AppStrings.Get("LogSessionChartTitle", "Charging power and price"));
        AutomationProperties.SetHelpText(
            this,
            value is null
                ? AppStrings.Get("LogChartNotReported", "Not reported by this vehicle")
                : string.Join(". ", new[]
                {
                    value.Description,
                    RangeSummary(value),
                    HistoryChartRendering.TruncateTable(value.DataTableText),
                    AppStrings.Get(
                        "LogChartScrubHelp",
                        "Use Left, Right, PageUp and PageDown arrows to inspect readings; Home and End jump to the edges")
                }.Where(part => !string.IsNullOrWhiteSpace(part))));
        if (ActualWidth > 0)
        {
            Draw(ActualWidth);
        }
        else
        {
            ResetCursor();
            scrubPoints.Clear();
            scrubMinutes = [];
        }
    }

    /// <summary>Period and per-series ranges for the accessibility descriptor (LOG-22).</summary>
    private static string RangeSummary(SessionChartData value)
    {
        var parts = new List<string>
        {
            string.Format(
                System.Globalization.CultureInfo.CurrentCulture,
                Text("LogSessionChartTimeRange", "{0} to {1}"),
                value.FormatTime(0),
                value.FormatTime(Math.Max(value.DurationMinutes, 0)))
        };
        if (value.Power.Count > 0)
        {
            var formatPower = value.FormatPower ?? (v =>
                v.ToString("0.#", System.Globalization.CultureInfo.CurrentCulture) + " kW");
            parts.Add(string.Format(
                System.Globalization.CultureInfo.CurrentCulture,
                Text("LogSessionChartPowerRange", "Power {0} to {1}"),
                formatPower(value.Power.Min(point => point.Value)),
                formatPower(value.Power.Max(point => point.Value))));
        }

        if (value.Price.Count > 0)
        {
            var formatPrice = value.FormatPrice ?? (v =>
                v.ToString("0.00", System.Globalization.CultureInfo.CurrentCulture));
            parts.Add(string.Format(
                System.Globalization.CultureInfo.CurrentCulture,
                Text("LogSessionChartPriceRange", "Price {0} to {1}"),
                formatPrice(value.Price.Min(point => point.Value)),
                formatPrice(value.Price.Max(point => point.Value))));
        }

        return string.Join(". ", parts);
    }

    private void Draw(double width)
    {
        Children.Clear();
        scrubPoints.Clear();
        scrubMinutes = [];
        ResetCursor();
        plotWidth = Math.Max(1, width - LeftMargin - RightMargin);
        if (data is null || !hasData)
        {
            DrawState(AppStrings.Get("LogChartNotReported", "Not reported by this vehicle"));
            return;
        }

        endMinute = Math.Max(
            data.DurationMinutes,
            Math.Max(
                data.Power.Select(point => point.Minute).DefaultIfEmpty(0).Max(),
                data.Price.Select(point => point.Minute).DefaultIfEmpty(0).Max()));
        if (endMinute <= 0)
        {
            endMinute = 1;
        }

        DrawBands();
        DrawGridAndAxes();
        DrawPower();
        DrawPrice();
        DrawTimeAxis();
        DrawLegend();
        DrawCursor();

        scrubPoints.AddRange(data.Power.Select(point => (point, false)));
        scrubPoints.AddRange(data.Price.Select(point => (point, true)));
        scrubPoints.Sort((left, right) => left.Point.Minute.CompareTo(right.Point.Minute));
        scrubMinutes = scrubPoints.Select(entry => entry.Point.Minute).ToArray();
    }

    private void DrawState(string text)
    {
        IsTabStop = false;
        var label = new TextBlock
        {
            Text = text,
            Foreground = Brush("HisingenMutedBrush", 1),
            FontSize = 13,
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = Math.Max(120, plotWidth)
        };
        Canvas.SetLeft(label, LeftMargin);
        Canvas.SetTop(label, 22);
        Children.Add(label);
    }

    private void DrawBands()
    {
        foreach (var band in data!.CheapestHours)
        {
            if (band.To <= band.From)
            {
                continue;
            }

            var from = X(Math.Max(0, band.From));
            var to = X(Math.Min(endMinute, band.To));
            if (to <= from)
            {
                continue;
            }

            var shade = new Rectangle
            {
                Width = Math.Max(1, to - from),
                Height = AxisY - PowerTop,
                Fill = Brush("HisingenLiveWashBrush", 1),
                Opacity = 0.78
            };
            Canvas.SetLeft(shade, from);
            Canvas.SetTop(shade, PowerTop);
            Children.Add(shade);
        }
    }

    private void DrawGridAndAxes()
    {
        foreach (var y in new[] { PowerTop, (PowerTop + PowerBottom) / 2, PowerBottom })
        {
            AddRule(LeftMargin, y, LeftMargin + plotWidth, y, 1, y == PowerBottom ? 0.3 : 0.12);
        }

        foreach (var y in new[] { PriceTop, (PriceTop + PriceBottom) / 2, PriceBottom })
        {
            AddRule(LeftMargin, y, LeftMargin + plotWidth, y, 1, y == PriceBottom ? 0.3 : 0.12);
        }

        AddAxisTitle("kW", 0, PowerTop - 18);
        if (data!.FormatPrice is not null && data.Price.Count > 0)
        {
            AddAxisTitle(
                HistoryChartRendering.UnitSuffix(
                    data.FormatPrice(data.Price.Max(point => point.Value)), "/kWh"),
                0,
                PriceTop - 18);
        }
        else
        {
            AddAxisTitle("/kWh", 0, PriceTop - 18);
        }
    }

    private void DrawPower()
    {
        if (data!.Power.Count == 0)
        {
            return;
        }

        var powerValues = data.Power.Select(point => point.Value).ToList();
        if (data.PowerLimitKw is > 0 && double.IsFinite(data.PowerLimitKw.Value))
        {
            powerValues.Add(data.PowerLimitKw.Value);
        }

        var scale = HistoryChartRendering.Scale(
            powerValues,
            includeZero: true,
            targetIntervals: 3);
        Func<double, double> y = value =>
            PowerBottom - (value - scale.Minimum) / (scale.Maximum - scale.Minimum)
            * (PowerBottom - PowerTop);
        var format = data.FormatPower ?? (value =>
            value.ToString("0.#", System.Globalization.CultureInfo.CurrentCulture) + " kW");
        AddYAxisLabels(scale.Ticks, y, format);

        var segments = Segments(data.Power);
        foreach (var segment in segments)
        {
            DrawLine(segment, y, Brush("HisingenChartAttentionBrush", 1), 2, null, true);
        }

        if (data.PowerLimitKw is > 0 && double.IsFinite(data.PowerLimitKw.Value))
        {
            var limit = new[]
            {
                new SessionChartPoint(0, data.PowerLimitKw.Value),
                new SessionChartPoint(endMinute, data.PowerLimitKw.Value)
            };
            DrawLine(limit, y, Brush("HisingenChartInfoBrush", 1), 1,
                new DoubleCollection { 4, 4 }, false);
        }
    }

    private void DrawPrice()
    {
        if (data!.Price.Count == 0)
        {
            return;
        }

        var values = data.Price.Select(point => point.Value).ToList();
        if (data.AveragePrice is { } average)
        {
            values.Add(average);
        }

        var scale = HistoryChartRendering.Scale(values, includeZero: false, targetIntervals: 3);
        Func<double, double> y = value =>
            PriceBottom - (value - scale.Minimum) / (scale.Maximum - scale.Minimum)
            * (PriceBottom - PriceTop);
        var format = data.FormatPrice ?? (value =>
            value.ToString("0.00", System.Globalization.CultureInfo.CurrentCulture));
        AddYAxisLabels(scale.Ticks, y, format);

        foreach (var segment in Segments(data.Price))
        {
            if (segment.Count == 0)
            {
                continue;
            }

            var steps = new List<SessionChartPoint>();
            for (var index = 0; index < segment.Count; index++)
            {
                var point = segment[index];
                var stop = index + 1 < segment.Count
                    ? segment[index + 1].Minute
                    : Math.Min(endMinute, point.Minute + MaxSampleGapMinutes);
                steps.Add(point);
                steps.Add(new SessionChartPoint(Math.Max(point.Minute, stop), point.Value));
            }

            DrawLine(steps, y, Brush("HisingenChartInfoBrush", 1), 1.75, null, false);
        }

        if (data.AveragePrice is { } mean)
        {
            var averageLine = new[]
            {
                new SessionChartPoint(0, mean),
                new SessionChartPoint(endMinute, mean)
            };
            DrawLine(averageLine, y, Brush("HisingenChartInfoBrush", 1), 1,
                new DoubleCollection { 4, 4 }, false);
        }
    }

    private void DrawLine(
        IReadOnlyList<SessionChartPoint> points,
        Func<double, double> y,
        Brush brush,
        double thickness,
        DoubleCollection? dashes,
        bool markers)
    {
        if (points.Count == 0)
        {
            return;
        }

        var figure = new PathFigure
        {
            StartPoint = new Point(X(points[0].Minute), y(points[0].Value)),
            IsClosed = false
        };
        for (var index = 1; index < points.Count; index++)
        {
            figure.Segments.Add(new LineSegment
            {
                Point = new Point(X(points[index].Minute), y(points[index].Value))
            });
        }

        var geometry = new PathGeometry();
        geometry.Figures.Add(figure);
        Children.Add(new Microsoft.UI.Xaml.Shapes.Path
        {
            Data = geometry,
            Stroke = brush,
            StrokeThickness = thickness,
            StrokeDashArray = dashes
        });
        if (markers)
        {
            foreach (var point in points)
            {
                HistoryChartRendering.Marker(
                    this,
                    new Point(X(point.Minute), y(point.Value)),
                    HistoryChartMarkerShape.Circle,
                    brush,
                    4);
            }
        }
    }

    private void DrawTimeAxis()
    {
        AddRule(LeftMargin, AxisY, LeftMargin + plotWidth, AxisY, 1, 0.25);
        var ticks = HistoryChartRendering.TimeTicks(endMinute, plotWidth < 480 ? 3 : 5);
        foreach (var minute in ticks)
        {
            var x = X(minute);
            AddRule(x, PowerTop, x, AxisY, 0.75, 0.08);
            AddTimeLabel(data!.FormatTime(minute), x, minute <= 0
                ? TextAlignment.Left
                : minute >= endMinute
                    ? TextAlignment.Right
                    : TextAlignment.Center);
        }
    }

    private void DrawLegend()
    {
        var entries = new List<HistoryChartLegendItem>();
        if (data!.Power.Count > 0)
        {
            entries.Add(new HistoryChartLegendItem(
                Text("LogPowerSeries", "Power"),
                Brush("HisingenChartAttentionBrush", 1),
                HistoryChartLegendKind.Line));
        }

        if (data.Price.Count > 0)
        {
            entries.Add(new HistoryChartLegendItem(
                Text("LogPriceSeries", "Price per kWh"),
                Brush("HisingenChartInfoBrush", 1),
                HistoryChartLegendKind.Line));
        }

        if (data.AveragePrice is not null)
        {
            entries.Add(new HistoryChartLegendItem(
                Text("LogAveragePriceSeries", "Session average"),
                Brush("HisingenChartInfoBrush", 1),
                HistoryChartLegendKind.Line,
                Dashes: new[] { 4d, 4d }));
        }

        if (data.CheapestHours.Count > 0)
        {
            entries.Add(new HistoryChartLegendItem(
                Text("LogCheapestBand", "Cheapest hours"),
                Brush("HisingenLiveWashBrush", 1),
                HistoryChartLegendKind.Band));
        }

        HistoryChartRendering.DrawLegend(this, entries, LeftMargin, LegendTop, plotWidth);
    }

    private void DrawCursor()
    {
        cursor.Stroke = Brush("HisingenInkBrush", 1);
        cursor.StrokeThickness = 1;
        cursor.Opacity = 0.6;
        cursor.Visibility = Visibility.Collapsed;
        Children.Add(cursor);
        callout.Visibility = Visibility.Collapsed;
        Children.Add(callout);
    }

    private void AddYAxisLabels(
        IReadOnlyList<double> ticks,
        Func<double, double> y,
        Func<double, string> format)
    {
        var labelsToShow = new HashSet<int>(
            HistoryChartRendering.LabelIndexesToShow(ticks.Select(value => y(value)).ToArray()));
        for (var index = 0; index < ticks.Count; index++)
        {
            if (!labelsToShow.Contains(index))
            {
                continue;
            }

            var value = ticks[index];
            var label = new TextBlock
            {
                Text = format(value),
                FontSize = 9.5,
                Foreground = Brush("HisingenMutedBrush", 1),
                TextAlignment = TextAlignment.Right,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Width = LeftMargin - 8,
                MaxLines = 1
            };
            Canvas.SetLeft(label, 0);
            Canvas.SetTop(label, y(value) - 7);
            Children.Add(label);
        }
    }

    private void AddAxisTitle(string text, double x, double y)
    {
        var label = new TextBlock
        {
            Text = text,
            FontSize = 10,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = Brush("HisingenMutedBrush", 1)
        };
        Canvas.SetLeft(label, x);
        Canvas.SetTop(label, y);
        Children.Add(label);
    }

    private void AddTimeLabel(string text, double x, TextAlignment alignment)
    {
        const double width = 72;
        var label = new TextBlock
        {
            Text = text,
            FontSize = 10,
            Foreground = Brush("HisingenMutedBrush", 1),
            TextAlignment = alignment,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Width = width
        };
        var left = alignment switch
        {
            TextAlignment.Left => x,
            TextAlignment.Right => x - width,
            _ => x - width / 2
        };
        Canvas.SetLeft(label, Math.Clamp(left, LeftMargin, Math.Max(LeftMargin, LeftMargin + plotWidth - width)));
        Canvas.SetTop(label, LabelY);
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
            Stroke = Brush("HisingenHairlineBrush", 1),
            StrokeThickness = thickness,
            Opacity = opacity
        });
    }

    private void OnPointerPressed(object sender, PointerRoutedEventArgs args)
    {
        if (!hasData)
        {
            return;
        }

        Focus(FocusState.Pointer);
        ScrubToX(args.GetCurrentPoint(this).Position.X);
        args.Handled = true;
    }

    private void OnPointerMoved(object sender, PointerRoutedEventArgs args)
    {
        if (hasData)
        {
            ScrubToX(args.GetCurrentPoint(this).Position.X);
        }
    }

    private void OnKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (!hasData || scrubPoints.Count == 0)
        {
            return;
        }

        var next = args.Key switch
        {
            VirtualKey.Left or VirtualKey.Up =>
                Math.Max(0, scrubIndex < 0 ? scrubPoints.Count - 1 : scrubIndex - 1),
            VirtualKey.Right or VirtualKey.Down =>
                Math.Min(scrubPoints.Count - 1, scrubIndex + 1),
            VirtualKey.PageUp => Math.Max(0, (scrubIndex < 0 ? scrubPoints.Count : scrubIndex) - 10),
            VirtualKey.PageDown => Math.Min(scrubPoints.Count - 1, scrubIndex + 10),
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
        if (scrubPoints.Count == 0 || scrubMinutes.Length == 0)
        {
            return;
        }

        var minute = HistoryChartRendering.DataValueForPosition(x, LeftMargin, plotWidth, 0, endMinute);
        var index = HistoryChartRendering.NearestIndex(scrubMinutes, minute);
        if (index >= 0)
        {
            Scrub(index);
        }
    }

    private void Scrub(int index)
    {
        if ((uint)index >= (uint)scrubPoints.Count || data is null)
        {
            return;
        }

        if (index == scrubIndex && cursor.Visibility == Visibility.Visible)
        {
            return;
        }

        scrubIndex = index;
        var selected = scrubPoints[index].Point;
        var x = X(selected.Minute);
        cursor.X1 = x;
        cursor.X2 = x;
        cursor.Y1 = PowerTop;
        cursor.Y2 = AxisY;
        cursor.Visibility = Visibility.Visible;
        calloutText.Text = Readout(selected);
        callout.MaxWidth = Math.Max(110, plotWidth * 0.7);
        callout.Measure(new Size(Math.Max(110, plotWidth), DataChartHeight));
        var width = Math.Max(96, callout.DesiredSize.Width);
        Canvas.SetLeft(callout, Math.Clamp(
            x - width / 2,
            LeftMargin,
            Math.Max(LeftMargin, LeftMargin + plotWidth - width)));
        Canvas.SetTop(callout, PowerTop + 4);
        callout.Visibility = Visibility.Visible;
        AutomationProperties.SetItemStatus(this, calloutText.Text);
    }

    private string Readout(SessionChartPoint point)
    {
        // Report what the drawn lines show at this minute, for both series: power is the
        // line between samples, price is the step that holds until the next sample. The
        // old readout only reported a series when a raw sample sat within half a minute,
        // so scrubbing between samples silently dropped the other series.
        var text = new StringBuilder(data!.FormatTime(point.Minute));
        if (PowerValueAt(data.Power, point.Minute) is { } power)
        {
            text.Append(" · ");
            text.Append((data.FormatPower ?? (value =>
                value.ToString("0.#", System.Globalization.CultureInfo.CurrentCulture) + " kW"))(
                power));
        }

        if (PriceValueAt(data.Price, point.Minute, endMinute) is { } price)
        {
            text.Append(" · ");
            text.Append((data.FormatPrice ?? (value =>
                value.ToString("0.00", System.Globalization.CultureInfo.CurrentCulture)))(
                price));
        }

        return text.ToString();
    }

    /// <summary>
    /// Power on the drawn polyline at <paramref name="minute"/>: a sample value at a sample,
    /// linear between neighbouring samples of the same segment, and nothing outside the
    /// sampled range or across a sampling gap.
    /// </summary>
    internal static double? PowerValueAt(IReadOnlyList<SessionChartPoint> sortedByMinute, double minute)
    {
        if (sortedByMinute.Count == 0 || !double.IsFinite(minute))
        {
            return null;
        }

        var minutes = sortedByMinute.Select(point => point.Minute).ToArray();
        var index = HistoryChartRendering.NearestIndex(minutes, minute);
        if (index < 0)
        {
            return null;
        }

        var point = sortedByMinute[index];
        if (point.Minute == minute)
        {
            return point.Value;
        }

        if (minute < sortedByMinute[0].Minute || minute > sortedByMinute[^1].Minute)
        {
            return null;
        }

        // The bracketing pair around minute; index is the nearer of the two.
        var lo = sortedByMinute[index].Minute < minute ? index : index - 1;
        var hi = lo + 1;
        if (lo < 0 || hi >= sortedByMinute.Count)
        {
            return null;
        }

        var from = sortedByMinute[lo];
        var to = sortedByMinute[hi];
        if (to.Minute - from.Minute > MaxSampleGapMinutes || to.Minute <= from.Minute)
        {
            return null;
        }

        var fraction = (minute - from.Minute) / (to.Minute - from.Minute);
        return from.Value + fraction * (to.Value - from.Value);
    }

    /// <summary>
    /// Price on the drawn step at <paramref name="minute"/>: the last sample at or before it,
    /// held until the next sample (or the drawn extension past the last sample), and nothing
    /// before the first sample.
    /// </summary>
    internal static double? PriceValueAt(
        IReadOnlyList<SessionChartPoint> sortedByMinute, double minute, double endMinute)
    {
        if (sortedByMinute.Count == 0 || !double.IsFinite(minute))
        {
            return null;
        }

        for (var index = 0; index < sortedByMinute.Count; index++)
        {
            var step = sortedByMinute[index];
            if (step.Minute > minute)
            {
                return null;
            }

            var next = index + 1 < sortedByMinute.Count ? sortedByMinute[index + 1].Minute : double.NaN;
            var heldUntil = Math.Min(
                endMinute,
                double.IsFinite(next) ? next : step.Minute + MaxSampleGapMinutes);
            if (minute < heldUntil || (minute == heldUntil && !double.IsFinite(next)))
            {
                return step.Value;
            }
        }

        return null;
    }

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

    private double X(double minute) =>
        LeftMargin + Math.Clamp(minute / endMinute, 0, 1) * plotWidth;

    private static IReadOnlyList<IReadOnlyList<SessionChartPoint>> Segments(
        IEnumerable<SessionChartPoint> source)
    {
        var ordered = source.OrderBy(point => point.Minute).ToArray();
        if (ordered.Length == 0)
        {
            return Array.Empty<IReadOnlyList<SessionChartPoint>>();
        }

        var result = new List<IReadOnlyList<SessionChartPoint>>();
        var current = new List<SessionChartPoint> { ordered[0] };
        for (var index = 1; index < ordered.Length; index++)
        {
            if (ordered[index].Minute - ordered[index - 1].Minute > MaxSampleGapMinutes)
            {
                result.Add(current);
                current = new List<SessionChartPoint>();
            }

            current.Add(ordered[index]);
        }

        result.Add(current);
        return result;
    }

    private static Brush Brush(string key, double opacity)
    {
        try
        {
            if (Application.Current.Resources.TryGetValue(key, out var resource) && resource is Brush found)
            {
                return found;
            }
        }
        catch (Exception)
        {
            // The page can be hosted before theme brushes are applied; use a neutral fallback.
        }

        return ThemeFallbackColors.Brush(key, opacity);
    }

    private static string Text(string key, string fallback) =>
        AppStrings.Get(key, fallback);
}
