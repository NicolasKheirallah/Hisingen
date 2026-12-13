using System.Globalization;
using Hisingen.Domain;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;

namespace Hisingen.App.Views.Controls;

/// <summary>What a mark on the day ruler stands for.</summary>
public enum PlanRulerMarkKind
{
    ChargingWindow,
    ClimateTimer,
    Departure
}

/// <summary>
/// One mark on the rolling 24-hour ruler. Minutes are offsets from the reference instant at the
/// left edge, so a mark at 90 is 90 minutes from now, not 01:30 on a clock day.
/// </summary>
public readonly record struct PlanRulerMark(
    PlanRulerMarkKind Kind,
    double StartMinute,
    double? EndMinute = null,
    string Label = "",
    bool IsLive = false);

/// <summary>
/// A hairline ruler for now through the next 24 hours. Marks sit at minutes / 1440 of the width
/// with no hour snapping; the left edge is now and the right edge is +24 h.
/// </summary>
public sealed partial class PlanDayRuler : UserControl
{
    private const double MinutesPerDay = 1440;
    private const double TrackHeight = 28;
    private const double BaselineY = TrackHeight / 2;

    private IReadOnlyList<PlanRulerMark> marks = [];
    private Microsoft.UI.Xaml.DispatcherTimer? clock;
    private Rectangle? nowTick;

    public PlanDayRuler()
    {
        InitializeComponent();
        IsTabStop = false;
        AutomationProperties.SetName(
            this, Hisingen.App.Views.NowResources.Get(
                "PlanRulerName", "Charging timeline, now to the next 24 hours"));
    }

    /// <summary>Returns the current minute of the ruler's clock. Defaults to the UTC time of day.</summary>
    public Func<double> NowMinuteProvider { get; set; } = DefaultNowMinute;

    /// <summary>Replaces the marks and redraws.</summary>
    public void SetMarks(IReadOnlyList<PlanRulerMark> value)
    {
        marks = value;
        Redraw();
    }

    /// <summary>
    /// Kept for callers that apply the shared clock preference. The rolling ruler labels offsets
    /// from now, not wall-clock times, so the clock cycle does not change them.
    /// </summary>
    public void SetClockCycle(ClockCycle value)
    {
        _ = value;
        SetClockLabels();
        PositionLabels(Width0);
    }

    /// <summary>Updates the visible and announced text alternative for the marks.</summary>
    public void SetSummary(string value)
    {
        ScheduleSummary.Text = value ?? string.Empty;
        AutomationProperties.SetHelpText(this, ScheduleSummary.Text);
        AutomationProperties.SetItemStatus(this, ScheduleSummary.Text);
    }

    private static double DefaultNowMinute() => 0;

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        clock ??= new Microsoft.UI.Xaml.DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        clock.Tick -= OnClockTick;
        clock.Tick += OnClockTick;
        clock.Start();
        PositionNow();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (clock is null)
        {
            return;
        }

        clock.Stop();
        clock.Tick -= OnClockTick;
    }

    private void OnClockTick(object? sender, object e) => PositionNow();

    private void OnSizeChanged(object sender, SizeChangedEventArgs e) => Redraw();

    private double Width0 => Track.ActualWidth;

    private double X(double minute) => Math.Clamp(minute, 0, MinutesPerDay) / MinutesPerDay * Width0;

    private void Redraw()
    {
        var width = Width0;
        Track.Children.Clear();
        nowTick = null;
        if (width <= 0)
        {
            return;
        }

        AddRect("PlanRulerBaselineStyle", 0, BaselineY, width, 1);
        foreach (var hour in new[] { 0, 6, 12, 18, 24 })
        {
            var tickX = Math.Min(X(hour * 60), width - 1);
            AddRect("PlanRulerBaselineStyle", tickX, BaselineY - 4, 1, 9);
        }

        // Windows first so the ink marks and the departure tick draw above them.
        foreach (var mark in marks.Where(item => item.Kind == PlanRulerMarkKind.ChargingWindow))
        {
            DrawWindow(mark);
        }

        foreach (var mark in marks.Where(item => item.Kind == PlanRulerMarkKind.ClimateTimer))
        {
            var rect = AddRect("PlanRulerInkStyle", X(mark.StartMinute) - 1, BaselineY - 8, 2, 16);
            Describe(rect, mark.Label);
        }

        foreach (var mark in marks.Where(item => item.Kind == PlanRulerMarkKind.Departure))
        {
            var rect = AddRect("PlanRulerInkStyle", Math.Min(X(mark.StartMinute), width - 1), 3, 1, TrackHeight - 6);
            Describe(rect, mark.Label);
        }

        nowTick = AddRect("PlanRulerNowStyle", 0, BaselineY - 10, 1, 20);
        SetClockLabels();
        PositionNow();
        PositionLabels(width);
    }

    private void SetClockLabels()
    {
        if (Label0 is null)
        {
            return;
        }

        var labels = new[]
        {
            Hisingen.App.Views.NowResources.Get("PlanRulerLegendNow", "Text", "Now"),
            "+6 h",
            "+12 h",
            "+18 h",
            "+24 h"
        };
        var blocks = new[] { Label0, Label1, Label2, Label3, Label4 };
        for (var index = 0; index < blocks.Length; index++)
        {
            blocks[index].Text = labels[index];
        }
    }

    private void DrawWindow(PlanRulerMark mark)
    {
        var style = mark.IsLive ? "PlanRulerLiveWindowStyle" : "PlanRulerWindowStyle";
        var start = Math.Clamp(mark.StartMinute, 0, MinutesPerDay);
        var end = Math.Clamp(mark.EndMinute ?? mark.StartMinute + 60, 0, MinutesPerDay);
        if (end <= start)
        {
            return;
        }

        Describe(AddWindow(style, start, end), mark.Label);
    }

    private Rectangle AddWindow(string style, double startMinute, double endMinute)
    {
        var left = X(startMinute);
        var span = Math.Max(3, X(endMinute) - left);
        return AddRect(style, left, BaselineY - 6, Math.Min(span, Math.Max(3, Width0 - left)), 12);
    }

    private Rectangle AddRect(string styleKey, double left, double top, double width, double height)
    {
        var rect = new Rectangle
        {
            Width = Math.Max(0, width),
            Height = height,
            Style = (Style)Resources[styleKey],
            IsHitTestVisible = true
        };
        Canvas.SetLeft(rect, left);
        Canvas.SetTop(rect, top);
        Track.Children.Add(rect);
        return rect;
    }

    private static void Describe(Rectangle rect, string label)
    {
        if (!string.IsNullOrWhiteSpace(label))
        {
            ToolTipService.SetToolTip(rect, label);
            AutomationProperties.SetName(rect, label);
        }
    }

    private void PositionNow()
    {
        if (nowTick is null || Width0 <= 0)
        {
            return;
        }

        Canvas.SetLeft(nowTick, Math.Min(X(NowMinuteProvider()), Width0 - 1));
    }

    private void PositionLabels(double width)
    {
        var labels = new[] { Label0, Label1, Label2, Label3, Label4 };
        for (var index = 0; index < labels.Length; index++)
        {
            var label = labels[index];
            label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var labelWidth = label.DesiredSize.Width;
            var centre = width * index / (labels.Length - 1);
            Canvas.SetLeft(label, Math.Clamp(centre - labelWidth / 2, 0, Math.Max(0, width - labelWidth)));
        }
    }
}
