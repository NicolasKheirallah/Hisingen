using System.ComponentModel;
using System.Globalization;
using Hisingen.Persistence.Auth;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace Hisingen.App.Views;

/// <summary>
/// Account sign-in surface. The reader picks a brand and whether they use a regular or a developer
/// account, and enters a VIN for a Polestar sign-in. Connecting and disconnecting are raised as
/// explicit events. This page owns no transport and makes no provider call, so it cannot start a
/// sign-in on its own.
/// </summary>
public sealed partial class SignInPage : Page
{
    /// <summary>What the shell needs to begin a flow. Contains no password, code or secret.</summary>
    public sealed record SignInRequest(
        WelcomePage.VehicleBrandChoice Brand,
        WelcomePage.SignInVariantChoice Variant,
        string AccountLabel,
        string? PolestarVin = null);

    /// <summary>What the Save button raises to the shell. Unlike <see cref="SignInRequest"/> this
    /// carries secrets, so it goes to the shell handler only: never log it, and never persist it
    /// in the page beyond the fields it came from.</summary>
    public sealed record VolvoCredentialsRequest(
        string ClientId, string ClientSecret, string ApiKey);

    public sealed class SignInViewModel : INotifyPropertyChanged
    {
        private readonly WelcomePage.WelcomeViewModel flow;
        private string callbackState = string.Empty;
        private DateTimeOffset callbackExpiresAt;
        private TimeSpan callbackRemaining;
        private bool callbackExpired;
        private string pastedCallback = string.Empty;
        private string polestarVin = string.Empty;
        private string volvoClientId = string.Empty;
        private string volvoClientSecret = string.Empty;
        private string volvoApiKey = string.Empty;
        private bool volvoCredentialsNeeded;
        private string volvoCredentialsError = string.Empty;

        /// <summary>Raised when the reader asks to save the entered Volvo registration. Carries the
        /// values to the shell handler only; the page never logs or persists them.</summary>
        public event EventHandler<VolvoCredentialsRequest>? VolvoCredentialsSaveRequested;

