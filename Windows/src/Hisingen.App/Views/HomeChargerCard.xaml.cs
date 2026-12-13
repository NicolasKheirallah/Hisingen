using System.Collections.Generic;
using System.ComponentModel;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;

namespace Hisingen.App.Views;

/// <summary>
/// Values for the paired home charger only. The charger's own connector state and evidence stay in
/// their own fields; the car's battery and connection stay in <see cref="VehicleLineText"/>. The
/// host resolves both from their separate sources and never merges one into the other.
/// </summary>
public sealed class HomeChargerViewModel : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    private string titleText = string.Empty;
    private string titleAutomationName = string.Empty;
    private string vehicleLineText = string.Empty;
    private string vehicleAutomationName = string.Empty;
    private string chargerStateText = string.Empty;
    private string chargerAutomationName = string.Empty;
    private string connectionEvidenceText = string.Empty;
    private string wallPowerText = string.Empty;
    private string wallPowerAutomationName = string.Empty;
    private string sessionEnergyText = string.Empty;
    private string sessionEnergyAutomationName = string.Empty;
    private string planText = string.Empty;
    private string planAutomationName = string.Empty;
    private string phaseLineText = string.Empty;
    private string noticeText = string.Empty;
    private string noticeDetailText = string.Empty;
    private string freshnessText = string.Empty;
    private string solarText = string.Empty;
    private string carbonText = string.Empty;
    private string tibberLiveText = string.Empty;
    private bool needsSavedLogin;
    private bool loginRejected;
    private bool isStale;
    private bool isCharging;
    private bool isWallPowerMeasured;
    private bool isSessionEnergyMeasured;
    private bool hasPlan;
    private bool showChargeNow;
    private bool showPause;
    private bool showResume;
    private bool showEditPlan;
    private bool showsScheduleActions = true;
    private bool canSendCommands;
    private bool canEditPlan = true;
    private bool isStartPending;
    private bool isPausePending;

    public string TitleText { get => titleText; set => Set(ref titleText, value ?? string.Empty, nameof(TitleText)); }
    public string TitleAutomationName { get => titleAutomationName; set => Set(ref titleAutomationName, value ?? string.Empty, nameof(TitleAutomationName)); }
    public string VehicleLineText { get => vehicleLineText; set => Set(ref vehicleLineText, value ?? string.Empty, nameof(VehicleLineText)); }
    public string VehicleAutomationName { get => vehicleAutomationName; set => Set(ref vehicleAutomationName, value ?? string.Empty, nameof(VehicleAutomationName)); }
    public string ChargerStateText { get => chargerStateText; set => Set(ref chargerStateText, value ?? string.Empty, nameof(ChargerStateText)); }
    public string ChargerAutomationName { get => chargerAutomationName; set => Set(ref chargerAutomationName, value ?? string.Empty, nameof(ChargerAutomationName)); }

    public string ConnectionEvidenceText
    {
        get => connectionEvidenceText;
        set
        {
            if (Set(ref connectionEvidenceText, value ?? string.Empty, nameof(ConnectionEvidenceText)))
            {
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasConnectionEvidence)));
            }
        }
    }

    public bool HasConnectionEvidence => connectionEvidenceText.Length > 0;

    public string WallPowerText { get => wallPowerText; set => Set(ref wallPowerText, value ?? string.Empty, nameof(WallPowerText)); }
    public string WallPowerAutomationName { get => wallPowerAutomationName; set => Set(ref wallPowerAutomationName, value ?? string.Empty, nameof(WallPowerAutomationName)); }
    public string SessionEnergyText { get => sessionEnergyText; set => Set(ref sessionEnergyText, value ?? string.Empty, nameof(SessionEnergyText)); }
    public string SessionEnergyAutomationName { get => sessionEnergyAutomationName; set => Set(ref sessionEnergyAutomationName, value ?? string.Empty, nameof(SessionEnergyAutomationName)); }
    public string PlanText { get => planText; set => Set(ref planText, value ?? string.Empty, nameof(PlanText)); }
    public string PlanAutomationName { get => planAutomationName; set => Set(ref planAutomationName, value ?? string.Empty, nameof(PlanAutomationName)); }

    public string PhaseLineText
    {
        get => phaseLineText;
        set
        {
            if (Set(ref phaseLineText, value ?? string.Empty, nameof(PhaseLineText)))
            {
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasPhaseLine)));
            }
        }
    }

    public bool HasPhaseLine => phaseLineText.Length > 0;

    public string NoticeText
    {
        get => noticeText;
        set
        {
            if (Set(ref noticeText, value ?? string.Empty, nameof(NoticeText)))
            {
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasNotice)));
            }
        }
    }

    public bool HasNotice => noticeText.Length > 0;

    /// <summary>True for the unpaired Tibber home-power-only card: it carries a measured
    /// line but no paired charger, so charger support/sign-in semantics must not claim it.</summary>
    public bool IsTibberLiveOnly { get; init; }

    public string NoticeDetailText
    {
        get => noticeDetailText;
        set
        {
            if (Set(ref noticeDetailText, value ?? string.Empty, nameof(NoticeDetailText)))
            {
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasNoticeDetail)));
            }
        }
    }

    public bool HasNoticeDetail => noticeDetailText.Length > 0;

    public string FreshnessText
    {
        get => freshnessText;
        set
        {
            if (Set(ref freshnessText, value ?? string.Empty, nameof(FreshnessText)))
            {
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasFreshness)));
            }
        }
    }

    public bool HasFreshness => freshnessText.Length > 0;

    /// <summary>The solar forecast for the charger's place, when a forecast was fetched.</summary>
    public string SolarText
    {
        get => solarText;
        set
        {
            if (Set(ref solarText, value ?? string.Empty, nameof(SolarText)))
            {
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasSolar)));
            }
        }
    }

    public bool HasSolar => solarText.Length > 0;

    /// <summary>Live grid carbon for the active market, when a reading was fetched.</summary>
    public string CarbonText
    {
        get => carbonText;
        set
        {
            if (Set(ref carbonText, value ?? string.Empty, nameof(CarbonText)))
            {
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasCarbon)));
            }
        }
    }

    public bool HasCarbon => carbonText.Length > 0;

    /// <summary>Live home power from the Tibber reader, when this refresh measured one. It is
    /// not a charger reading, so the host sets it whether or not a charger is paired.</summary>
    public string TibberLiveText
    {
        get => tibberLiveText;
        set
        {
            if (Set(ref tibberLiveText, value ?? string.Empty, nameof(TibberLiveText)))
            {
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasTibberLive)));
            }
        }
    }

    public bool HasTibberLive => tibberLiveText.Length > 0;

    /// <summary>No saved login for the paired service: the card asks the host to open sign-in.</summary>
    public bool NeedsSavedLogin { get => needsSavedLogin; set => Set(ref needsSavedLogin, value, nameof(NeedsSavedLogin)); }

    /// <summary>A saved login the service later rejected. The card keeps drawing and says where to fix it.</summary>
    public bool LoginRejected { get => loginRejected; set => Set(ref loginRejected, value, nameof(LoginRejected)); }

    public bool IsStale { get => isStale; set => Set(ref isStale, value, nameof(IsStale)); }
    public bool IsCharging { get => isCharging; set => Set(ref isCharging, value, nameof(IsCharging)); }
    public bool IsWallPowerMeasured { get => isWallPowerMeasured; set => Set(ref isWallPowerMeasured, value, nameof(IsWallPowerMeasured)); }
    public bool IsSessionEnergyMeasured { get => isSessionEnergyMeasured; set => Set(ref isSessionEnergyMeasured, value, nameof(IsSessionEnergyMeasured)); }
    public bool HasPlan { get => hasPlan; set => Set(ref hasPlan, value, nameof(HasPlan)); }
    public bool ShowChargeNow { get => showChargeNow; set => Set(ref showChargeNow, value, nameof(ShowChargeNow)); }
    public bool ShowPause { get => showPause; set => Set(ref showPause, value, nameof(ShowPause)); }
    public bool ShowResume { get => showResume; set => Set(ref showResume, value, nameof(ShowResume)); }
    public bool ShowEditPlan { get => showEditPlan; set => Set(ref showEditPlan, value, nameof(ShowEditPlan)); }

    /// <summary>True keeps the schedule actions on the card; false shows the Plan link instead.</summary>
    public bool ShowsScheduleActions { get => showsScheduleActions; set => Set(ref showsScheduleActions, value, nameof(ShowsScheduleActions)); }

    public bool CanSendCommands { get => canSendCommands; set => Set(ref canSendCommands, value, nameof(CanSendCommands)); }
    public bool CanEditPlan { get => canEditPlan; set => Set(ref canEditPlan, value, nameof(CanEditPlan)); }
    public bool IsStartPending { get => isStartPending; set => Set(ref isStartPending, value, nameof(IsStartPending)); }
    public bool IsPausePending { get => isPausePending; set => Set(ref isPausePending, value, nameof(IsPausePending)); }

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
/// Reusable home-charger card. It draws a charger's own wall power, session energy, plan and
/// notices, with measured and estimated figures labelled separately. Every action is an event;
/// the host supplies readings and dispatches commands through its own authority.
/// </summary>
public sealed partial class HomeChargerCard : UserControl
{
    public static readonly DependencyProperty ViewModelProperty = DependencyProperty.Register(
        nameof(ViewModel),
        typeof(HomeChargerViewModel),
        typeof(HomeChargerCard),
        new PropertyMetadata(null, OnViewModelChanged));

