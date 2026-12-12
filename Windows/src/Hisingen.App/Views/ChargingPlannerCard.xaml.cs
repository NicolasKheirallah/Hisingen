using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using Hisingen.Domain;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Shapes;
using Windows.System;

namespace Hisingen.App.Views;

/// <summary>
/// Which price situation the card explains. The messages are separate so the host can
/// distinguish a planner that was never switched on, a spot market that was never configured,
/// a household cap with no usable series, missing prices, tomorrow's unpublished file, a
/// charge too long for the outlook, a battery already at its target, charging details
/// switched off, and Home Assistant owning the car's plan. Labelling any of those
/// "prices unavailable" sends the reader hunting for a
/// market problem when the fix is a setting, or when there is nothing to charge at all.
/// </summary>
public enum ChargingPlannerStatus
{
    None,
    NoPrices,
    CurrentPriceUnavailable,
    TomorrowNotPublished,
    LongerThanOutlook,
    PlannerNotConfigured,
    SpotNotConfigured,
    DemandCapNoData,
    AlreadyAtTarget,
    ChargingDetailsOff,
    HomeAssistantOwnsCharging
}

/// <summary>One hour of the day chart. A null price is an hour not reported; it draws nothing.</summary>
public sealed record ChargingPlannerPriceBar(double StartHour, double EndHour, double Price, bool Planned);

/// <summary>The day's hourly prices in kr per kWh, and the current hour as a fraction of the day when known.</summary>
public sealed record ChargingPlannerPriceChart(IReadOnlyList<ChargingPlannerPriceBar> Bars, double NowHour,
    double Hours, DateTimeOffset Origin, TimeZoneInfo TimeZone);