        public SignInViewModel(WelcomePage.WelcomeViewModel flow)
        {
            ArgumentNullException.ThrowIfNull(flow);
            this.flow = flow;
            flow.PropertyChanged += (_, _) => RaiseAll();
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        public bool CanConnect => flow.Flow.CanConnect
            && (!RequiresPolestarVin || NormalizedPolestarVin is not null)
            && !(VolvoSelected && VolvoCredentialsNeeded);

        /// <summary>The Developer Portal has no interactive garage discovery, so its VIN is
        /// required. A regular Polestar sign-in lists the account's cars first.</summary>
        private bool RequiresPolestarVin => PolestarSelected && DataPortalSelected;

        public Visibility PolestarVinVisibility => Visible(PolestarSelected);

        public Visibility PolestarVinHintVisibility => Visible(PolestarSelected && WebLoopbackSelected);

        /// <summary>The optional fallback VIN, or null when the field is empty or malformed.
        /// Never a token or a secret.</summary>
        public string? NormalizedPolestarVin =>
            PolestarSelected ? AccountSessions.NormalizePolestarVin(polestarVin) : null;

        public string PolestarVinHint => SettingsPage.Text("SignInPolestarVinHint",
            "Optional. Leave it blank to choose from the cars on your Polestar account after sign-in.");

        public string PolestarVin
        {
            get => polestarVin;
            set
            {
                var next = value ?? string.Empty;
                if (string.Equals(polestarVin, next, StringComparison.Ordinal))
                {
                    return;
                }

                polestarVin = next;
                RaiseAll();
            }
        }

        /// <summary>True while the shell has no Volvo client registration, so the reader must
        /// enter one on this page before Connect can start. Set by the host; the variant does
        /// not change it, because both Volvo account types use the same registration.</summary>
        public bool VolvoCredentialsNeeded
        {
            get => volvoCredentialsNeeded;
            set
            {
                if (volvoCredentialsNeeded == value)
                {
                    return;
                }

                volvoCredentialsNeeded = value;
                RaiseAll();
            }
        }

        public string VolvoClientId
        {
            get => volvoClientId;
            set
            {
                var next = value ?? string.Empty;
                if (string.Equals(volvoClientId, next, StringComparison.Ordinal))
                {
                    return;
                }

                volvoClientId = next;
                RaiseAll();
            }
        }

        public string VolvoClientSecret
        {
            get => volvoClientSecret;
            set
            {
                var next = value ?? string.Empty;
                if (string.Equals(volvoClientSecret, next, StringComparison.Ordinal))
                {
                    return;
                }

                volvoClientSecret = next;
                RaiseAll();
            }
        }

        public string VolvoApiKey
        {
            get => volvoApiKey;
            set
            {
                var next = value ?? string.Empty;
                if (string.Equals(volvoApiKey, next, StringComparison.Ordinal))
                {
                    return;
                }

                volvoApiKey = next;
                RaiseAll();
            }
        }

        /// <summary>Save needs the complete registration; Volvo requires all three values.</summary>
        public bool CanSaveVolvoCredentials =>
            !string.IsNullOrWhiteSpace(volvoClientId)
            && !string.IsNullOrWhiteSpace(volvoClientSecret)
            && !string.IsNullOrWhiteSpace(volvoApiKey);

        /// <summary>The panel shows for Volvo whenever the registration is missing, for the
        /// regular and the developer account type alike.</summary>
        public Visibility VolvoCredentialsVisibility =>
            Visible(VolvoSelected && VolvoCredentialsNeeded);

        public string VolvoCredentialsTitle => SettingsPage.Text("SignInVolvoCredentialsTitle",
            "Volvo developer credentials");

        public string VolvoCredentialsHint => SettingsPage.Text("SignInVolvoCredentialsHint",
            "Register a free app at developer.volvocars.com to get a client ID, a client secret and a VCC API key, then enter them here. They are saved on this PC only.");

        public string VolvoCredentialsError => volvoCredentialsError;

        public Visibility VolvoCredentialsErrorVisibility =>
            Visible(volvoCredentialsError.Length > 0);

        /// <summary>Sends the entered registration, trimmed, to the shell handler. Nothing is
        /// stored or logged here.</summary>
        public void RequestSaveVolvoCredentials()
        {
            if (!CanSaveVolvoCredentials)
            {
                return;
            }

            VolvoCredentialsSaveRequested?.Invoke(this, new VolvoCredentialsRequest(
                volvoClientId.Trim(), volvoClientSecret.Trim(), volvoApiKey.Trim()));
        }

        /// <summary>The host stored the registration and rebuilt Volvo sign-in: drop every
        /// entered value and hide the panel so Connect can be chosen.</summary>
        public void ReportVolvoCredentialsSaved()
        {
            volvoClientId = string.Empty;
            volvoClientSecret = string.Empty;
            volvoApiKey = string.Empty;
            volvoCredentialsError = string.Empty;
            volvoCredentialsNeeded = false;
            RaiseAll();
        }

        /// <summary>Shows the host's generic save failure. Entered values stay in the fields
        /// so the reader can correct and save again.</summary>
        public void ReportVolvoCredentialsError(string message)
        {
            volvoCredentialsError = message ?? string.Empty;
            RaiseAll();
        }

        public bool CanDisconnect => flow.Flow.ConnectRequested;

        /// <summary>
        /// True from the moment the shell is asked to connect until it reports a failure, a
        /// disconnect or completion. The page shows the waiting state for exactly this span.
        /// </summary>
        public bool IsWaiting => flow.Flow.ConnectRequested;

        public bool IsNotWaiting => !IsWaiting;

        /// <summary>
        /// The browser redirect URL pasted back by the reader. Held only for the input binding;
        /// the page passes it on verbatim and never logs it.
        /// </summary>
        public string PastedCallback
        {
            get => pastedCallback;
            set
            {
                var next = value ?? string.Empty;
                if (string.Equals(pastedCallback, next, StringComparison.Ordinal))
                {
                    return;
                }

                pastedCallback = next;
                RaiseAll();
            }
        }

        // The paste field lives in the waiting panel, so it must stay completable while waiting.
        public bool CanComplete => pastedCallback.Length > 0;

        public Visibility CompleteVisibility => Visible(CanComplete);

        public Visibility WaitingVisibility => Visible(IsWaiting);

        public Visibility NotWaitingVisibility => Visible(!IsWaiting);

        public bool PolestarSelected => flow.Flow.Brand == WelcomePage.VehicleBrandChoice.Polestar;

        public bool VolvoSelected => flow.Flow.Brand == WelcomePage.VehicleBrandChoice.Volvo;

        private bool IsVolvo => flow.Flow.Brand == WelcomePage.VehicleBrandChoice.Volvo;

        /// <summary>Names the account the reader already has with the brand they picked.</summary>
        public string RegularDescription => IsVolvo
            ? SettingsPage.Text("SignInRegularVolvo", "Your Volvo ID. You sign in on Volvo's page in your browser.")
            : SettingsPage.Text("SignInRegularPolestar", "Your Polestar ID. You sign in on Polestar's page in your browser.");

        public string DeveloperDescription => IsVolvo
            ? SettingsPage.Text("SignInDeveloperVolvo", "The account you use on the Volvo Cars developer portal.")
            : SettingsPage.Text("SignInDeveloperPolestar", "The account you use on the Polestar developer portal.");

        public bool WebLoopbackSelected =>
            flow.Flow.SignInVariant == WelcomePage.SignInVariantChoice.WebLoopback;

        public bool DataPortalSelected =>
            flow.Flow.SignInVariant == WelcomePage.SignInVariantChoice.DataPortal;

        public Visibility ErrorVisibility => Visible(flow.Flow.Stage == WelcomePage.OnboardingStage.Failed);

        /// <summary>The one failure message the notice shows, resolved from the current failure.</summary>
        public string FailureText => flow.Flow.Failure switch
        {
            WelcomePage.OnboardingFailure.SignInFailed =>
                SettingsPage.Text("SignInFailedMessage.Text", "Sign-in failed. Try again."),
            WelcomePage.OnboardingFailure.CallbackExpired =>
                SettingsPage.Text("SignInCallbackExpiredMessage.Text", "The sign-in request expired. Try again."),
            WelcomePage.OnboardingFailure.ConnectionUnavailable =>
                SettingsPage.Text("SignInConnectionUnavailableMessage.Text", "Connection unavailable."),
            _ => string.Empty
        };

        /// <summary>
        /// Local expiry can elapse before the host reports a failure. The note shows then, unless
        /// the failure notice already says it.
        /// </summary>
        public Visibility ExpiredLineVisibility =>
            Visible(callbackExpired && flow.Flow.Failure != WelcomePage.OnboardingFailure.CallbackExpired);

        /// <summary>True while a callback is live and its countdown still has time left.</summary>
        public bool CountingDown => callbackState.Length > 0 && !callbackExpired;

        public Visibility ExpiryVisibility => Visible(CountingDown);

        public string ExpiryText => CountingDown
            ? string.Format(
                CultureInfo.CurrentCulture,
                SettingsPage.Text("SignInExpiresIn", "Expires in {0}"),
                Format(callbackRemaining))
            : string.Empty;

        /// <summary>Why Connect is disabled, in plain words. Empty when nothing is missing.</summary>
        public string ConnectReasonText
        {
            get
            {
                if (flow.Flow.Stage != WelcomePage.OnboardingStage.SignIn || flow.Flow.ConnectRequested)
                {
                    return string.Empty;
                }

                if (flow.Flow.Brand == WelcomePage.VehicleBrandChoice.None)
                {
                    return SettingsPage.Text("SignInNeedBrand", "Choose your car brand to continue.");
                }

                if (flow.Flow.SignInVariant == WelcomePage.SignInVariantChoice.None)
                {
                    return SettingsPage.Text("SignInNeedAccountType", "Choose an account to continue.");
                }

                if (VolvoSelected && VolvoCredentialsNeeded)
                {
                    return SettingsPage.Text("SignInVolvoCredentialsNeeded",
                        "Enter your Volvo developer credentials below to continue.");
                }

                return RequiresPolestarVin && NormalizedPolestarVin is null
                    ? SettingsPage.Text("SignInNeedPolestarVin",
                        "Enter your Polestar’s 17-character VIN for the Developer Portal.")
                    : string.Empty;
            }
        }

        public Visibility ConnectReasonVisibility => Visible(ConnectReasonText.Length > 0);

        /// <summary>Shows a one-time state with its expiry. The PKCE verifier is never supplied here.</summary>
        public void ShowCallbackState(string state, DateTimeOffset expiresAt, DateTimeOffset now)
        {
            if (string.IsNullOrWhiteSpace(state))
            {
                ClearCallback();
                return;
            }

            callbackState = state.Trim();
            callbackExpiresAt = expiresAt;
            RefreshExpiry(now);
        }

        public void RefreshExpiry(DateTimeOffset now)
        {
            if (callbackState.Length == 0)
            {
                return;
            }

            callbackRemaining = callbackExpiresAt - now;
            callbackExpired = callbackRemaining <= TimeSpan.Zero;
            RaiseAll();
        }

        public void ClearCallback()
        {
            if (callbackState.Length == 0 && !callbackExpired)
            {
                return;
            }

            callbackState = string.Empty;
            callbackExpiresAt = default;
            callbackRemaining = TimeSpan.Zero;
            callbackExpired = false;
            RaiseAll();
        }

        private void RaiseAll() =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));

