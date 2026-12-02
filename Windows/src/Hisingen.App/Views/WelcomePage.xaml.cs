using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;

namespace Hisingen.App.Views;

/// <summary>
/// First-launch onboarding surface. Every transition is a pure state change; opening the sign-in
/// page, authorizing remote commands and completing setup are raised as events for the shell to
/// perform. This page never starts a provider request or signs anyone in by itself.
/// </summary>
public sealed partial class WelcomePage : Page
{
    public enum OnboardingStage
    {
        Welcome = 1,
        BrandChoice = 2,
        Features = 3,
        RemoteConsent = 4,
        SignIn = 5,
        EmptyGarage = 6,
        Failed = 7,
        Completed = 8
    }

    public enum VehicleBrandChoice
    {
        None = 0,
        Polestar = 1,
        Volvo = 2
    }

    public enum FeaturePresetChoice
    {
        None = 0,
        Recommended = 1,
        Safe = 2,
        Remote = 3
    }

    public enum SignInVariantChoice
    {
        None = 0,
        WebLoopback = 1,
        DataPortal = 2
    }

    public enum OnboardingFailure
    {
        None = 0,
        SignInFailed = 1,
        CallbackExpired = 2,
        ConnectionUnavailable = 3
    }

    /// <summary>
    /// Pure onboarding state. Selecting a brand or a preset never moves the reader into sign-in,
    /// and the remote preset only asks for consent; it does not grant remote controls. A callback
    /// value, token or secret is never part of this state.
    /// </summary>
    public sealed record OnboardingFlow(
        OnboardingStage Stage,
        VehicleBrandChoice Brand,
        FeaturePresetChoice Preset,
        bool RemoteControlsConsent,
        SignInVariantChoice SignInVariant,
        string AccountLabel,
        bool ConnectRequested,
        OnboardingFailure Failure,
        bool Skipped = false)
    {
        public static OnboardingFlow Initial { get; } = new(
            OnboardingStage.Welcome, VehicleBrandChoice.None, FeaturePresetChoice.None,
            false, SignInVariantChoice.None, string.Empty, false, OnboardingFailure.None, false);

        public bool CanRequestSignIn =>
            Brand != VehicleBrandChoice.None
            && Stage is OnboardingStage.Welcome or OnboardingStage.BrandChoice
                or OnboardingStage.Features or OnboardingStage.EmptyGarage;

        // The account label is optional: the shell names the stored account after the brand when
        // the reader gives none.
        public bool CanConnect =>
            Stage == OnboardingStage.SignIn
            && Brand != VehicleBrandChoice.None
            && SignInVariant != SignInVariantChoice.None;

        public bool CanRetry => Stage == OnboardingStage.Failed;

        public bool CanComplete => Stage is not (
            OnboardingStage.RemoteConsent or OnboardingStage.SignIn or OnboardingStage.Completed);

        // On the sign-in page the reader can still switch brand; that keeps them on sign-in.
        public OnboardingFlow WithBrand(VehicleBrandChoice value) =>
            value == Brand || value == VehicleBrandChoice.None || ConnectRequested
                ? this
                : Stage is OnboardingStage.SignIn or OnboardingStage.Failed
                    ? this with { Brand = value, Stage = OnboardingStage.SignIn, Failure = OnboardingFailure.None }
                    : this with
                    {
                        Brand = value,
                        Stage = OnboardingStage.BrandChoice,
                        Failure = OnboardingFailure.None
                    };

        public OnboardingFlow WithPreset(FeaturePresetChoice value)
        {
            if (value == FeaturePresetChoice.None || value == Preset)
            {
                return this;
            }

            // Consent is never implied by a preset. Picking Remote only opens the consent step,
            // and moving to another preset withdraws a consent that belonged to the old choice.
            if (value == FeaturePresetChoice.Remote)
            {
                return this with
                {
                    Preset = value,
                    RemoteControlsConsent = false,
                    Stage = OnboardingStage.RemoteConsent,
                    Failure = OnboardingFailure.None
                };
            }

            return this with
            {
                Preset = value,
                RemoteControlsConsent = false,
                Stage = OnboardingStage.Features,
                Failure = OnboardingFailure.None
            };
        }

        public OnboardingFlow GrantRemoteConsent() =>
            Stage == OnboardingStage.RemoteConsent
                ? this with
                {
                    RemoteControlsConsent = true,
                    Stage = OnboardingStage.Features,
                    Failure = OnboardingFailure.None
                }
                : this;

        public OnboardingFlow DeclineRemoteConsent() =>
            Stage == OnboardingStage.RemoteConsent
                ? this with
                {
                    Preset = FeaturePresetChoice.None,
                    Stage = OnboardingStage.Features
                }
                : this;

        public OnboardingFlow OpenSignIn() =>
            Brand == VehicleBrandChoice.None || Stage == OnboardingStage.SignIn
                ? this
                : this with
                {
                    Stage = OnboardingStage.SignIn,
                    // Most readers have a regular account, so it starts chosen.
                    SignInVariant = SignInVariant == SignInVariantChoice.None
                        ? SignInVariantChoice.WebLoopback
                        : SignInVariant,
                    ConnectRequested = false,
                    Failure = OnboardingFailure.None
                };

        public OnboardingFlow SelectVariant(SignInVariantChoice value) =>
            Stage == OnboardingStage.SignIn && value != SignInVariantChoice.None && value != SignInVariant
                ? this with { SignInVariant = value }
                : this;

        public OnboardingFlow WithAccountLabel(string value)
        {
            var label = value?.Trim() ?? string.Empty;
            return string.Equals(label, AccountLabel, StringComparison.Ordinal)
                ? this
                : this with { AccountLabel = label };
        }

        public OnboardingFlow Connect() =>
            CanConnect && !ConnectRequested
                ? this with { ConnectRequested = true, Failure = OnboardingFailure.None }
                : this;

        public OnboardingFlow Disconnect() =>
            ConnectRequested ? this with { ConnectRequested = false } : this;

        public OnboardingFlow ReportEmptyGarage() =>
            this with { Stage = OnboardingStage.EmptyGarage, ConnectRequested = false };

        public OnboardingFlow ReportFailure(OnboardingFailure failure) =>
            failure == OnboardingFailure.None
                ? this
                : this with
                {
                    Stage = OnboardingStage.Failed,
                    Failure = failure,
                    ConnectRequested = false
                };

        public OnboardingFlow Retry() =>
            CanRetry
                ? this with
                {
                    Stage = OnboardingStage.SignIn,
                    Failure = OnboardingFailure.None,
                    ConnectRequested = false
                }
                : this;

        /// <summary>
        /// Restores choices saved by an earlier run. Consent is honoured only for the Remote preset:
        /// a saved preset on its own never grants remote control.
        /// </summary>
        public OnboardingFlow WithPersistedChoices(
            VehicleBrandChoice brand, FeaturePresetChoice preset, bool remoteConsentGranted) =>
            this with
            {
                Brand = brand,
                Preset = preset,
                RemoteControlsConsent = remoteConsentGranted && preset == FeaturePresetChoice.Remote,
                Stage = OnboardingStage.Welcome,
                SignInVariant = SignInVariantChoice.None,
                AccountLabel = string.Empty,
                ConnectRequested = false,
                Failure = OnboardingFailure.None
            };

        /// <summary>Returns to the first step without discarding the brand, preset or consent.</summary>
        public OnboardingFlow ReturnToWelcome() =>
            this with
            {
                Stage = OnboardingStage.Welcome,
                ConnectRequested = false,
                Failure = OnboardingFailure.None
            };

        public OnboardingFlow Complete() => Finish();

        public OnboardingFlow Skip() => Finish() with { Skipped = true };

        private OnboardingFlow Finish() =>
            CanComplete
                ? this with
                {
                    Stage = OnboardingStage.Completed,
                    ConnectRequested = false,
                    Failure = OnboardingFailure.None
                }
                : this;
    }