/// <summary>
/// Values only. The card never reads a price provider, telemetry or a preference; the host fills
/// these from its own resolved planner and raises <see cref="ChargingPlannerCard.OpenPlanRequested"/>
/// for navigation. Strings are already localized by the host except the fixed copy in the XAML.
/// </summary>
public sealed class ChargingPlannerViewModel : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    public string PricePerUnit { get; init; } = "kr/kWh";
    public string CurrentOnlyText { get; init; } = string.Empty;
    public bool ShowCurrentOnly => !string.IsNullOrEmpty(CurrentOnlyText);

    private string windowText = string.Empty;
    private string windowAutomationName = string.Empty;
    private string dayLabelText = string.Empty;
    private string detailLineText = string.Empty;
    private string plannedAverageText = string.Empty;
    private string plannedAverageAutomationName = string.Empty;
    private string currentPriceText = string.Empty;
    private string currentPriceAutomationName = string.Empty;
    private string savingsLineText = string.Empty;
    private string priceSourceText = string.Empty;
    private string priceSourceAutomationName = string.Empty;
    private string priceSourceDetailText = string.Empty;
    private string attributionText = string.Empty;
    private string requiredDurationText = string.Empty;
    private string requiredDurationAutomationName = string.Empty;
    private string tomorrowPublicationTimeText = string.Empty;
    private ChargingPlannerStatus status;
    private bool isLoading;
    private bool isEmpty;
    private bool hasPlan;
    private bool hasDayLabel;
    private bool hasDetailLine;
    private bool hasSavings;
    private bool priceSourceIsFallback;
    private bool hasPriceSourceDetail;
    private bool showSourceRow;
    private bool showAttribution;
    private bool hasOwnSchedules;
    private bool showOpenInPlan;
    private bool isWindowLive;
    private bool isNoPrices;
    private bool isTomorrowNotPublished;
    private bool isLongerThanOutlook;
    private bool isPlannerNotConfigured;
    private bool isSpotNotConfigured;
    private bool isDemandCapNoData;
    private bool isAlreadyAtTarget;
    private bool isChargingDetailsOff;
    private bool isHomeAssistantOwnsCharging;
    private string estimatedCostText = string.Empty;
    private string estimatedCostAutomationName = string.Empty;
    private string estimatedCostLabelText = string.Empty;
    private string chartFootnoteText = string.Empty;
    private string planningZoneText = string.Empty;
    private ChargingPlannerPriceChart? priceChart;
    public ClockCycle ChartClockCycle { get; set; } = ClockCycle.TwentyFourHour;

    public string WindowText { get => windowText; set => Set(ref windowText, value ?? string.Empty, nameof(WindowText)); }
    public string WindowAutomationName { get => windowAutomationName; set => Set(ref windowAutomationName, value ?? string.Empty, nameof(WindowAutomationName)); }
    public string DayLabelText { get => dayLabelText; set => Set(ref dayLabelText, value ?? string.Empty, nameof(DayLabelText)); }
    public string DetailLineText { get => detailLineText; set => Set(ref detailLineText, value ?? string.Empty, nameof(DetailLineText)); }
    public string PlannedAverageText { get => plannedAverageText; set => Set(ref plannedAverageText, value ?? string.Empty, nameof(PlannedAverageText)); }
    public string PlannedAverageAutomationName { get => plannedAverageAutomationName; set => Set(ref plannedAverageAutomationName, value ?? string.Empty, nameof(PlannedAverageAutomationName)); }
    public string CurrentPriceText { get => currentPriceText; set => Set(ref currentPriceText, value ?? string.Empty, nameof(CurrentPriceText)); }
    public string CurrentPriceAutomationName { get => currentPriceAutomationName; set => Set(ref currentPriceAutomationName, value ?? string.Empty, nameof(CurrentPriceAutomationName)); }
    public string SavingsLineText { get => savingsLineText; set => Set(ref savingsLineText, value ?? string.Empty, nameof(SavingsLineText)); }
    public string PriceSourceText { get => priceSourceText; set => Set(ref priceSourceText, value ?? string.Empty, nameof(PriceSourceText)); }
    public string PriceSourceAutomationName { get => priceSourceAutomationName; set => Set(ref priceSourceAutomationName, value ?? string.Empty, nameof(PriceSourceAutomationName)); }
    public string PriceSourceDetailText { get => priceSourceDetailText; set => Set(ref priceSourceDetailText, value ?? string.Empty, nameof(PriceSourceDetailText)); }
    public string AttributionText { get => attributionText; set => Set(ref attributionText, value ?? string.Empty, nameof(AttributionText)); }

    /// <summary>Formatted by the host, e.g. "18 h", for the out-of-outlook status.</summary>
    public string RequiredDurationText
    {
        get => requiredDurationText;
        set
        {
            if (Set(ref requiredDurationText, value ?? string.Empty, nameof(RequiredDurationText)))
            {
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasRequiredDuration)));
            }
        }
    }

    public string RequiredDurationAutomationName { get => requiredDurationAutomationName; set => Set(ref requiredDurationAutomationName, value ?? string.Empty, nameof(RequiredDurationAutomationName)); }
    public bool HasRequiredDuration => requiredDurationText.Length > 0;

    /// <summary>Formatted by the host in the planning zone, for the
    /// unpublished-tomorrow status. Empty when the host formatted no publication time.</summary>
    public string TomorrowPublicationTimeText { get => tomorrowPublicationTimeText; set => Set(ref tomorrowPublicationTimeText, value ?? string.Empty, nameof(TomorrowPublicationTimeText)); }

    /// <summary>The unpublished-tomorrow words: the host's formatted publication time when
    /// present, otherwise the generic line with no time invented. The keys are absent from
    /// the shipped resources, so the English fallbacks carry them until localization sync
    /// adds the card's own strings (mirroring Plan's TomorrowPending key).</summary>
    internal static string TomorrowStatusText(string? publicationTime) =>
        string.IsNullOrWhiteSpace(publicationTime)
            ? NowResources.Get(
                "ChargingPlannerStatusTomorrowPending", "Text",
                "Tomorrow's prices are not published yet")
            : NowResources.Format(
                "ChargingPlannerStatusTomorrowAt", "Text",
                "Tomorrow's prices arrive after {0}", publicationTime);

    public ChargingPlannerStatus Status
    {
        get => status;
        set
        {
            if (!Set(ref status, value, nameof(Status)))
            {
                return;
            }

            Set(ref isNoPrices, value == ChargingPlannerStatus.NoPrices, nameof(IsNoPrices));
            Set(ref isTomorrowNotPublished, value == ChargingPlannerStatus.TomorrowNotPublished, nameof(IsTomorrowNotPublished));
            Set(ref isLongerThanOutlook, value == ChargingPlannerStatus.LongerThanOutlook, nameof(IsLongerThanOutlook));
            Set(ref isPlannerNotConfigured, value == ChargingPlannerStatus.PlannerNotConfigured, nameof(IsPlannerNotConfigured));
            Set(ref isSpotNotConfigured, value == ChargingPlannerStatus.SpotNotConfigured, nameof(IsSpotNotConfigured));
            Set(ref isDemandCapNoData, value == ChargingPlannerStatus.DemandCapNoData, nameof(IsDemandCapNoData));
            Set(ref isAlreadyAtTarget, value == ChargingPlannerStatus.AlreadyAtTarget, nameof(IsAlreadyAtTarget));
            Set(ref isChargingDetailsOff, value == ChargingPlannerStatus.ChargingDetailsOff, nameof(IsChargingDetailsOff));
            Set(ref isHomeAssistantOwnsCharging, value == ChargingPlannerStatus.HomeAssistantOwnsCharging, nameof(IsHomeAssistantOwnsCharging));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasStatus)));
        }
    }

    public bool IsNoPrices => isNoPrices;
    public bool IsTomorrowNotPublished => isTomorrowNotPublished;
    public bool IsLongerThanOutlook => isLongerThanOutlook;
    public bool IsPlannerNotConfigured => isPlannerNotConfigured;
    public bool IsSpotNotConfigured => isSpotNotConfigured;
    public bool IsDemandCapNoData => isDemandCapNoData;
    public bool IsAlreadyAtTarget => isAlreadyAtTarget;
    public bool IsChargingDetailsOff => isChargingDetailsOff;
    public bool IsHomeAssistantOwnsCharging => isHomeAssistantOwnsCharging;
    public bool HasStatus => status != ChargingPlannerStatus.None;

    public bool IsLoading
    {
        get => isLoading;
        set
        {
            if (Set(ref isLoading, value, nameof(IsLoading)))
            {
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ShowEmpty)));
            }
        }
    }

    public bool IsEmpty
    {
        get => isEmpty;
        set
        {
            if (Set(ref isEmpty, value, nameof(IsEmpty)))
            {
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ShowEmpty)));
            }
        }
    }

    /// <summary>The empty state yields to both loading and an explicit status message.</summary>
    public bool ShowEmpty => isEmpty && !isLoading && status == ChargingPlannerStatus.None;

    public bool HasPlan { get => hasPlan; set => Set(ref hasPlan, value, nameof(HasPlan)); }
    public bool HasDayLabel { get => hasDayLabel; set => Set(ref hasDayLabel, value, nameof(HasDayLabel)); }
    public bool HasDetailLine { get => hasDetailLine; set => Set(ref hasDetailLine, value, nameof(HasDetailLine)); }
    public bool HasSavings { get => hasSavings; set => Set(ref hasSavings, value, nameof(HasSavings)); }
    public bool PriceSourceIsFallback { get => priceSourceIsFallback; set => Set(ref priceSourceIsFallback, value, nameof(PriceSourceIsFallback)); }
    public bool HasPriceSourceDetail { get => hasPriceSourceDetail; set => Set(ref hasPriceSourceDetail, value, nameof(HasPriceSourceDetail)); }
    public bool ShowSourceRow { get => showSourceRow; set => Set(ref showSourceRow, value, nameof(ShowSourceRow)); }
    public bool ShowAttribution { get => showAttribution; set => Set(ref showAttribution, value, nameof(ShowAttribution)); }
    public bool HasOwnSchedules { get => hasOwnSchedules; set => Set(ref hasOwnSchedules, value, nameof(HasOwnSchedules)); }
    public bool ShowOpenInPlan { get => showOpenInPlan; set => Set(ref showOpenInPlan, value, nameof(ShowOpenInPlan)); }
    public bool IsWindowLive { get => isWindowLive; set => Set(ref isWindowLive, value, nameof(IsWindowLive)); }

    /// <summary>Estimated cost to the charge target, already formatted with its unit. Empty means not reported.</summary>
    public string EstimatedCostText { get => estimatedCostText; set => Set(ref estimatedCostText, value ?? string.Empty, nameof(EstimatedCostText)); }
    public string EstimatedCostAutomationName { get => estimatedCostAutomationName; set => Set(ref estimatedCostAutomationName, value ?? string.Empty, nameof(EstimatedCostAutomationName)); }

    /// <summary>The cost label, e.g. "Estimated cost to 80%". Empty keeps the default "Estimated cost".</summary>
    public string EstimatedCostLabelText { get => estimatedCostLabelText; set => Set(ref estimatedCostLabelText, value ?? string.Empty, nameof(EstimatedCostLabelText)); }

    /// <summary>A muted line under the day chart, e.g. "kr/kWh. Now at 08:12." Empty hides it.</summary>
    public string ChartFootnoteText { get => chartFootnoteText; set => Set(ref chartFootnoteText, value ?? string.Empty, nameof(ChartFootnoteText)); }

    /// <summary>The price market's clock zone, already written as reader-facing copy.</summary>
    public string PlanningZoneText { get => planningZoneText; set => Set(ref planningZoneText, value ?? string.Empty, nameof(PlanningZoneText)); }

    /// <summary>Hourly prices for the day chart. Null, or no bars, hides the chart rather than drawing zeros.</summary>
    public ChargingPlannerPriceChart? PriceChart
    {
        get => priceChart;
        set
        {
            if (Set(ref priceChart, value, nameof(PriceChart)))
            {
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasPriceChart)));
            }
        }
    }

    public bool HasPriceChart => priceChart is { Bars.Count: > 0 };

    private bool Set<T>(ref T field, T value, string name)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        return true;
    }
}