        private static Visibility Visible(bool condition) =>
            condition ? Visibility.Visible : Visibility.Collapsed;

        private static string Format(TimeSpan remaining)
        {
            var value = remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero;
            return value.TotalHours >= 1d
                ? $"{(int)value.TotalHours:00}:{value.Minutes:00}:{value.Seconds:00}"
                : $"{value.Minutes:00}:{value.Seconds:00}";
        }
    }

    private readonly WelcomePage.WelcomeViewModel flow;
    private readonly SignInViewModel viewModel;

    public event EventHandler<SignInRequest>? ConnectRequested;

    /// <summary>Raised when the reader clicks Save on the Volvo credentials panel. Carries the
    /// entered registration to the shell handler only; the page writes and logs nothing.</summary>
    public event EventHandler<VolvoCredentialsRequest>? VolvoCredentialsSaveRequested;

    /// <summary>
    /// Raised only when the reader clicks Complete sign-in. Carries the pasted redirect URL
    /// unchanged; the page neither completes the flow nor keeps or logs the value.
    /// </summary>
    public event EventHandler<string>? CallbackPasteRequested;

    public event EventHandler? DisconnectRequested;

    public event EventHandler? RetryRequested;

    public event EventHandler? BackRequested;

    public SignInPage()
        : this(new WelcomePage.WelcomeViewModel())
    {
    }

    public SignInPage(WelcomePage.WelcomeViewModel flow, string? vin = null)
    {
        ArgumentNullException.ThrowIfNull(flow);
        InitializeComponent();
        this.flow = flow;
        viewModel = new SignInViewModel(flow) { PolestarVin = vin ?? string.Empty };
        DataContext = viewModel;
        viewModel.VolvoCredentialsSaveRequested += (_, request) =>
            VolvoCredentialsSaveRequested?.Invoke(this, request);
        lastFailure = flow.Flow.Failure;

        // Escape leaves the page the same way the Back button does. While a browser sign-in is
        // pending it cancels that attempt first, so the callback listener is not left running.
        var back = new KeyboardAccelerator { Key = VirtualKey.Escape };
        back.Invoked += (_, args) =>
        {
            args.Handled = true;
            if (viewModel.IsWaiting)
            {
                OnDisconnectClick(this, new RoutedEventArgs());
                return;
            }

            OnBackClick(this, new RoutedEventArgs());
        };
        KeyboardAccelerators.Add(back);

        // Enter in an entry field submits that field's step, as its primary button would.
        VolvoClientIdBox.KeyDown += OnSaveFieldKeyDown;
        VolvoClientSecretBox.KeyDown += OnSaveFieldKeyDown;
        VolvoApiKeyBox.KeyDown += OnSaveFieldKeyDown;
        CallbackPasteBox.KeyDown += OnCallbackFieldKeyDown;
        PolestarVinBox.KeyDown += OnVinFieldKeyDown;

        expiryTimer.Tick += (_, _) =>
        {
            viewModel.RefreshExpiry(DateTimeOffset.UtcNow);
            if (!viewModel.CountingDown)
            {
                expiryTimer.Stop();
            }
        };

        // The shell swaps this page out and back in, so subscribe and tick while it is on screen only.
        Loaded += (_, _) =>
        {
            flow.PropertyChanged -= OnFlowChanged;
            flow.PropertyChanged += OnFlowChanged;
            if (viewModel.CountingDown)
            {
                expiryTimer.Start();
            }

            // Start on the chosen account, so Enter or Space confirms it and Tab reaches Connect.
            // A sign-in already waiting has those choices disabled, so start on the callback box.
            if (viewModel.IsWaiting)
            {
                FocusCallbackBox();
                return;
            }

            var first = viewModel.DataPortalSelected ? (Control)DataPortalChoice : WebLoopbackChoice;
            first.Focus(FocusState.Programmatic);
        };
        Unloaded += (_, _) =>
        {
            flow.PropertyChanged -= OnFlowChanged;
            expiryTimer.Stop();
        };
    }

    private readonly DispatcherTimer expiryTimer = new() { Interval = TimeSpan.FromSeconds(1) };

    private WelcomePage.OnboardingFailure lastFailure;

    public WelcomePage.WelcomeViewModel Flow => flow;

    public void ShowCallbackState(string state, DateTimeOffset expiresAt, DateTimeOffset now)
    {
        viewModel.ShowCallbackState(state, expiresAt, now);
        if (viewModel.CountingDown)
        {
            expiryTimer.Start();
        }
        else
        {
            expiryTimer.Stop();
        }
    }

    public void RefreshCallbackExpiry(DateTimeOffset now) => viewModel.RefreshExpiry(now);

    public void ReportFailure(WelcomePage.OnboardingFailure failure) => flow.ReportFailure(failure);

    /// <summary>Tells the page whether Volvo sign-in has no registration yet, so the credential
    /// fields show. The host sets this from the same availability Connect starts from.</summary>
    public void SetVolvoCredentialsNeeded(bool needed) => viewModel.VolvoCredentialsNeeded = needed;

    /// <summary>The host stored the registration and rebuilt Volvo sign-in: the panel hides and
    /// the entered values are dropped. Connect is left for the reader to choose.</summary>
    public void ReportVolvoCredentialsSaved() => viewModel.ReportVolvoCredentialsSaved();

    /// <summary>Shows the host's generic save failure inside the credentials panel.</summary>
    public void ReportVolvoCredentialsError(string message) =>
        viewModel.ReportVolvoCredentialsError(message);

    public void MarkDisconnected()
    {
        flow.Disconnect();
        viewModel.ClearCallback();
        expiryTimer.Stop();
    }

    private void OnFlowChanged(object? sender, PropertyChangedEventArgs e)
    {
        // The failure notice is an assertive live region: announce it when a new failure appears.
        var failure = flow.Flow.Failure;
        if (failure != lastFailure && failure != WelcomePage.OnboardingFailure.None)
        {
            DispatcherQueue.TryEnqueue(() =>
                FrameworkElementAutomationPeer.CreatePeerForElement(FailureTextBlock)
                    ?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged));
        }

        lastFailure = failure;
    }

    private void OnPolestarChecked(object sender, RoutedEventArgs e) =>
        flow.ChooseBrand(WelcomePage.VehicleBrandChoice.Polestar);

    private void OnVolvoChecked(object sender, RoutedEventArgs e) =>
        flow.ChooseBrand(WelcomePage.VehicleBrandChoice.Volvo);

    private void OnCompleteSignInClick(object sender, RoutedEventArgs e) =>
        CallbackPasteRequested?.Invoke(this, CallbackPasteBox.Text);

    private void OnSaveFieldKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter && viewModel.CanSaveVolvoCredentials)
        {
            e.Handled = true;
            viewModel.RequestSaveVolvoCredentials();
        }
    }

    private void OnCallbackFieldKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter && viewModel.CanComplete)
        {
            e.Handled = true;
            OnCompleteSignInClick(sender, e);
        }
    }

    private void OnVinFieldKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter && viewModel.CanConnect)
        {
            e.Handled = true;
            OnConnectClick(sender, e);
        }
    }

    private void OnSaveVolvoCredentialsClick(object sender, RoutedEventArgs e) =>
        viewModel.RequestSaveVolvoCredentials();

    private void OnWebLoopbackChecked(object sender, RoutedEventArgs e) =>
        flow.SelectVariant(WelcomePage.SignInVariantChoice.WebLoopback);

    private void OnDataPortalChecked(object sender, RoutedEventArgs e) =>
        flow.SelectVariant(WelcomePage.SignInVariantChoice.DataPortal);

    private void OnConnectClick(object sender, RoutedEventArgs e)
    {
        if (!viewModel.CanConnect || !flow.Connect())
        {
            return;
        }

        ConnectRequested?.Invoke(this, new SignInRequest(
            flow.Flow.Brand, flow.Flow.SignInVariant, flow.Flow.AccountLabel, viewModel.NormalizedPolestarVin));

        // Connect and the brand choices disable or collapse as waiting starts, which would drop
        // focus to the page. The reader's next step is pasting the redirect, so move there.
        FocusCallbackBox();
    }

    private void FocusCallbackBox() =>
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (viewModel.IsWaiting)
            {
                CallbackPasteBox.Focus(FocusState.Programmatic);
            }
        });

    private void OnDisconnectClick(object sender, RoutedEventArgs e)
    {
        viewModel.ClearCallback();
        expiryTimer.Stop();
        flow.Disconnect();
        // Returning to Welcome must not throw away the brand, preset or consent already chosen.
        flow.ReturnToWelcome();
        DisconnectRequested?.Invoke(this, EventArgs.Empty);
        // The host routes BackRequested to the welcome page; cancelling a sign-in uses that same
        // route so the reader can adjust the choices or add an account again.
        BackRequested?.Invoke(this, EventArgs.Empty);
    }

    private void OnRetryClick(object sender, RoutedEventArgs e)
    {
        flow.Retry();
        RetryRequested?.Invoke(this, EventArgs.Empty);
    }

    private void OnBackClick(object sender, RoutedEventArgs e)
    {
        flow.ReturnToWelcome();
        BackRequested?.Invoke(this, EventArgs.Empty);
    }
}
