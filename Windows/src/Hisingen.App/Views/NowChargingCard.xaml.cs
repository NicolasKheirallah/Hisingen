using Hisingen.App.Platform;
using System.Globalization;
using Hisingen.Domain;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Shapes;
using Windows.System;

namespace Hisingen.App.Views;

/// <summary>
/// A detailed Now charging readout. It turns the ordered reported metrics into a status,
/// a battery-to-target progress rule, a live curve, history and a responsive specification grid.
/// </summary>
public sealed partial class NowChargingCard : UserControl
{
    private Storyboard? pulse;
    private bool active;
    private bool reducedMotion;
    private IReadOnlyList<NowChargingCurvePoint>? curve;
    private IReadOnlyList<NowChargingCurvePoint>? orderedCurve;
    private double[] curveSeconds = Array.Empty<double>();
    private int curveScrubIndex = -1;
    private readonly Line curveCursor = new() { IsHitTestVisible = false, Visibility = Visibility.Collapsed };
    private readonly Border curveCallout = new() { IsHitTestVisible = false, Visibility = Visibility.Collapsed };
    private readonly TextBlock curveCalloutText = new() { FontSize = 11 };

    public NowChargingCard()
    {
        InitializeComponent();
        // The curve previously had no hover readout at all. A transparent background makes
        // the whole canvas hit-testable (a bare Canvas only receives events over its ink),
        // and the chart is focusable so arrow keys can scrub it like the Log charts.
        CurveCanvas.Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0, 0, 0, 0));
        CurveCanvas.IsTabStop = false;
        AutomationProperties.SetLiveSetting(CurveCanvas, AutomationLiveSetting.Polite);
        curveCallout.BorderThickness = new Thickness(1);
        curveCallout.Padding = new Thickness(5, 3, 5, 3);
        curveCallout.Child = curveCalloutText;
        curveCalloutText.TextWrapping = TextWrapping.Wrap;
        CurveCanvas.PointerMoved += OnCurvePointerMoved;
        CurveCanvas.PointerPressed += OnCurvePointerPressed;
        CurveCanvas.PointerExited += OnCurvePointerExited;
        CurveCanvas.PointerCanceled += OnCurvePointerExited;
        CurveCanvas.KeyDown += OnCurveKeyDown;
        Loaded += (_, _) =>
        {
            NowMotion.WindowMotionChanged -= SyncPulse;
            NowMotion.WindowMotionChanged += SyncPulse;
            SyncPulse();
        };
        Unloaded += (_, _) =>
        {
            NowMotion.WindowMotionChanged -= SyncPulse;
            StopPulse();
        };
    }

    public event RoutedEventHandler? OpenRequested;

    public void Apply(
        string heading,
        NowChargingDetail detail,
        bool summary,
        bool isActive,
        bool isStale,
        bool reducedMotion,
        string? openLabel,
        string batteryLabel,
        string progressName)
    {
        HeadingText.Text = heading;

        // A stale card says so in words, not only in muted colour: the macOS card carries a
        // "Last known readings" label over the headline whenever its readings are last known.
        var status = detail.Status?.Trim() ?? string.Empty;
        if (isStale)
        {
            var lastKnown = Text("NowChargingLastKnown", "Last known readings");
            status = status.Length > 0 ? status + " · " + lastKnown : lastKnown;
        }

        StatusText.Text = status;
        StatusPanel.Visibility = StatusText.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        var power = detail.Metrics.FirstOrDefault(metric => metric.Stat == ChargingStat.Power);
        var time = detail.Metrics.FirstOrDefault(metric => metric.Stat == ChargingStat.TimeToTarget);
        ApplyFigure(PowerFigure, PowerText, PowerLabel, power);
        ApplyFigure(TimeFigure, TimeText, TimeLabel, time);
        FiguresGrid.Visibility = power is not null || time is not null
            ? Visibility.Visible
            : Visibility.Collapsed;

        ApplyProgress(detail, batteryLabel, progressName);
        ApplyMetrics(detail.Metrics, summary);
        ApplyNarrative(detail);
        ApplyCurve(detail.Curve);
        ApplyHistory(detail.History, summary);

        LastSessionText.Text = summary ? string.Empty : detail.LastSessionText?.Trim() ?? string.Empty;
        LastSessionText.Visibility = LastSessionText.Text.Length > 0
            ? Visibility.Visible
            : Visibility.Collapsed;

        OpenButtonText.Text = openLabel?.Trim() ?? string.Empty;
        OpenButton.Visibility = OpenButtonText.Text.Length > 0
            ? Visibility.Visible
            : Visibility.Collapsed;
        AutomationProperties.SetName(OpenButton, OpenButtonText.Text);

        active = isActive;
        this.reducedMotion = reducedMotion;
        var accent = Brush("HisingenLiveBrush", Colors.Goldenrod);
        var ink = Brush("HisingenInkBrush", Colors.Black);
        var muted = Brush("HisingenMutedBrush", Colors.Gray);
        var current = isStale ? muted : isActive ? accent : ink;
        StatusMark.Fill = isActive ? accent : isStale ? muted : ink;
        // The glyph is text-weight: it takes the contrast-safe live text brush, the fills keep the accent.
        ChargingIcon.Foreground = isStale ? muted : isActive ? Brush("HisingenLiveTextBrush", Colors.Goldenrod) : ink;
        ProgressFill.Fill = current;
        // The amber wash means energy is moving; at rest the tile is the neutral studio fill.
        IconTile.Background = isActive && !isStale
            ? Brush("HisingenLiveWashBrush", Colors.Transparent)
            : Brush("HisingenStudioBrush", Colors.Transparent);
        SyncPulse();
    }

    private void ApplyProgress(NowChargingDetail detail, string batteryLabel, string progressName)
    {
        var battery = detail.BatteryPercentage is { } value && double.IsFinite(value)
            ? Math.Clamp(value, 0d, 100d)
            : (double?)null;
        var target = detail.TargetPercentage is { } targetValue && targetValue is >= 0 and <= 100
            ? (double)targetValue
            : (double?)null;
        var hasLabels = battery is not null || target is not null
            || !string.IsNullOrWhiteSpace(detail.BatteryText)
            || !string.IsNullOrWhiteSpace(detail.TargetText);

        ProgressBlock.Visibility = hasLabels ? Visibility.Visible : Visibility.Collapsed;
        BatteryValue.Text = detail.BatteryText?.Trim()
            ?? (battery is { } amount ? amount.ToString("0.#", CultureInfo.CurrentCulture) + "%" : string.Empty);
        BatteryValue.Visibility = BatteryValue.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        BatteryLabel.Text = batteryLabel;
        BatteryLabel.Visibility = BatteryValue.Visibility;
        TargetValue.Text = detail.TargetText?.Trim() ?? string.Empty;
        TargetValue.Visibility = TargetValue.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        ProgressTrack.Visibility = battery is not null || target is not null
            ? Visibility.Visible
            : Visibility.Collapsed;
        // A known target with an unknown charge keeps the track and the target tick but draws no
        // fill: a zero-width fill and an empty bar both read as "0%", which is a claim.
        ProgressFill.Visibility = ShowsProgressFill(battery) ? Visibility.Visible : Visibility.Collapsed;
        if (battery is { } charge)
        {
            ProgressFillColumn.Width = new GridLength(charge, GridUnitType.Star);
            ProgressRestColumn.Width = new GridLength(100d - charge, GridUnitType.Star);
        }
        else
        {
            ProgressFillColumn.Width = new GridLength(0, GridUnitType.Star);
            ProgressRestColumn.Width = new GridLength(100, GridUnitType.Star);
        }

        TargetTrack.Visibility = target is not null ? Visibility.Visible : Visibility.Collapsed;
        if (target is { } mark)
        {
            TargetBeforeColumn.Width = new GridLength(mark, GridUnitType.Star);
            TargetAfterColumn.Width = new GridLength(100d - mark, GridUnitType.Star);
        }

        AutomationProperties.SetName(ProgressTrack, ProgressAutomationName(
            progressName, BatteryValue.Text, TargetValue.Text));
    }

    /// <summary>The track's reader name carries the reading, not only the word "progress".</summary>
    /// <summary>The fill draws only for a known charge; an unknown one leaves the bare track.</summary>
    internal static bool ShowsProgressFill(double? battery) => battery is { } value && double.IsFinite(value);

    internal static string ProgressAutomationName(string progressName, string? battery, string? target)
    {
        var parts = new List<string> { progressName };
        if (!string.IsNullOrWhiteSpace(battery))
        {
            parts.Add(battery.Trim());
        }

        if (!string.IsNullOrWhiteSpace(target))
        {
            parts.Add(target.Trim());
        }

        return string.Join(", ", parts);
    }

    private void ApplyMetrics(IReadOnlyList<NowChargingMetric> metrics, bool summary)
    {
        MetricsGrid.Children.Clear();
        if (!summary)
        {
            foreach (var metric in metrics.Where(metric =>
                         metric.Stat is not (ChargingStat.Power
                             or ChargingStat.Target
                             or ChargingStat.TimeToTarget)))
            {
                var value = new TextBlock
                {
                    Text = metric.Value,
                    FontSize = 20,
                    FontWeight = Microsoft.UI.Text.FontWeights.Normal,
                    TextWrapping = TextWrapping.Wrap,
                    OpticalMarginAlignment = OpticalMarginAlignment.TrimSideBearings
                };
                var label = new TextBlock
                {
                    Text = metric.Label,
                    TextWrapping = TextWrapping.Wrap
                };
                if (StyleResource("HisLabelTextStyle") is { } style)
                {
                    label.Style = style;
                }
                var metricView = new Border
                {
                    BorderBrush = Brush("HisingenHairlineBrush", Colors.LightGray),
                    BorderThickness = new Thickness(0, 1, 0, 0),
                    Padding = new Thickness(0, 10, 0, 0),
                    Child = new StackPanel
                    {
                        Spacing = 4,
                        Children = { value, label }
                    }
                };
                AutomationProperties.SetName(metricView, $"{metric.Label}, {metric.Value}");
                MetricsGrid.Children.Add(metricView);
            }
        }

        MetricsGrid.Visibility = MetricsGrid.Children.Count > 0
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void ApplyNarrative(NowChargingDetail detail)
    {
        NarrativePanel.Children.Clear();
        void Add(string? text)
        {
            if (!string.IsNullOrWhiteSpace(text))
            {
                NarrativePanel.Children.Add(new TextBlock
                {
                    Text = text.Trim(),
                    Style = StyleResource("HisLabelTextStyle"),
                    TextWrapping = TextWrapping.Wrap
                });
            }
        }

        Add(detail.ScheduleVerdict);
        Add(detail.TargetSourceText is { } targetSource
            ? Text("NowChargingTargetSource", "Target source · {0}", targetSource)
            : null);
        Add(detail.TimeToFullText is { } full
            ? Text("NowChargingTimeToFull", "Time to full {0}", full)
            : null);
        Add(detail.EnergyBreakdownText is { } breakdown
            ? Text("NowChargingEnergyBreakdown", "Energy since charge · {0}", breakdown)
            : null);
        Add(detail.BottleneckText);
        Add(detail.CostToTargetText);
        NarrativePanel.Visibility = NarrativePanel.Children.Count > 0
            ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ApplyCurve(IReadOnlyList<NowChargingCurvePoint>? points)
    {
        // A sample without a finite charge cannot be drawn or read out; it is dropped, never plotted at 0.
        points = FiniteCurve(points);
        curve = points;
        orderedCurve = points?.OrderBy(point => point.At).ToArray();
        curveScrubIndex = -1;
        CurveCanvas.IsTabStop = orderedCurve is { Count: >= 2 };
        CurveBlock.Visibility = points is { Count: >= 2 } ? Visibility.Visible : Visibility.Collapsed;
        // The polyline plots state of charge; the session's peak power is named in the
        // label and the accessibility name rather than drawn on the same unlabelled axis.
        var peak = points?
            .Where(point => point.PowerKilowatts is { } power && double.IsFinite(power) && power > 0)
            .Select(point => point.PowerKilowatts!.Value)
            .DefaultIfEmpty()
            .Max();
        var label = points is { Count: >= 2 }
            ? Text("NowChargingCurveLabel", "Charging curve · {0} samples", points.Count)
            : string.Empty;
        if (label.Length > 0 && peak is > 0)
        {
            label += " · " + Text("NowChargingCurvePeak", "Peak {0} kW",
                peak.Value.ToString("0.#", CultureInfo.CurrentCulture));
        }

        CurveLabel.Text = label;
        AutomationProperties.SetName(CurveCanvas,
            points is { Count: >= 2 }
                ? Text("NowChargingCurveName", "Charging curve, {0} samples", points.Count)
                : string.Empty);
        DrawCurve();
    }

    internal static IReadOnlyList<NowChargingCurvePoint>? FiniteCurve(
        IReadOnlyList<NowChargingCurvePoint>? points) =>
        points is null || points.All(point => double.IsFinite(point.BatteryPercentage))
            ? points
            : points.Where(point => double.IsFinite(point.BatteryPercentage)).ToArray();

    private void DrawCurve()
    {
        CurveCanvas.Children.Clear();
        HideCurveCursorVisuals();
        curveSeconds = Array.Empty<double>();
        if (curve is not { Count: >= 2 } points || CurveCanvas.ActualWidth <= 0 || CurveCanvas.ActualHeight <= 0)
        {
            return;
        }

        var ordered = orderedCurve is { Count: >= 2 } cached && cached.Count == points.Count
            ? cached
            : points.OrderBy(point => point.At).ToArray();
        orderedCurve = ordered;
        var start = ordered[0].At;
        var end = ordered[^1].At;
        var span = Math.Max(1d, (end - start).TotalSeconds);
        var width = CurveCanvas.ActualWidth;
        var height = CurveCanvas.ActualHeight;
        var stroke = Brush("HisingenLiveBrush", Colors.Goldenrod);
        var polyline = new Polyline
        {
            Stroke = stroke,
            StrokeThickness = 1.6,
            StrokeLineJoin = PenLineJoin.Round
        };
        foreach (var point in ordered)
        {
            var x = (point.At - start).TotalSeconds / span * width;
            var y = height - Math.Clamp(point.BatteryPercentage, 0d, 100d) / 100d * height;
            polyline.Points.Add(new Windows.Foundation.Point(x, y));
        }

        CurveCanvas.Children.Add(polyline);
        var baseline = new Line
        {
            X1 = 0,
            X2 = width,
            Y1 = height - 0.5,
            Y2 = height - 0.5,
            Stroke = Brush("HisingenHairlineBrush", Colors.LightGray),
            StrokeThickness = 1
        };
        CurveCanvas.Children.Add(baseline);
        curveSeconds = ordered.Select(point => (point.At - start).TotalSeconds).ToArray();
        curveCursor.Stroke = Brush("HisingenInkBrush", Colors.Black);
        curveCursor.StrokeThickness = 1;
        curveCursor.Opacity = 0.65;
        curveCallout.Background = Brush("HisingenCanvasBrush", Colors.White);
        curveCallout.BorderBrush = Brush("HisingenHairlineBrush", Colors.LightGray);
        curveCalloutText.Foreground = Brush("HisingenInkBrush", Colors.Black);
        CurveCanvas.Children.Add(curveCursor);
        CurveCanvas.Children.Add(curveCallout);
        AutomationProperties.SetName(CurveCanvas,
            Text("NowChargingCurveName", "Charging curve, {0} samples", ordered.Count));
        if (curveScrubIndex >= 0)
        {
            PositionCurveCursor();
        }
    }

    private void OnCurvePointerMoved(object sender, PointerRoutedEventArgs e) =>
        ScrubCurveToX(e.GetCurrentPoint(CurveCanvas).Position.X);

    private void OnCurvePointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (orderedCurve is { Count: >= 2 })
        {
            CurveCanvas.Focus(FocusState.Pointer);
            ScrubCurveToX(e.GetCurrentPoint(CurveCanvas).Position.X);
            e.Handled = true;
        }
    }

    private void OnCurvePointerExited(object sender, PointerRoutedEventArgs e) => HideCurveCursor();

    private void OnCurveKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (orderedCurve is not { Count: >= 2 } points)
        {
            return;
        }

        var from = curveScrubIndex < 0 ? -1 : curveScrubIndex;
        var next = e.Key switch
        {
            VirtualKey.Left or VirtualKey.Up => Math.Max(0, (from < 0 ? points.Count : from) - 1),
            VirtualKey.Right or VirtualKey.Down => Math.Min(points.Count - 1, from + 1),
            VirtualKey.PageUp => Math.Max(0, (from < 0 ? points.Count : from) - 10),
            VirtualKey.PageDown => Math.Min(points.Count - 1, (from < 0 ? -1 : from) + 10),
            VirtualKey.Home => 0,
            VirtualKey.End => points.Count - 1,
            _ => -1
        };
        if (next < 0)
        {
            return;
        }

        e.Handled = true;
        ScrubCurve(next);
    }

    private void ScrubCurveToX(double x)
    {
        if (orderedCurve is not { Count: >= 2 } points || CurveCanvas.ActualWidth <= 0
            || curveSeconds.Length != points.Count || curveSeconds[^1] <= 0)
        {
            return;
        }

        var seconds = History.HistoryChartRendering.DataValueForPosition(
            x, 0, CurveCanvas.ActualWidth, 0, curveSeconds[^1]);
        var index = History.HistoryChartRendering.NearestIndex(curveSeconds, seconds);
        if (index >= 0)
        {
            ScrubCurve(index);
        }
    }

    private void ScrubCurve(int index)
    {
        if (orderedCurve is not { } points || (uint)index >= (uint)points.Count)
        {
            return;
        }

        if (index == curveScrubIndex && curveCursor.Visibility == Visibility.Visible)
        {
            return;
        }

        curveScrubIndex = index;
        PositionCurveCursor();
        AutomationProperties.SetItemStatus(CurveCanvas, curveCalloutText.Text);
    }

    private void PositionCurveCursor()
    {
        if (orderedCurve is not { } points || (uint)curveScrubIndex >= (uint)points.Count
            || CurveCanvas.ActualWidth <= 0 || CurveCanvas.ActualHeight <= 0
            || curveSeconds.Length != points.Count)
        {
            return;
        }

        var point = points[curveScrubIndex];
        var width = CurveCanvas.ActualWidth;
        var height = CurveCanvas.ActualHeight;
        var atX = curveSeconds[^1] > 0
            ? History.HistoryChartRendering.PositionForDataValue(
                curveSeconds[curveScrubIndex], 0, width, 0, curveSeconds[^1])
            : 0;
        var clampedBattery = Math.Clamp(
            double.IsFinite(point.BatteryPercentage) ? point.BatteryPercentage : 0, 0d, 100d);
        var atY = height - clampedBattery / 100d * height;
        curveCursor.X1 = atX;
        curveCursor.X2 = atX;
        curveCursor.Y1 = 0;
        curveCursor.Y2 = height;
        curveCursor.Visibility = Visibility.Visible;
        curveCalloutText.Text = CurveReadout(point);
        curveCallout.MaxWidth = Math.Max(110, width * 0.72);
        curveCallout.Measure(new Windows.Foundation.Size(Math.Max(110, width), height));
        var calloutWidth = Math.Max(96, curveCallout.DesiredSize.Width);
        Canvas.SetLeft(curveCallout, Math.Clamp(atX - calloutWidth / 2, 0, Math.Max(0, width - calloutWidth)));
        var topMax = Math.Max(4, height - Math.Max(18, curveCallout.DesiredSize.Height));
        Canvas.SetTop(curveCallout, Math.Clamp(atY - curveCallout.DesiredSize.Height - 7, 4, topMax));
        curveCallout.Visibility = Visibility.Visible;
    }

    private static string CurveReadout(NowChargingCurvePoint point)
    {
        var text = point.At.ToLocalTime().ToString("g", CultureInfo.CurrentCulture)
            + " · "
            + point.BatteryPercentage.ToString("0.#", CultureInfo.CurrentCulture)
            + "%";
        if (point.PowerKilowatts is { } power && double.IsFinite(power))
        {
            text += " · " + power.ToString("0.#", CultureInfo.CurrentCulture) + " kW";
        }

        return text;
    }

    private void HideCurveCursor()
    {
        curveScrubIndex = -1;
        HideCurveCursorVisuals();
        AutomationProperties.SetItemStatus(CurveCanvas, string.Empty);
    }

    private void HideCurveCursorVisuals()
    {
        curveCursor.Visibility = Visibility.Collapsed;
        curveCallout.Visibility = Visibility.Collapsed;
    }

    private void ApplyHistory(IReadOnlyList<NowChargingSessionRow>? history, bool summary)
    {
        HistoryRows.Children.Clear();
        if (history is not { Count: > 0 })
        {
            HistoryBlock.Visibility = Visibility.Collapsed;
            return;
        }

        var rows = summary ? history.Take(1).ToArray() : history;
        HistoryLabel.Text = history.Count == 1
            ? Text("NowChargingHistoryLabelSingular", "Charging history · 1 session")
            : Text("NowChargingHistoryLabel", "Charging history · {0} sessions", history.Count);
        foreach (var row in rows)
        {
            var parts = new List<string>
            {
                row.StartedAt.ToLocalTime().ToString("g", CultureInfo.CurrentCulture),
                row.EnergyText
            };
            if (!string.IsNullOrWhiteSpace(row.CostText))
            {
                parts.Add(row.CostText);
            }

            parts.Add(row.DurationText);
            HistoryRows.Children.Add(new TextBlock
            {
                Text = string.Join(" · ", parts),
                Style = StyleResource("HisLabelTextStyle"),
                TextWrapping = TextWrapping.Wrap
            });
        }

        HistoryBlock.Visibility = Visibility.Visible;
    }

    private void CurveCanvasSizeChanged(object sender, SizeChangedEventArgs e) => DrawCurve();

    private static string Text(string key, string fallback, params object[] arguments) =>
        string.Format(CultureInfo.CurrentCulture, NowResources.Get(key, fallback), arguments);

    private static string Text(string key, string fallback) => NowResources.Get(key, fallback);

    private static void ApplyFigure(
        StackPanel panel,
        TextBlock value,
        TextBlock label,
        NowChargingMetric? metric)
    {
        panel.Visibility = metric is not null ? Visibility.Visible : Visibility.Collapsed;
        value.Text = FigureValue(metric?.Value);
        label.Text = metric?.Label ?? string.Empty;
    }

    /// <summary>An empty reading is an unknown one: a dash, never a blank that reads as zero.</summary>
    internal static string FigureValue(string? value) =>
        string.IsNullOrWhiteSpace(value) ? "\u2014" : value.Trim();

    private void SyncPulse()
    {
        if (!active || !NowMotion.AllowsContinuousMotion(reducedMotion) || !IsLoaded)
        {
            StopPulse();
            return;
        }

        if (pulse is null)
        {
            pulse = NowMotion.CreateBreath(StatusMark, TimeSpan.FromSeconds(1.8), 0.45d);
            pulse.Begin();
        }
    }

    private void StopPulse()
    {
        pulse?.Stop();
        pulse = null;
        StatusMark.Opacity = 1d;
    }

    private void OpenClick(object sender, RoutedEventArgs e) => OpenRequested?.Invoke(this, e);

    private static Style? StyleResource(string key) =>
        Application.Current.Resources.TryGetValue(key, out var value) ? value as Style : null;

    private static Brush Brush(string key, Windows.UI.Color fallback) =>
        Application.Current.Resources.TryGetValue(key, out var value) && value is Brush brush
            ? brush
            : ThemeFallbackColors.Brush(key, fallback);
}