/// <summary>
/// Reusable charging-planner card. It binds to a <see cref="ChargingPlannerViewModel"/> and raises
/// navigation events; it owns no provider, timer or command. The cheapest window is the largest
/// figure, with the planned average and the price now as figures over their labels.
/// </summary>
public sealed partial class ChargingPlannerCard : UserControl
{
    public static readonly DependencyProperty ViewModelProperty = DependencyProperty.Register(
        nameof(ViewModel),
        typeof(ChargingPlannerViewModel),
        typeof(ChargingPlannerCard),
        new PropertyMetadata(null, OnViewModelChanged));

    public static readonly DependencyProperty ReducedMotionProperty = DependencyProperty.Register(
        nameof(ReducedMotion),
        typeof(bool),
        typeof(ChargingPlannerCard),
        new PropertyMetadata(false, OnReducedMotionChanged));

    private Storyboard? livePulse;
    private ChargingPlannerViewModel? observedViewModel;
    private ClockCycle? chartClockOverride;
    private int scrubbedBarIndex = -1;
    private bool chartTextVisible;
    private double chartPlotLeft;
    private double chartPlotWidth;
    private double chartHours;

    public ChargingPlannerCard()
    {
        // A present value keeps compiled bindings valid before the host supplies its own view model.
        ViewModel = new ChargingPlannerViewModel();
        ReducedMotion = DetectReducedMotion();
        InitializeComponent();
        PriceChartCanvas.SizeChanged += (_, _) => RedrawPriceChart();
        PriceChartCanvas.PointerMoved += OnPriceChartPointerMoved;
        PriceChartCanvas.PointerPressed += OnPriceChartPointerPressed;
        PriceChartCanvas.PointerExited += OnPriceChartPointerExited;
        PriceChartCanvas.PointerCanceled += OnPriceChartPointerExited;
        PriceChartCanvas.KeyDown += OnPriceChartKeyDown;
        PriceChartCanvas.GotFocus += OnPriceChartGotFocus;
        PriceChartTextButton.Click += OnPriceChartTextClick;
        AutomationProperties.SetLiveSetting(PriceChartScrubReadout, AutomationLiveSetting.Polite);
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    public ChargingPlannerViewModel ViewModel
    {
        get => (ChargingPlannerViewModel)GetValue(ViewModelProperty);
        set => SetValue(ViewModelProperty, value ?? new ChargingPlannerViewModel());
    }

    /// <summary>True when the system prefers reduced motion: the cue stays, the pulse stops.</summary>
    public bool ReducedMotion
    {
        get => (bool)GetValue(ReducedMotionProperty);
        set => SetValue(ReducedMotionProperty, value);
    }

    public event EventHandler? OpenPlanRequested;

    /// <summary>The card's own heading. A page that already names the planner hides it.</summary>
    public bool ShowTitle
    {
        get => PlannerTitle.Visibility == Visibility.Visible;
        set => PlannerTitle.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Plan keeps its own navigation, while a card on Now remains linked to it.</summary>
    public bool ShowOpenInPlan { get; set; } = true;

    /// <summary>Applies the shared clock preference to chart labels and its text alternative.</summary>
    public void ApplyFormatPolicy(FormatPolicy? policy)
    {
        chartClockOverride = policy?.EffectiveClock;
        RedrawPriceChart();
        UpdateChartAccessibility();
    }

    private static void OnViewModelChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var card = (ChargingPlannerCard)d;
        if (e.NewValue is not ChargingPlannerViewModel)
        {
            card.SetValue(ViewModelProperty, new ChargingPlannerViewModel());
            return;
        }

        card.Bindings?.Update();
        card.AttachViewModel(e.NewValue as ChargingPlannerViewModel);
    }

    /// <summary>The host may override the detected preference by setting <see cref="ReducedMotion"/>.</summary>
    private static bool DetectReducedMotion() => NowMotion.ReducedMotionPreferred;

    private static void OnReducedMotionChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((ChargingPlannerCard)d).UpdateMotion();

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        AttachViewModel(ViewModel);
        NowMotion.WindowMotionChanged -= UpdateMotion;
        NowMotion.WindowMotionChanged += UpdateMotion;
        UpdateMotion();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        NowMotion.WindowMotionChanged -= UpdateMotion;
        if (observedViewModel is not null)
        {
            observedViewModel.PropertyChanged -= OnViewModelPropertyChanged;
            observedViewModel = null;
        }

        livePulse?.Stop();
    }