    public static readonly DependencyProperty ReducedMotionProperty = DependencyProperty.Register(
        nameof(ReducedMotion),
        typeof(bool),
        typeof(HomeChargerCard),
        new PropertyMetadata(false, OnReducedMotionChanged));

    public static readonly DependencyProperty IsSummaryProperty = DependencyProperty.Register(
        nameof(IsSummary),
        typeof(bool),
        typeof(HomeChargerCard),
        new PropertyMetadata(false, OnIsSummaryChanged));

    private Storyboard? wallPulse;
    private HomeChargerViewModel? observedViewModel;

    public HomeChargerCard()
    {
        ViewModel = new HomeChargerViewModel();
        ReducedMotion = DetectReducedMotion();
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    public HomeChargerViewModel ViewModel
    {
        get => (HomeChargerViewModel)GetValue(ViewModelProperty);
        set => SetValue(ViewModelProperty, value ?? new HomeChargerViewModel());
    }

    /// <summary>
    /// The summary Now draws: the charger's name, state and plan line, its notice, and the link to
    /// Plan. The figures, the charger labels and the actions wait for the full card on Plan.
    /// </summary>
    public bool IsSummary
    {
        get => (bool)GetValue(IsSummaryProperty);
        set => SetValue(IsSummaryProperty, value);
    }

    /// <summary>True when the system prefers reduced motion: the live cue stays, the pulse stops.</summary>
    public bool ReducedMotion
    {
        get => (bool)GetValue(ReducedMotionProperty);
        set => SetValue(ReducedMotionProperty, value);
    }

    public event EventHandler? SignInRequested;
    public event EventHandler? ChargeNowRequested;
    public event EventHandler? PauseRequested;
    public event EventHandler? ResumeRequested;
    public event EventHandler? EditPlanRequested;
    public event EventHandler? OpenPlanRequested;

    private static void OnViewModelChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var card = (HomeChargerCard)d;
        if (e.NewValue is not HomeChargerViewModel)
        {
            card.SetValue(ViewModelProperty, new HomeChargerViewModel());
            return;
        }

        card.Bindings?.Update();
        card.AttachViewModel(e.NewValue as HomeChargerViewModel);
    }