    /// <summary>Bindable projection of the pure flow. Nothing here reaches the network.</summary>
    public sealed class WelcomeViewModel : INotifyPropertyChanged
    {
        private OnboardingFlow flow = OnboardingFlow.Initial;

        public event PropertyChangedEventHandler? PropertyChanged;

        public OnboardingFlow Flow => flow;

        /// <summary>The choices the shell persists. Read directly so completion can save them.</summary>
        public VehicleBrandChoice SelectedBrand => flow.Brand;

        // Onboarding no longer asks for a preset: it is chosen in Settings, and setup starts on
        // the recommended set.
        public FeaturePresetChoice SelectedPreset =>
            flow.Preset == FeaturePresetChoice.None ? FeaturePresetChoice.Recommended : flow.Preset;

        /// <summary>True only after the reader explicitly allowed remote commands.</summary>
        public bool RemoteConsentGranted => flow.RemoteControlsConsent;

        /// <summary>Distinguishes Skip from an explicit completion for the host's persistence gate.</summary>
        public bool Skipped => flow.Skipped;

        public bool CanRequestSignIn => flow.CanRequestSignIn;

        public Visibility ErrorVisibility => Visible(flow.Stage == OnboardingStage.Failed);

        /// <summary>The one failure message the notice shows, resolved from the current failure.</summary>
        public string FailureText => flow.Failure switch
        {
            OnboardingFailure.SignInFailed =>
                SettingsPage.Text("WelcomeSignInFailed.Text", "Sign-in failed. Try again."),
            OnboardingFailure.CallbackExpired =>
                SettingsPage.Text("WelcomeCallbackExpired.Text", "The sign-in request expired. Try again."),
            OnboardingFailure.ConnectionUnavailable =>
                SettingsPage.Text("WelcomeConnectionUnavailable.Text", "Connection unavailable."),
            _ => string.Empty
        };