    private void AttachViewModel(ChargingPlannerViewModel? viewModel)
    {
        if (ReferenceEquals(observedViewModel, viewModel))
        {
            return;
        }

        if (observedViewModel is not null)
        {
            observedViewModel.PropertyChanged -= OnViewModelPropertyChanged;
        }

        observedViewModel = viewModel;
        if (viewModel is not null)
        {
            viewModel.PropertyChanged += OnViewModelPropertyChanged;
        }

        scrubbedBarIndex = -1;
        chartTextVisible = false;
        RedrawPriceChart();
        UpdateChartAccessibility();
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        UpdateChartAccessibility();
        if (e.PropertyName is nameof(ChargingPlannerViewModel.IsWindowLive) ||
            string.IsNullOrEmpty(e.PropertyName))
        {
            UpdateMotion();
        }

        if (e.PropertyName is nameof(ChargingPlannerViewModel.PriceChart) or nameof(ChargingPlannerViewModel.HasPriceChart)
            or nameof(ChargingPlannerViewModel.HasPlan) or nameof(ChargingPlannerViewModel.IsLoading) or ""
            or null)
        {
            scrubbedBarIndex = -1;
            RedrawPriceChart();
        }
    }

    /// <summary>
    /// Draws the hourly price chart on a canvas. Bars share one grey; planned hours use the live
    /// colour on a faint band; height is the only price encoding. Gridlines are labelled from zero.
    /// </summary>
    private void RedrawPriceChart()
    {
        // The view model can be attached while the constructor is still creating the tree.
        if (PriceChartCanvas is null)
        {
            return;
        }

        PriceChartCanvas.Children.Clear();
        chartPlotLeft = 0;
        chartPlotWidth = 0;
        chartHours = 0;
        var chart = ViewModel.PriceChart;
        var width = PriceChartCanvas.ActualWidth;
        if (chart is null || chart.Bars.Count == 0 || width <= 0)
        {
            UpdatePriceChartTextMode();
            return;
        }

        const double axisWidth = 36;
        const double plotTop = 6;
        const double plotHeight = 154;
        const double hourLabelTop = 174;
        var plotLeft = axisWidth;
        var plotWidth = Math.Max(0, width - axisWidth);
        var hourlyWidth = plotWidth / chart.Hours;
        var ceiling = Math.Max(0.5, Math.Ceiling(chart.Bars.Max(bar => bar.Price) * 2) / 2);
        var floor = Math.Min(0, Math.Floor(chart.Bars.Min(bar => bar.Price) * 2) / 2);
        var plotBottom = plotTop + plotHeight;
        chartPlotLeft = plotLeft;
        chartPlotWidth = plotWidth;
        chartHours = chart.Hours;
        double YOf(double price) => plotBottom - (price - floor) / (ceiling - floor) * plotHeight;
        var zero = YOf(0);

        var levels = floor < 0 ? new[] { floor, 0, ceiling } : new[] { 0, ceiling / 2, ceiling };
        foreach (var level in levels)
        {
            var y = YOf(level);
            AddChartRect("PlannerChartGridStyle", plotLeft, y, plotWidth, 1);
            var label = new TextBlock
            {
                Text = level.ToString("0.0", CultureInfo.CurrentCulture),
                Style = CaptionStyle
            };
            Canvas.SetLeft(label, 0);
            Canvas.SetTop(label, Math.Max(0, y - 7));
            PriceChartCanvas.Children.Add(label);
        }

        // The planned band spans the first to the last planned hour.
        var planned = chart.Bars.Where(bar => bar.Planned).ToArray();
        if (planned.Length > 0)
        {
            var from = plotLeft + planned.Min(bar => bar.StartHour) * hourlyWidth;
            var to = plotLeft + planned.Max(bar => bar.EndHour) * hourlyWidth;
            AddChartRect("PlannerChartBandStyle", from, plotTop, to - from, plotHeight);
        }

        foreach (var bar in chart.Bars)
        {
            var y = YOf(bar.Price);
            var height = Math.Max(1, Math.Abs(zero - y));
            AddChartRect(bar.Planned ? "PlannerChartPlannedStyle" : "PlannerChartBarStyle",
                plotLeft + bar.StartHour * hourlyWidth, bar.Price >= 0 ? Math.Min(zero - 1, y) : zero,
                Math.Max(0.5, (bar.EndHour - bar.StartHour) * hourlyWidth - 0.5),
                height);
        }

        if (chart.NowHour >= 0 && chart.NowHour <= chart.Hours)
        {
            AddChartRect("PlannerChartNowStyle", plotLeft + chart.NowHour * hourlyWidth,
                plotTop - 6, 1, plotHeight + 6);
        }

        for (var hourMark = 6; hourMark < chart.Hours; hourMark += 6)
        {
            var local = TimeZoneInfo.ConvertTime(chart.Origin.AddHours(hourMark), chart.TimeZone);
            if (local.TimeOfDay != TimeSpan.Zero)
            {
                AddChartTimeLabel(
                    local.ToString(
                        EffectiveChartClock == ClockCycle.TwelveHour ? "hh:mm tt" : "HH:mm",
                        CultureInfo.CurrentCulture),
                    plotLeft + hourMark * hourlyWidth,
                    hourLabelTop);
            }
        }

        DrawChartMidnights(chart, hourlyWidth, plotTop, plotHeight, hourLabelTop);
        DrawChartSelection(hourlyWidth, plotTop, plotHeight);
        UpdatePriceChartTextMode();
    }