    /// <summary>The host may override the detected preference by setting <see cref="ReducedMotion"/>.</summary>
    private static bool DetectReducedMotion() => NowMotion.ReducedMotionPreferred;

    private static void OnReducedMotionChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((HomeChargerCard)d).UpdateMotion();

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

        wallPulse?.Stop();
    }

    private void AttachViewModel(HomeChargerViewModel? viewModel)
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
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(HomeChargerViewModel.IsCharging) ||
            string.IsNullOrEmpty(e.PropertyName))
        {
            UpdateMotion();
        }
    }

    /// <summary>Energy moving makes the amber mark breathe; reduced motion keeps it still and visible.</summary>
    private void UpdateMotion()
    {
        wallPulse?.Stop();
        wallPulse = null;
        if (ChargingMark is not { } mark)
        {
            return;
        }

        mark.Opacity = 1d;
        if (!NowMotion.AllowsContinuousMotion(ReducedMotion) || !IsLoaded || !ViewModel.IsCharging)
        {
            return;
        }

        wallPulse = NowMotion.CreateBreath(mark, TimeSpan.FromSeconds(1.4));
        wallPulse.Begin();
    }

    private void SignInClick(object sender, RoutedEventArgs e) => SignInRequested?.Invoke(this, EventArgs.Empty);

    private void ChargeNowClick(object sender, RoutedEventArgs e) => ChargeNowRequested?.Invoke(this, EventArgs.Empty);

    private void PauseClick(object sender, RoutedEventArgs e) => PauseRequested?.Invoke(this, EventArgs.Empty);

    private void ResumeClick(object sender, RoutedEventArgs e) => ResumeRequested?.Invoke(this, EventArgs.Empty);

    private void EditPlanClick(object sender, RoutedEventArgs e) => EditPlanRequested?.Invoke(this, EventArgs.Empty);

    private void OpenPlanClick(object sender, RoutedEventArgs e) => OpenPlanRequested?.Invoke(this, EventArgs.Empty);

    private Visibility Visible(bool value) => value ? Visibility.Visible : Visibility.Collapsed;

    private Visibility Not(bool value) => value ? Visibility.Collapsed : Visibility.Visible;

    private static void OnIsSummaryChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((HomeChargerCard)d).Bindings?.Update();

    /// <summary>Shows a part only on the full card.</summary>
    private Visibility FullVisible(bool summary) => Not(summary);

    /// <summary>Shows a full-card part only for a paired charger: the Tibber-live-only card
    /// carries no charger figures, state or rules to draw, in either presentation.</summary>
    private Visibility FullVisible(bool summary, bool tibberLiveOnly) =>
        Visible(!summary && !tibberLiveOnly);

    private Visibility PhaseVisible(bool hasPhase, bool summary) => Visible(hasPhase && !summary);

    private Visibility PlanRuleVisible(bool hasPlan, bool summary) => Visible(hasPlan && !summary);

    private Visibility PendingVisible(bool startPending, bool pausePending, bool summary) =>
        Visible((startPending || pausePending) && !summary);

    /// <summary>The summary's link always draws; the full card keeps its own rule.</summary>
    private Visibility OpenPlanVisible(bool showsScheduleActions, bool summary) =>
        Visible(summary || !showsScheduleActions);

    private double StateFontSize(bool summary) => summary ? 26d : 18d;

    private double PlanFontSize(bool summary) => summary ? 12d : 18d;

    private Brush PlanBrush(bool summary) =>
        Application.Current is { } app
            && app.Resources.TryGetValue(summary ? "HisingenMutedBrush" : "HisingenInkBrush", out var value)
            && value is Brush brush
            ? brush
            : new SolidColorBrush(summary ? Colors.Gray : Colors.Black);

    private Visibility Visible(bool first, bool second) =>
        first || second ? Visibility.Visible : Visibility.Collapsed;

    private Visibility Visible(bool first, bool second, bool third) =>
        first || second || third ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>A reading the charger did not report is a muted dash, never blank and never zero.</summary>
    private string Figure(string text) => string.IsNullOrWhiteSpace(text) ? "—" : text;

    /// <summary>A reported figure draws in ink; an unreported one draws a separate dash in the muted brush.</summary>
    private Visibility FilledVisible(string text) =>
        NowResources.FigureIsReported(text) ? Visibility.Visible : Visibility.Collapsed;

    private Visibility DashVisible(string text) =>
        NowResources.FigureIsReported(text) ? Visibility.Collapsed : Visibility.Visible;

    private string FigureName(string text, string automationName, string labelUid, string labelFallback) =>
        string.IsNullOrWhiteSpace(text)
            ? NowResources.Format(
                "NowReadingNotReported", "Text", "{0}, not reported",
                NowResources.Get(labelUid, "Text", labelFallback))
            : string.IsNullOrWhiteSpace(automationName) ? text : automationName;

    private string WallPowerLabel(bool measured) => LabelWithBasis(
        NowResources.Get("HomeChargerWallPowerLabel", "Text", "Wall power"),
        measured
            ? NowResources.Get("HomeChargerWallMeasured", "Text", "Measured")
            : NowResources.Get("HomeChargerWallEstimated", "Text", "Estimated"));

    private string SessionEnergyLabel(bool measured) => LabelWithBasis(
        NowResources.Get("HomeChargerSessionEnergyLabel", "Text", "Session energy"),
        measured
            ? NowResources.Get("HomeChargerEnergyMeasured", "Text", "Measured")
            : NowResources.Get("HomeChargerEnergyEstimated", "Text", "Estimated"));

    private static string LabelWithBasis(string label, string basis) => label + " · " + basis;

    private string PendingText(bool startPending, bool pausePending) =>
        startPending
            ? NowResources.Get("HomeChargerStarting", "Text", "Starting…")
            : pausePending
                ? NowResources.Get("HomeChargerPausing", "Text", "Pausing…")
                : string.Empty;

    private Visibility MainVisible(bool needsSavedLogin) =>
        needsSavedLogin ? Visibility.Collapsed : Visibility.Visible;

    /// <summary>A rejected login still draws the card; the sign-in prompt takes over only when no login is saved.</summary>
    private Visibility RejectedVisible(bool rejected, bool needsSavedLogin) =>
        rejected && !needsSavedLogin ? Visibility.Visible : Visibility.Collapsed;
}