        public bool PolestarSelected => flow.Brand == VehicleBrandChoice.Polestar;

        public bool VolvoSelected => flow.Brand == VehicleBrandChoice.Volvo;

        public bool RecommendedSelected => flow.Preset == FeaturePresetChoice.Recommended;

        public bool SafeSelected => flow.Preset == FeaturePresetChoice.Safe;

        public bool RemoteSelected => flow.Preset == FeaturePresetChoice.Remote;

        public Visibility RemoteConsentVisibility => Visible(flow.Stage == OnboardingStage.RemoteConsent);

        public Visibility PolestarRemoteVisibility =>
            Visible(flow.Brand == VehicleBrandChoice.Polestar && flow.Stage != OnboardingStage.Completed);

        public Visibility EmptyGarageVisibility => Visible(flow.Stage == OnboardingStage.EmptyGarage);

        public Visibility DoneVisibility =>
            Visible(flow.CanComplete && flow.Stage != OnboardingStage.Welcome);

        public Visibility SkipVisibility => Visible(flow.Stage == OnboardingStage.Welcome);

        public void ChooseBrand(VehicleBrandChoice brand) => Apply(flow.WithBrand(brand));

        public void ChoosePreset(FeaturePresetChoice preset) => Apply(flow.WithPreset(preset));

        public void GrantRemoteConsent() => Apply(flow.GrantRemoteConsent());

        public void DeclineRemoteConsent() => Apply(flow.DeclineRemoteConsent());

        public void OpenSignIn() => Apply(flow.OpenSignIn());

        public void SelectVariant(SignInVariantChoice variant) => Apply(flow.SelectVariant(variant));

        public void SetAccountLabel(string value) => Apply(flow.WithAccountLabel(value));

        public bool Connect()
        {
            var next = flow.Connect();
            Apply(next);
            return next.ConnectRequested;
        }

        public void Disconnect() => Apply(flow.Disconnect());

        public void ReportEmptyGarage() => Apply(flow.ReportEmptyGarage());

        public void ReportFailure(OnboardingFailure failure) => Apply(flow.ReportFailure(failure));

        public void Retry() => Apply(flow.Retry());

        public void Complete() => Apply(flow.Complete());

        public void Skip() => Apply(flow.Skip());

        /// <summary>Adopts a flow held by the shell so both onboarding pages share one state.</summary>
        public void Adopt(OnboardingFlow next) => Apply(next);

        /// <summary>Restores the choices saved from a previous run before onboarding is shown.</summary>
        public void ApplyPersisted(
            VehicleBrandChoice brand, FeaturePresetChoice preset, bool remoteConsentGranted) =>
            Apply(flow.WithPersistedChoices(brand, preset, remoteConsentGranted));

        /// <summary>Cancelling sign-in keeps the chosen brand, preset and consent.</summary>
        public void ReturnToWelcome() => Apply(flow.ReturnToWelcome());

        private void Apply(OnboardingFlow next)
        {
            if (next == flow)
            {
                return;
            }

            flow = next;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
        }

        private static Visibility Visible(bool condition) =>
            condition ? Visibility.Visible : Visibility.Collapsed;
    }

    private readonly WelcomeViewModel viewModel;

    public event EventHandler<VehicleBrandChoice>? SignInRequested;

    public event EventHandler? AuthorizeRemoteRequested;

    public event EventHandler? RetryRequested;

    public event EventHandler? CompleteRequested;

    public WelcomePage()
        : this(new WelcomeViewModel())
    {
    }

    public WelcomePage(WelcomeViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        InitializeComponent();
        this.viewModel = viewModel;
        DataContext = viewModel;
        lastFailure = viewModel.Flow.Failure;
        // The shell swaps this page out and back in, so subscribe while it is on screen only.
        Loaded += (_, _) =>
        {
            viewModel.PropertyChanged -= OnViewModelChanged;
            viewModel.PropertyChanged += OnViewModelChanged;
            FocusFirstChoice();
        };
        Unloaded += (_, _) => viewModel.PropertyChanged -= OnViewModelChanged;
    }

    public WelcomeViewModel ViewModel => viewModel;