    private void DrawChartMidnights(
        ChargingPlannerPriceChart chart, double hourlyWidth, double plotTop,
        double plotHeight, double labelTop)
    {
        var firstDay = TimeZoneInfo.ConvertTime(chart.Origin, chart.TimeZone).Date;
        var lastDay = TimeZoneInfo.ConvertTime(
            chart.Origin.AddHours(chart.Hours), chart.TimeZone).Date.AddDays(1);
        for (var day = firstDay; day <= lastDay; day = day.AddDays(1))
        {
            var midnight = GridTariffZones.ResolveWallTime(
                new DateTime(day.Year, day.Month, day.Day, 0, 0, 0, DateTimeKind.Unspecified),
                chart.TimeZone);
            var hour = (midnight - chart.Origin).TotalHours;
            if (hour < 0 || hour > chart.Hours)
            {
                continue;
            }

            var x = chartPlotLeft + hour * hourlyWidth;
            AddChartRect("PlannerChartGridStyle", Math.Clamp(x, chartPlotLeft, chartPlotLeft + chartPlotWidth),
                plotTop, 1, plotHeight);
            AddChartTimeLabel(
                TimeZoneInfo.ConvertTime(midnight, chart.TimeZone)
                    .ToString("ddd d MMM", CultureInfo.CurrentCulture),
                x, labelTop);
        }
    }

    private void AddChartTimeLabel(string text, double center, double top)
    {
        var label = new TextBlock
        {
            Text = text,
            Style = CaptionStyle
        };
        label.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        var left = Math.Clamp(
            center - label.DesiredSize.Width / 2,
            0,
            Math.Max(0, PriceChartCanvas.ActualWidth - label.DesiredSize.Width));
        Canvas.SetLeft(label, left);
        Canvas.SetTop(label, top);
        PriceChartCanvas.Children.Add(label);
    }

    private void DrawChartSelection(double hourlyWidth, double plotTop, double plotHeight)
    {
        if (ViewModel.PriceChart is not { } chart
            || scrubbedBarIndex < 0
            || scrubbedBarIndex >= chart.Bars.Count)
        {
            UpdatePriceChartScrubReadout();
            return;
        }

        var bar = chart.Bars[scrubbedBarIndex];
        var x = chartPlotLeft + (bar.StartHour + bar.EndHour) / 2 * hourlyWidth;
        AddChartRect("PlannerChartNowStyle", x, plotTop - 6, 2, plotHeight + 6);
        UpdatePriceChartScrubReadout();
    }

