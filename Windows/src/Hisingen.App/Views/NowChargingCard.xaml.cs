using System.Globalization;
using Hisingen.Domain;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Shapes;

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

    public NowChargingCard()
    {
        InitializeComponent();
        Loaded += (_, _) => SyncPulse();
        Unloaded += (_, _) => StopPulse();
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

        StatusText.Text = detail.Status?.Trim() ?? string.Empty;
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
        var accent = Brush("HisingenLiveBrush", Windows.UI.Color.FromArgb(0xFF, 0xB5, 0x77, 0x0F));
        var ink = Brush("HisingenInkBrush", Colors.Black);
        var muted = Brush("HisingenMutedBrush", Colors.Gray);
        var current = isStale ? muted : isActive ? accent : ink;
        StatusMark.Fill = isActive ? accent : isStale ? muted : ink;
        ChargingIcon.Foreground = current;
        ProgressFill.Fill = current;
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

        AutomationProperties.SetName(ProgressTrack, progressName);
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
        curve = points;
        CurveBlock.Visibility = points is { Count: >= 2 } ? Visibility.Visible : Visibility.Collapsed;
        CurveLabel.Text = points is { Count: >= 2 }
            ? Text("NowChargingCurveLabel", "Charging curve · {0} samples", points.Count)
            : string.Empty;
        DrawCurve();
    }

    private void DrawCurve()
    {
        CurveCanvas.Children.Clear();
        if (curve is not { Count: >= 2 } points || CurveCanvas.ActualWidth <= 0 || CurveCanvas.ActualHeight <= 0)
        {
            return;
        }

        var ordered = points.OrderBy(point => point.At).ToArray();
        var start = ordered[0].At;
        var end = ordered[^1].At;
        var span = Math.Max(1d, (end - start).TotalSeconds);
        var width = CurveCanvas.ActualWidth;
        var height = CurveCanvas.ActualHeight;
        var stroke = Brush("HisingenLiveBrush", Windows.UI.Color.FromArgb(0xFF, 0xB5, 0x77, 0x0F));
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
        AutomationProperties.SetName(CurveCanvas,
            Text("NowChargingCurveName", "Charging curve, {0} samples", ordered.Length));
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
        HistoryLabel.Text = Text("NowChargingHistoryLabel", "Charging history · {0} sessions", history.Count);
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
        value.Text = metric?.Value ?? string.Empty;
        label.Text = metric?.Label ?? string.Empty;
    }

    private void SyncPulse()
    {
        if (!active || reducedMotion || !NowMotion.AnimationsEnabled || !IsLoaded)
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
            : new SolidColorBrush(fallback);
}