    /// <summary>The brand carried into sign-in and saved when onboarding completes.</summary>
    public VehicleBrandChoice SelectedBrand => viewModel.SelectedBrand;

    /// <summary>The recommended, safe or remote preset the reader chose.</summary>
    public FeaturePresetChoice SelectedPreset => viewModel.SelectedPreset;

    /// <summary>True only when remote commands were explicitly allowed, not merely preselected.</summary>
    public bool RemoteConsentGranted => viewModel.RemoteConsentGranted;

    /// <summary>True when the reader skipped setup, so the host does not persist completion.</summary>
    public bool Skipped => viewModel.Skipped;

    /// <summary>Restores choices saved by the shell on a later launch.</summary>
    public void ApplyPersisted(
        VehicleBrandChoice brand, FeaturePresetChoice preset, bool remoteConsentGranted) =>
        viewModel.ApplyPersisted(brand, preset, remoteConsentGranted);

    /// <summary>Finishes setup with the current choices and raises the shell's completion event.</summary>
    public void Complete()
    {
        viewModel.Complete();
        CompleteRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Finishes setup without signing in and raises the shell's completion event.</summary>
    public void Skip()
    {
        viewModel.Skip();
        CompleteRequested?.Invoke(this, EventArgs.Empty);
    }

    private OnboardingFailure lastFailure;

    /// <summary>Starts on the chosen brand, or the first one, so the keyboard can pick straight away.</summary>
    private void FocusFirstChoice()
    {
        var target = viewModel.VolvoSelected ? VolvoChoice : PolestarChoice;
        target.Focus(FocusState.Programmatic);
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        // The failure notice is an assertive live region: announce it when a new failure appears.
        var failure = viewModel.Flow.Failure;
        if (failure != lastFailure && failure != OnboardingFailure.None)
        {
            DispatcherQueue.TryEnqueue(() =>
                FrameworkElementAutomationPeer.CreatePeerForElement(FailureTextBlock)
                    ?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged));
        }

        lastFailure = failure;
    }

    // Checked also fires when the binding applies state from the flow; only a real change is acted on.
    private void OnPolestarChecked(object sender, RoutedEventArgs e)
    {
        if (viewModel.Flow.Brand != VehicleBrandChoice.Polestar)
        {
            viewModel.ChooseBrand(VehicleBrandChoice.Polestar);
        }
    }

    private void OnVolvoChecked(object sender, RoutedEventArgs e)
    {
        if (viewModel.Flow.Brand != VehicleBrandChoice.Volvo)
        {
            viewModel.ChooseBrand(VehicleBrandChoice.Volvo);
        }
    }

    private void OnRecommendedChecked(object sender, RoutedEventArgs e)
    {
        if (viewModel.Flow.Preset != FeaturePresetChoice.Recommended)
        {
            viewModel.ChoosePreset(FeaturePresetChoice.Recommended);
        }
    }

    private void OnSafeChecked(object sender, RoutedEventArgs e)
    {
        if (viewModel.Flow.Preset != FeaturePresetChoice.Safe)
        {
            viewModel.ChoosePreset(FeaturePresetChoice.Safe);
        }
    }

    private void OnRemoteChecked(object sender, RoutedEventArgs e)
    {
        if (viewModel.Flow.Preset != FeaturePresetChoice.Remote)
        {
            viewModel.ChoosePreset(FeaturePresetChoice.Remote);
        }
    }

    private void OnGrantRemoteClick(object sender, RoutedEventArgs e) =>
        viewModel.GrantRemoteConsent();

    private void OnDeclineRemoteClick(object sender, RoutedEventArgs e) =>
        viewModel.DeclineRemoteConsent();

    private void OnAuthorizeRemoteClick(object sender, RoutedEventArgs e) =>
        AuthorizeRemoteRequested?.Invoke(this, EventArgs.Empty);

    private void OnSignInClick(object sender, RoutedEventArgs e)
    {
        viewModel.OpenSignIn();
        SignInRequested?.Invoke(this, SelectedBrand);
    }

    /// <summary>
    /// Always available, including after Skip. This page only asks the shell to open sign-in; it
    /// starts no provider request and handles no callback or secret.
    /// </summary>
    private void OnAddAccountClick(object sender, RoutedEventArgs e)
    {
        viewModel.OpenSignIn();
        SignInRequested?.Invoke(this, SelectedBrand);
    }

    private void OnRetryClick(object sender, RoutedEventArgs e)
    {
        viewModel.Retry();
        RetryRequested?.Invoke(this, EventArgs.Empty);
    }

    private void OnDoneClick(object sender, RoutedEventArgs e) => Complete();

    private void OnSkipClick(object sender, RoutedEventArgs e) => Skip();
}
