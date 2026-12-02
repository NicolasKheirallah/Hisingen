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
/// One mark on the 24-hour ruler. Minutes run from 0 to 1440 on the ruler's clock. A window whose
/// end is not after its start continues past midnight and wraps to the left edge.
/// </summary>
public readonly record struct PlanRulerMark(
    PlanRulerMarkKind Kind,
    double StartMinute,
    double? EndMinute = null,
    string Label = "",
    bool IsLive = false);

/// <summary>
/// A hairline day ruler drawn on a canvas. Marks sit at minutes / 1440 of the width with no hour
/// snapping, and a muted tick for the current time moves once a minute while the control is loaded.
/// </summary>
public sealed partial class PlanDayRuler : UserControl
{
    private const double MinutesPerDay = 1440;
    private const double TrackHeight = 28;
    private const double BaselineY = TrackHeight / 2;

    private IReadOnlyList<PlanRulerMark> marks = [];
    private Microsoft.UI.Xaml.DispatcherTimer? clock;
    private Rectangle? nowTick;
    private ClockCycle clockCycle = ClockCycle.TwentyFourHour;

    public PlanDayRuler()
    {
        InitializeComponent();
    }

    /// <summary>Returns the current minute of the ruler's clock. Defaults to the UTC time of day.</summary>
    public Func<double> NowMinuteProvider { get; set; } = DefaultNowMinute;

    /// <summary>Replaces the marks and redraws.</summary>
    public void SetMarks(IReadOnlyList<PlanRulerMark> value)
    {
        marks = value;
        Redraw();
    }

    /// <summary>Uses the same 12/24-hour preference as the times written beside the ruler.</summary>
    public void SetClockCycle(ClockCycle value)
    {
        clockCycle = value;
        SetClockLabels();
        PositionLabels(Width0);
    }

    /// <summary>Updates the visible and announced text alternative for the marks.</summary>
    public void SetSummary(string value)
    {
        ScheduleSummary.Text = value ?? string.Empty;
        AutomationProperties.SetHelpText(this, ScheduleSummary.Text);
    }

    private static double DefaultNowMinute()
    {
        var now = DateTime.UtcNow;
        return now.Hour * 60 + now.Minute;
    }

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

        var hourLabels = clockCycle == ClockCycle.TwelveHour
            ? new[] { 0, 6, 12, 18, 0 }.Select(hour =>
                new DateTime(2000, 1, 1, hour, 0, 0, DateTimeKind.Unspecified)
                    .ToString("hh:mm tt", CultureInfo.InvariantCulture)).ToArray()
            : ["00:00", "06:00", "12:00", "18:00", "24:00"];
        var labels = new[] { Label0, Label1, Label2, Label3, Label4 };
        for (var index = 0; index < labels.Length; index++)
        {
            labels[index].Text = hourLabels[index];
        }
    }

    private void DrawWindow(PlanRulerMark mark)
    {
        var style = mark.IsLive ? "PlanRulerLiveWindowStyle" : "PlanRulerWindowStyle";
        var end = mark.EndMinute ?? mark.StartMinute + 60;
        if (end > mark.StartMinute)
        {
            Describe(AddWindow(style, mark.StartMinute, Math.Min(end, MinutesPerDay)), mark.Label);
            return;
        }

        // The window runs past midnight: draw the evening part and the morning part.
        Describe(AddWindow(style, mark.StartMinute, MinutesPerDay), mark.Label);
        if (end > 0)
        {
            Describe(AddWindow(style, 0, end), mark.Label);
        }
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