    private void UpdateChartAccessibility()
    {
        if (PriceChartCanvas is null)
        {
            return;
        }

        PriceChartCanvas.IsTabStop = ViewModel.HasPriceChart;
        AutomationProperties.SetName(
            PriceChartCanvas,
            NowResources.Get("ChargingPlannerPriceFigures", "AutomationProperties.Name", "Hourly prices"));
        PriceChartTextAlternative.Text = PriceChartText();
        PriceChartSummary.Text = BuildPriceChartSummaryText();
        var summary = new[]
            {
                ViewModel.WindowAutomationName,
                ViewModel.WindowText,
                ViewModel.DetailLineText,
                PlannedAverageFigureName(
                    ViewModel.PlannedAverageText,
                    ViewModel.PlannedAverageAutomationName),
                CurrentPriceFigureName(
                    ViewModel.CurrentPriceText,
                    ViewModel.CurrentPriceAutomationName),
                EstimatedCostFigureName(
                    ViewModel.EstimatedCostText,
                    ViewModel.EstimatedCostAutomationName),
                ViewModel.ChartFootnoteText
            }
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var chartText = PriceChartText();
        AutomationProperties.SetHelpText(
            PriceChartCanvas,
            string.Join(". ", summary.Concat(new[] { PriceChartSummary.Text, chartText })
                .Where(value => !string.IsNullOrWhiteSpace(value))));
        AutomationProperties.SetName(PriceChartTextScroller, PriceChartSummary.Text);
        AutomationProperties.SetHelpText(PriceChartTextButton, PriceChartSummary.Text);
        AutomationProperties.SetItemStatus(PriceChartCanvas, PriceChartSummary.Text);
        UpdatePriceChartTextMode();
    }

    private ClockCycle EffectiveChartClock =>
        chartClockOverride ?? ViewModel.ChartClockCycle;

    private string PriceChartText()
    {
        if (ViewModel.PriceChart is not { } chart)
        {
            return string.Empty;
        }

        return string.Join(
            "\n",
            chart.Bars.Select(bar =>
            {
                var start = chart.Origin.AddHours(bar.StartHour);
                var end = chart.Origin.AddHours(bar.EndHour);
                var planned = bar.Planned
                    ? NowResources.Get(
                        "ChargingPlannerChartPlanned", "Text", ", planned window")
                    : string.Empty;
                return string.Concat(
                    FormatChartClock(chart, start),
                    "–",
                    FormatChartClock(chart, end),
                    ": ",
                    bar.Price.ToString("0.00", CultureInfo.CurrentCulture),
                    " ",
                    ViewModel.PricePerUnit,
                    planned);
            }));
    }

    private string BuildPriceChartSummaryText()
    {
        if (ViewModel.PriceChart is not { Bars.Count: > 0 } chart)
        {
            return string.Empty;
        }

        var cheapest = chart.Bars.MinBy(bar => bar.Price)!;
        var highest = chart.Bars.MaxBy(bar => bar.Price)!;
        var countText = string.Format(
            CultureInfo.CurrentCulture,
            NowResources.Get(
                "ChargingPlannerChartSummary", "Text",
                "{0} price intervals. Lowest {1} at {2}. Highest {3} at {4}."),
            chart.Bars.Count,
            cheapest.Price.ToString("0.00", CultureInfo.CurrentCulture) + " " + ViewModel.PricePerUnit,
            FormatChartClock(chart, chart.Origin.AddHours(cheapest.StartHour)),
            highest.Price.ToString("0.00", CultureInfo.CurrentCulture) + " " + ViewModel.PricePerUnit,
            FormatChartClock(chart, chart.Origin.AddHours(highest.StartHour)));
        return string.IsNullOrWhiteSpace(ViewModel.PlanningZoneText)
            ? countText
            : countText + ". " + ViewModel.PlanningZoneText + ".";
    }

    private string FormatChartClock(ChargingPlannerPriceChart chart, DateTimeOffset value) =>
        TimeZoneInfo.ConvertTime(value, chart.TimeZone).ToString(
            EffectiveChartClock == ClockCycle.TwelveHour ? "hh:mm tt" : "HH:mm",
            CultureInfo.CurrentCulture);

    private void UpdatePriceChartScrubReadout()
    {
        if (PriceChartScrubReadout is null)
        {
            return;
        }

        if (ViewModel.PriceChart is not { } chart
            || scrubbedBarIndex < 0
            || scrubbedBarIndex >= chart.Bars.Count)
        {
            PriceChartScrubReadout.Text = string.Empty;
            PriceChartScrubReadout.Visibility = Visibility.Collapsed;
            return;
        }

        var bar = chart.Bars[scrubbedBarIndex];
        var readout = string.Concat(
            FormatChartClock(chart, chart.Origin.AddHours(bar.StartHour)),
            "–",
            FormatChartClock(chart, chart.Origin.AddHours(bar.EndHour)),
            ": ",
            bar.Price.ToString("0.00", CultureInfo.CurrentCulture),
            " ",
            ViewModel.PricePerUnit);
        if (bar.Planned)
        {
            readout += NowResources.Get(
                "ChargingPlannerChartPlanned", "Text", ", planned window");
        }

        PriceChartScrubReadout.Text = readout;
        PriceChartScrubReadout.Visibility = Visibility.Visible;
        AutomationProperties.SetName(PriceChartScrubReadout, readout);
    }

    private void OnPriceChartPointerMoved(object sender, PointerRoutedEventArgs e) =>
        ScrubAt(e.GetCurrentPoint(PriceChartCanvas).Position.X);

    private void OnPriceChartPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        PriceChartCanvas.Focus(FocusState.Pointer);
        ScrubAt(e.GetCurrentPoint(PriceChartCanvas).Position.X);
    }

    private void OnPriceChartPointerExited(object sender, PointerRoutedEventArgs e) =>
        ClearScrubbedBar();

    private void ClearScrubbedBar()
    {
        if (scrubbedBarIndex < 0)
        {
            return;
        }

        scrubbedBarIndex = -1;
        RedrawPriceChart();
    }

    private void OnPriceChartGotFocus(object sender, RoutedEventArgs e)
    {
        if (scrubbedBarIndex >= 0 || ViewModel.PriceChart is not { } chart)
        {
            return;
        }

        var nearest = chart.Bars
            .Select((bar, index) => (Distance: Math.Abs((bar.StartHour + bar.EndHour) / 2 - chart.NowHour), Index: index))
            .MinBy(item => item.Distance)
            .Index;
        SetScrubbedBar(nearest);
    }

    private void OnPriceChartKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (ViewModel.PriceChart is not { Bars.Count: > 0 } chart)
        {
            return;
        }

        var next = e.Key switch
        {
            VirtualKey.Home => 0,
            VirtualKey.End => chart.Bars.Count - 1,
            VirtualKey.Left or VirtualKey.Up => Math.Max(
                0, scrubbedBarIndex < 0 ? chart.Bars.Count - 1 : scrubbedBarIndex - 1),
            VirtualKey.Right or VirtualKey.Down => Math.Min(
                chart.Bars.Count - 1, scrubbedBarIndex + 1),
            _ => -1
        };
        if (next >= 0)
        {
            SetScrubbedBar(next);
            e.Handled = true;
        }
    }

    private void ScrubAt(double x)
    {
        if (ViewModel.PriceChart is not { Bars.Count: > 0 } chart
            || chartPlotWidth <= 0
            || chartHours <= 0)
        {
            return;
        }

        if (x < chartPlotLeft || x > chartPlotLeft + chartPlotWidth)
        {
            ClearScrubbedBar();
            return;
        }

        var hour = (x - chartPlotLeft) / chartPlotWidth * chartHours;
        var nearest = chart.Bars
            .Select((bar, index) => (
                Distance: Math.Abs((bar.StartHour + bar.EndHour) / 2 - hour),
                Index: index))
            .MinBy(item => item.Distance)
            .Index;
        SetScrubbedBar(nearest);
    }

    private void SetScrubbedBar(int index)
    {
        if (index == scrubbedBarIndex)
        {
            UpdatePriceChartScrubReadout();
            return;
        }

        scrubbedBarIndex = index;
        RedrawPriceChart();
    }

    private void OnPriceChartTextClick(object sender, RoutedEventArgs e) =>
        UpdatePriceChartTextMode(!chartTextVisible);

    private void UpdatePriceChartTextMode() => UpdatePriceChartTextMode(chartTextVisible);

    private void UpdatePriceChartTextMode(bool showText)
    {
        if (PriceChartCanvas is null
            || PriceChartTextButton is null
            || PriceChartTextScroller is null)
        {
            return;
        }

        var hasChart = ViewModel.HasPriceChart;
        chartTextVisible = showText && hasChart;
        PriceChartCanvas.Visibility = Visible(hasChart && !chartTextVisible);
        PriceChartTextScroller.Visibility = Visible(hasChart && chartTextVisible);
        PriceChartTextScroller.IsTabStop = hasChart && chartTextVisible;
        PriceChartTextButton.Visibility = Visible(hasChart);
        var label = NowResources.Get(
            chartTextVisible ? "ChargingPlannerViewChart" : "ChargingPlannerViewText",
            "Content",
            chartTextVisible ? "View as chart" : "View as text");
        PriceChartTextButton.Content = label;
        AutomationProperties.SetName(PriceChartTextButton, label);
    }

    private static Style CaptionStyle => (Style)Application.Current.Resources["HisCaptionTextStyle"];

    private void AddChartRect(string styleKey, double left, double top, double width, double height)
    {
        var rect = new Rectangle
        {
            Width = Math.Max(0, width),
            Height = Math.Max(0, height),
            Style = (Style)Resources[styleKey]
        };
        Canvas.SetLeft(rect, left);
        Canvas.SetTop(rect, top);
        PriceChartCanvas.Children.Add(rect);
    }

    /// <summary>
    /// A live window keeps a muted amber cue under its label. With motion on it breathes while the
    /// control is loaded; with reduced motion the same 2 DIP underline is shown at full opacity and
    /// no animation is created. The cue is never the only carrier of the state.
    /// </summary>
    private void UpdateMotion()
    {
        livePulse?.Stop();
        livePulse = null;
        if (LiveUnderline is not { } cue)
        {
            return;
        }

        cue.Opacity = 1d;
        if (!NowMotion.AllowsContinuousMotion(ReducedMotion) || !IsLoaded || !ViewModel.IsWindowLive)
        {
            return;
        }

        livePulse = NowMotion.CreateBreath(cue, TimeSpan.FromSeconds(1.4));
        livePulse.Begin();
    }

    private void OpenPlanClick(object sender, RoutedEventArgs e) => OpenPlanRequested?.Invoke(this, EventArgs.Empty);

    private Visibility Visible(bool value) => value ? Visibility.Visible : Visibility.Collapsed;

    private Visibility VisibleWhen(string text) =>
        string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;

    /// <summary>The host's cost label when it names the target; otherwise the shared "Estimated cost".</summary>
    private string CostLabel(string text) =>
        string.IsNullOrWhiteSpace(text)
            ? Hisingen.App.Platform.AppStrings.Get("ChargingEstimatedCostLabel.Text", "Estimated cost")
            : text;

    /// <summary>A price the host did not report is a muted dash, never blank and never zero.</summary>
    private string Figure(string text) => string.IsNullOrWhiteSpace(text) ? "—" : text;

    /// <summary>A reported figure draws in ink; an unreported one draws a separate dash in the muted brush.</summary>
    private Visibility FilledVisible(string text) =>
        NowResources.FigureIsReported(text) ? Visibility.Visible : Visibility.Collapsed;

    private Visibility DashVisible(string text) =>
        NowResources.FigureIsReported(text) ? Visibility.Collapsed : Visibility.Visible;

    /// <summary>An estimated cost the host did not report reads "Unavailable", never zero.</summary>
    private string CostFigure(string text) =>
        string.IsNullOrWhiteSpace(text) ? NowResources.Get("PlanFigureUnavailable", "Unavailable") : text;

    private string FigureName(string text, string automationName, string label) =>
        string.IsNullOrWhiteSpace(text)
            ? NowResources.Format(
                "NowReadingNotReported", "Text", "{0}, not reported",
                label)
            : string.IsNullOrWhiteSpace(automationName) ? text : automationName;

    private string PlannedAverageFigureName(string text, string automationName) =>
        FigureName(
            text,
            automationName,
            NowResources.Get(
                "ChargingPlannedAverageLabel", "Text", "Planned average"));

    private string CurrentPriceFigureName(string text, string automationName) =>
        FigureName(
            text,
            automationName,
            NowResources.Get(
                "ChargingCurrentPriceLabel", "Text", "Now"));

    private string EstimatedCostFigureName(string text, string automationName) =>
        FigureName(
            text,
            automationName,
            NowResources.Get(
                "ChargingEstimatedCostLabel", "Text", "Estimated cost"));

    /// <summary>The one price message the card explains: unconfigured planner or market, no prices, tomorrow's file, a demand cap, too long, already at target, or charging details off.</summary>
    private string StatusMessage(ChargingPlannerStatus status) => status switch
    {
        ChargingPlannerStatus.NoPrices =>
            NowResources.Get("ChargingPlannerStatusNoPrices", "Text", "Prices unavailable right now"),
        ChargingPlannerStatus.CurrentPriceUnavailable =>
            NowResources.Get(
                "ChargingPlannerStatusNoCurrent",
                "Text",
                "No price for the current time; available prices are shown below"),
        ChargingPlannerStatus.TomorrowNotPublished =>
            ChargingPlannerViewModel.TomorrowStatusText(ViewModel.TomorrowPublicationTimeText),
        ChargingPlannerStatus.LongerThanOutlook =>
            NowResources.Get("ChargingPlannerStatusTooLong", "Text", "A charge this long is outside the price outlook"),
        // These three read the same words the Plan surface's status panel uses for the same
        // figures, so Now and Plan never contradict each other about why there is no window.
        ChargingPlannerStatus.PlannerNotConfigured =>
            NowResources.Get(
                "ChargingPlannerStatusNotConfigured",
                "Text",
                "Turn on the Smart Charging Planner and choose a price source to see a charging window."),
        ChargingPlannerStatus.SpotNotConfigured =>
            NowResources.Get(
                "ChargingPlannerStatusSpotNotConfigured",
                "Text",
                "Add an ENTSO-E token and day-ahead zone in Settings to use spot prices in this market."),
        ChargingPlannerStatus.DemandCapNoData =>
            NowResources.Get(
                "ChargingPlannerStatusDemandCap",
                "Text",
                "No window fits the household cap with the meter data available."),
        ChargingPlannerStatus.AlreadyAtTarget =>
            NowResources.Get(
                "ChargingPlannerStatusAtTarget",
                "Text",
                "Battery is already at the charge target — no charge needed"),
        ChargingPlannerStatus.ChargingDetailsOff =>
            NowResources.Get(
                "ChargingPlannerStatusDetailsOff",
                "Text",
                "Turn on Charging details in Settings to see a charging window."),
        ChargingPlannerStatus.HomeAssistantOwnsCharging =>
            NowResources.Get(
                "ChargingPlannerStatusHomeAssistantOwns",
                "Text",
                "Home Assistant is running this car's charging plan — the local planner is paused."),
        _ => string.Empty
    };

    private Visibility And(bool first, bool second) =>
        first && second ? Visibility.Visible : Visibility.Collapsed;

    private Visibility AndNot(bool show, bool hide) =>
        show && !hide ? Visibility.Visible : Visibility.Collapsed;

    private Visibility OpenInPlanVisible(bool modelShowsLink) =>
        Visible(ShowOpenInPlan && modelShowsLink);

    private Visibility SourceVisible(bool show, bool loading) =>
        show && !loading ? Visibility.Visible : Visibility.Collapsed;
}
