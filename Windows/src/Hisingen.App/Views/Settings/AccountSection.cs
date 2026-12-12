using Hisingen.Domain;
using Hisingen.Persistence.Auth;
using Hisingen.Persistence.Preferences;
using Hisingen.Persistence.Refresh;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;

using Hisingen.App.Platform;
namespace Hisingen.App.Views.Settings;

internal sealed class AccountSection : IDisposable
{
    private readonly SettingsServiceContext context;
    private readonly PreferencesStore preferences;
    private readonly TextBlock status;
    private readonly StackPanel accounts;
    private readonly TextBlock quota;
    private readonly List<Button> accountActions = [];
    private Button? addAccount;
    private Button? vinSignIn;
    private bool pending;

    public AccountSection(SettingsServiceContext context, PreferencesStore preferences)
    {
        this.context = context;
        this.preferences = preferences;
        context.Changed += RefreshAccounts;

        status = SettingsUi.Label(string.Empty, "HisBodyTextStyle", muted: true);
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        accounts = new StackPanel { Spacing = 12 };
        // RefreshAccounts reads both fields, so both must exist before the first refresh.
        quota = SettingsUi.Label(string.Empty, "HisLabelTextStyle", muted: true);
        AutomationProperties.SetLiveSetting(quota, AutomationLiveSetting.Polite);
        RefreshAccounts();

        addAccount = SettingsUi.Button(
            SettingsUi.Loc("Settings.Account.Add", "Add an account…"),
            SettingsUi.Loc("Settings.Account.AddHelp", "Reopen onboarding to connect a car account."));
        addAccount.Click += (_, _) =>
        {
            if (AddRequested is null)
            {
                status.Text = SettingsUi.Loc(
                    "Settings.Account.SignInUnavailable",
                    "Account sign-in is not available in this build.");
                return;
            }

            AddRequested.Invoke(this, EventArgs.Empty);
        };

        var demo = SettingsUi.Toggle(
            SettingsUi.Loc("Settings.Account.DemoMode", "Demo mode"),
            false,
            SettingsUi.Loc("Settings.Account.DemoModeHelp",
                "Sample car data is not wired in this Windows build, so demo mode stays off. It could never enable a live command."));
        demo.IsEnabled = false;
        var demoRow = SettingsUi.Row(
            SettingsUi.Loc("Settings.Account.DemoMode", "Demo mode"),
            demo,
            SettingsUi.Loc("Settings.Account.DemoModeNote",
                "Development-only sample data. Not available here; no live command is enabled by this switch."));
        var quotaRow = SettingsUi.Row(
            SettingsUi.Loc("Settings.Account.Quota", "Data Portal budget"),
            quota,
            SettingsUi.Loc("Settings.Account.QuotaNote",
                "Read-only: the host owns the daily counter and resets it at the next UTC day."));

        Content = SettingsUi.Stack(accounts, addAccount, status, demoRow, quotaRow, VinSignInRow());
        Content.Loaded += (_, _) => RefreshActionAvailability();
    }

    public event EventHandler<AccountActionArgs>? ActionRequested;

    public event EventHandler? AddRequested;

    /// <summary>The Polestar sign-in accepts a VIN; this raises the exact normalized value the host uses.</summary>
    public event EventHandler<string>? VinSignInRequested;

    public FrameworkElement Content { get; }

    public void Dispose() => context.Changed -= RefreshAccounts;

    private void RefreshAccounts()
    {
        accounts.Children.Clear();
        accountActions.Clear();
        quota.Text = QuotaText();
        if (context.Accounts.Count == 0)
        {
            accounts.Children.Add(SettingsUi.Label(
                SettingsUi.Loc("Settings.Account.NoAccounts",
                    "No account is connected."), "HisLabelTextStyle", muted: true));
            return;
        }

        var selected = context.SelectedScope?.Invoke();
        foreach (var account in context.Accounts)
        {
            var displayName = SettingsUi.AccountDisplayName(
                preferences, account.Provider, account.AccountId);
            var isActive = selected is not null
                && string.Equals(selected.Provider, account.Provider, StringComparison.OrdinalIgnoreCase)
                && string.Equals(selected.AccountId, account.AccountId, StringComparison.OrdinalIgnoreCase);

            var card = new StackPanel { Spacing = 8 };
            var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
            header.Children.Add(SettingsUi.Label(displayName));
            if (isActive)
            {
                header.Children.Add(SettingsUi.Label(
                    SettingsUi.Loc("Settings.Account.Active", "Active"),
                    "HisLabelTextStyle", muted: true));
            }

            card.Children.Add(header);
            card.Children.Add(HealthBanner(account));
            card.Children.Add(ActionRow(account, displayName, isActive));
            if (string.Equals(account.Provider, Hisingen.Persistence.Providers.PolestarProvider.ProviderName,
                    StringComparison.OrdinalIgnoreCase))
            {
                card.Children.Add(PolestarConnectionModeRow());
            }

            accounts.Children.Add(card);
        }

        RefreshActionAvailability();
    }

    /// <summary>
    /// The Polestar sign-in page accepts a VIN, so it is the one account flow with a typed VIN
    /// here. The value is normalized by the same helper the host uses before it reaches sign-in.
    /// </summary>
    private UIElement VinSignInRow()
    {
        var field = SettingsUi.TextBox(
            SettingsUi.Loc("Settings.Account.Vin", "Polestar VIN"), string.Empty, 240);
        field.MaxLength = 17;
        field.PlaceholderText = SettingsUi.Loc(
            "Settings.Account.VinPlaceholder", "17-character VIN");
        var error = SettingsUi.Error(SettingsUi.Loc(
            "Settings.Account.VinInvalid",
            "Enter the 17-character Polestar VIN."));
        var button = SettingsUi.Button(
            SettingsUi.Loc("Settings.Account.VinSignIn", "Sign in with this VIN…"),
            SettingsUi.Loc("Settings.Account.VinSignInHelp",
                "Open the Polestar sign-in for this VIN. The account still comes from the provider sign-in."));
        button.Click += (_, _) =>
        {
            if (AccountSessions.NormalizePolestarVin(field.Text) is not { } vin)
            {
                error.Visibility = Visibility.Visible;
                return;
            }

            error.Visibility = Visibility.Collapsed;
            if (VinSignInRequested is null)
            {
                status.Text = SettingsUi.Loc(
                    "Settings.Account.SignInUnavailable",
                    "Account sign-in is not available in this build.");
                return;
            }

            VinSignInRequested.Invoke(this, vin);
            status.Text = SettingsUi.Loc(
                "Settings.Account.VinSignInStarted",
                "Polestar sign-in opened for this VIN. Finish it in the sign-in window.");
        };
        field.TextChanged += (_, _) => error.Visibility = Visibility.Collapsed;
        vinSignIn = button;

        return SettingsUi.Stack(
            SettingsUi.Label(
                SettingsUi.Loc("Settings.Account.VinHeading", "Polestar VIN sign-in"),
                "HisBodyTextStyle"),
            SettingsUi.Row(
                SettingsUi.Loc("Settings.Account.Vin", "Polestar VIN"), field,
                SettingsUi.Loc("Settings.Account.VinNote",
                    "Only the Polestar sign-in flow accepts a VIN. Volvo discovery still lists the cars on the account.")),
            error,
            button);
    }

    /// <summary>
    /// The persisted Data Portal counter, read without moving or resetting it. Settings is a
    /// read-only view here; only the provider spends or blocks calls.
    /// </summary>
    private string QuotaText()
    {
        var state = preferences.Get(PreferenceKeys.PolestarQuotaBudget);
        if (string.IsNullOrWhiteSpace(state.Day))
        {
            return SettingsUi.Loc(
                "Settings.Account.QuotaNone", "No Data Portal calls are recorded on this PC.");
        }

        var used = state.UsedCalls;
        var remaining = Math.Max(0, PolestarQuotaBudget.DailyCallLimit - used);
        var line = string.Format(
            System.Globalization.CultureInfo.CurrentCulture,
            SettingsUi.Loc(
                "Settings.Account.QuotaLine",
                "{0} of {1} calls used on {2}; {3} left."),
            used,
            PolestarQuotaBudget.DailyCallLimit,
            state.Day,
            remaining);
        if (state.RetryAfterUntil is { } retry && retry > DateTimeOffset.UtcNow)
        {
            line += " · " + string.Format(
                System.Globalization.CultureInfo.CurrentCulture,
                SettingsUi.Loc(
                    "Settings.Account.QuotaRetry",
                    "The provider asked to wait until {0}."),
                retry.ToLocalTime().ToString("g", System.Globalization.CultureInfo.CurrentCulture));
        }

        return line;
    }

    private UIElement PolestarConnectionModeRow()
    {
        // The app constructs one Polestar provider for the whole process, and composition reads
        // the global key. A per-account value here would look saved but never reach the provider.
        var current = preferences.Get(PreferenceKeys.PolestarConnectionMode);
        var mode = SettingsUi.Choice(
            SettingsUi.Loc("Settings.Account.ConnectionMode", "Polestar connection mode"),
            new[]
            {
                (SettingsUi.Loc("Settings.Account.ConnectionConsumer", "Polestar ID (interactive)"),
                    "polestarID"),
                (SettingsUi.Loc("Settings.Account.ConnectionDataPortal", "Data Portal (read-only developer)"),
                    "dataPortal"),
                (SettingsUi.Loc("Settings.Account.ConnectionAugmented", "Augmented (sign-in + Data Portal keys)"),
                    "augmented")
            },
            current);
        var note = SettingsUi.Label(
            SettingsUi.Loc("Settings.Account.ConnectionModeNote",
                "Consumer mode uses sign-in; Data Portal needs developer keys in Edit credentials; augmented uses both. Restart Hisingen after switching."),
            "HisLabelTextStyle", muted: true);
        note.TextWrapping = TextWrapping.Wrap;
        mode.SelectionChanged += (_, _) =>
        {
            if (SettingsUi.Selected<string>(mode) is { } value)
            {
                preferences.Set(PreferenceKeys.PolestarConnectionMode, value);
                status.Text = SettingsUi.Loc("Settings.Account.ConnectionModeSaved",
                    "Connection mode saved. Restart Hisingen to apply it.");
            }
        };
        return SettingsUi.Rows(
            SettingsUi.Row(
                SettingsUi.Loc("Settings.Account.ConnectionMode", "Polestar connection mode"),
                mode,
                SettingsUi.Loc("Settings.Account.ConnectionModeHelp",
                    "Chooses the Polestar data source for this account.")),
            note);
    }

    private UIElement HealthBanner(ConnectedAccount account)
    {
        var health = context.ReadAccountHealth?.Invoke(account.Provider, account.AccountId)
            ?? new AccountHealthSummary(
                SettingsAccountHealthState.Unavailable,
                SettingsUi.Loc("Settings.Account.HealthUnavailableTitle", "Account status unavailable"),
                SettingsUi.Loc("Settings.Account.HealthUnavailableDetail",
                    "The host did not report a state for this account."));

        return new InfoBar
        {
            IsOpen = true,
            IsClosable = false,
            Severity = health.State switch
            {
                SettingsAccountHealthState.Connected => InfoBarSeverity.Success,
                SettingsAccountHealthState.ReadOnly => InfoBarSeverity.Warning,
                SettingsAccountHealthState.SignInRequired => InfoBarSeverity.Warning,
                _ => InfoBarSeverity.Error
            },
            Title = health.Title,
            Message = health.Detail
        };
    }

    private UIElement ActionRow(ConnectedAccount account, string displayName, bool isActive)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };

        var reSignIn = SettingsUi.Button(
            SettingsUi.Loc("Settings.Account.ReSignIn", "Re-sign in"),
            SettingsUi.Loc("Settings.Account.ReSignInHelp",
                "Open the sign-in window for this account without changing its saved cars."));
        AutomationProperties.SetName(reSignIn,
            SettingsUi.Loc("Settings.Account.ReSignIn", "Re-sign in") + ": " + displayName);
        reSignIn.Click += (_, _) => AsyncFaults.FireAndForget("send", () => SendAsync(
            SettingsAccountAction.ReSignIn, account.Provider, account.AccountId));
        accountActions.Add(reSignIn);
        row.Children.Add(reSignIn);

        var credentials = SettingsUi.Button(
            SettingsUi.Loc("Settings.Account.EditCredentials", "Edit credentials…"),
            SettingsUi.Loc("Settings.Account.EditCredentialsHelp",
                "Store this provider's client id and secret for the next launch."));
        AutomationProperties.SetName(credentials,
            SettingsUi.Loc("Settings.Account.EditCredentials", "Edit credentials…") + ": " + displayName);
        credentials.Click += (_, _) => AsyncFaults.FireAndForget(
            "account-edit-credentials", () => EditCredentialsAsync(account, displayName));
        accountActions.Add(credentials);
        row.Children.Add(credentials);

        var test = SettingsUi.Button(
            SettingsUi.Loc("Settings.Account.TestConnection", "Test connection"),
            SettingsUi.Loc("Settings.Account.TestConnectionHelp",
                "Ask the provider for this account's car list. The selected car does not change."));
        AutomationProperties.SetName(test,
            SettingsUi.Loc("Settings.Account.TestConnection", "Test connection") + ": " + displayName);
        test.Click += (_, _) => AsyncFaults.FireAndForget("send", () => SendAsync(
            SettingsAccountAction.TestConnection, account.Provider, account.AccountId));
        accountActions.Add(test);
        row.Children.Add(test);

        if (!isActive && context.Vehicles.Count > 0)
        {
            var setActive = SettingsUi.Button(
                SettingsUi.Loc("Settings.Account.SetActive", "Set active"),
                SettingsUi.Loc("Settings.Account.SetActiveHelp", "Use this account for the selected car."));
            AutomationProperties.SetName(setActive,
                SettingsUi.Loc("Settings.Account.SetActive", "Set active") + ": " + displayName);
            setActive.Click += (_, _) => AsyncFaults.FireAndForget("send", () => SendAsync(
                SettingsAccountAction.SetActive, account.Provider, account.AccountId));
            accountActions.Add(setActive);
            row.Children.Add(setActive);
        }

        var signOut = SettingsUi.Button(
            SettingsUi.Loc("Settings.Account.SignOut", "Sign out…"),
            SettingsUi.Loc("Settings.Account.SignOutHelp",
                "Choose this vehicle or the whole account, and whether to erase saved history."));
        AutomationProperties.SetName(signOut,
            SettingsUi.Loc("Settings.Account.SignOut", "Sign out…") + ": " + displayName);
        signOut.Click += (_, _) => AsyncFaults.FireAndForget(
            "account-sign-out", () => SignOutAsync(account, displayName));
        accountActions.Add(signOut);
        row.Children.Add(signOut);

        return row;
    }

    private async Task EditCredentialsAsync(ConnectedAccount account, string displayName)
    {
        var isVolvo = string.Equals(
            account.Provider, ProviderRegistry.VolvoProviderName, StringComparison.OrdinalIgnoreCase);

        var clientId = new TextBox
        {
            Header = SettingsUi.Loc("Settings.Account.ClientId", "Client ID"),
            PlaceholderText = SettingsUi.Loc("Settings.Account.ClientIdPlaceholder", "Provider client id")
        };
        var clientSecret = new PasswordBox
        {
            Header = SettingsUi.Loc("Settings.Account.ClientSecret", "Client secret"),
            PasswordRevealMode = PasswordRevealMode.Hidden
        };
        var apiKey = new PasswordBox
        {
            Header = SettingsUi.Loc("Settings.Account.ApiKey", "API key"),
            PasswordRevealMode = PasswordRevealMode.Hidden
        };

        var note = SettingsUi.Label(
            isVolvo
                ? SettingsUi.Loc("Settings.Account.CredentialsNoteVolvo",
                    "Volvo Connected Vehicle needs a client id, client secret and API key. Values are stored with Windows DPAPI for this user and apply at the next launch.")
                : SettingsUi.Loc("Settings.Account.CredentialsNotePolestar",
                    "Polestar ID sign-in uses the interactive window. These developer keys are optional and only enable the Developer Portal data feed. They are stored with Windows DPAPI for this user and apply at the next launch."),
            "HisLabelTextStyle", muted: true);
        note.TextWrapping = TextWrapping.Wrap;

        var panel = SettingsUi.Stack(note, clientId, clientSecret);
        if (isVolvo)
        {
            panel.Children.Add(apiKey);
        }

        var dialog = new ContentDialog
        {
            XamlRoot = status.XamlRoot,
            PrimaryButtonStyle = (Style)Application.Current.Resources["HisPrimaryButtonStyle"],
            CloseButtonStyle = (Style)Application.Current.Resources["HisOutlinedButtonStyle"],
            Title = SettingsUi.Loc("Settings.Account.EditCredentials", "Edit credentials…")
                + " · " + displayName,
            Content = panel,
            PrimaryButtonText = SettingsUi.Loc("Settings.Account.SaveCredentials", "Save credentials"),
            CloseButtonText = SettingsUi.Loc("Settings.Common.Cancel", "Cancel"),
            DefaultButton = ContentDialogButton.Primary,
            IsPrimaryButtonEnabled = false
        };
        DialogTheme.Apply(dialog);

        void Validate()
        {
            dialog.IsPrimaryButtonEnabled =
                !string.IsNullOrWhiteSpace(clientId.Text)
                && !string.IsNullOrWhiteSpace(clientSecret.Password)
                && (!isVolvo || !string.IsNullOrWhiteSpace(apiKey.Password));
        }

        clientId.TextChanged += (_, _) => Validate();
        clientSecret.PasswordChanged += (_, _) => Validate();
        apiKey.PasswordChanged += (_, _) => Validate();

        ContentDialogResult answer;
        try
        {
            answer = await dialog.ShowAsync();
        }
        catch (Exception)
        {
            // No dialog means no credential change.
            return;
        }

        if (answer != ContentDialogResult.Primary)
        {
            return;
        }

        var id = clientId.Text;
        var secret = clientSecret.Password;
        var key = apiKey.Password;
        clientSecret.Password = string.Empty;
        apiKey.Password = string.Empty;
        clientId.Text = string.Empty;
        await SendAsync(
            SettingsAccountAction.EditCredentials, account.Provider, account.AccountId,
            clientId: id, clientSecret: secret, apiKey: key);
    }

    private async Task SignOutAsync(ConnectedAccount account, string displayName)
    {
        var eraseHistory = SettingsParityPreferences.ReadEraseHistoryOnSignOut(preferences);
        var vehicles = context.Vehicles
            .Where(vehicle => string.Equals(vehicle.Provider, account.Provider, StringComparison.OrdinalIgnoreCase)
                && string.Equals(vehicle.AccountId, account.AccountId, StringComparison.OrdinalIgnoreCase))
            .ToArray();

        if (vehicles.Length > 1)
        {
            var selected = context.SelectedScope?.Invoke();
            var target = vehicles.FirstOrDefault(vehicle => vehicle.Scope == selected);
            if (target.Scope is null)
            {
                target = vehicles[0];
            }
            var dialog = new ContentDialog
            {
                XamlRoot = status.XamlRoot,
                PrimaryButtonStyle = (Style)Application.Current.Resources["HisPrimaryButtonStyle"],
                CloseButtonStyle = (Style)Application.Current.Resources["HisOutlinedButtonStyle"],
                Title = SettingsUi.Loc("Settings.Account.SignOutTitle", "Sign out?")
                    + " · " + displayName,
                Content = SettingsUi.Label(
                    (eraseHistory
                        ? SettingsUi.Loc("Settings.Account.VehicleSignOutAndErase",
                            "This removes this vehicle from Hisingen and erases its saved history. Your account stays signed in for your other vehicles. Erasure cannot be undone.")
                        : SettingsUi.Loc("Settings.Account.VehicleSignOut",
                            "This removes this vehicle from Hisingen. Your account stays signed in for your other vehicles, and local history is kept."))
                    + Environment.NewLine
                    + SettingsUi.Loc("Settings.Account.SignOutVehicleName", "Vehicle")
                    + ": " + SignOutVehicleName(target)),
                PrimaryButtonText = SettingsUi.Loc("Settings.Account.SignOutThisVehicle",
                    "Sign out this vehicle"),
                SecondaryButtonText = SettingsUi.Loc("Settings.Account.SignOutEntireAccount",
                    "Entire account…"),
                CloseButtonText = SettingsUi.Loc("Settings.Common.Cancel", "Cancel"),
                DefaultButton = ContentDialogButton.Close
            };
            DialogTheme.Apply(dialog);

            ContentDialogResult answer;
            try
            {
                answer = await dialog.ShowAsync();
            }
            catch (Exception)
            {
                return;
            }

            if (answer == ContentDialogResult.Primary)
            {
                await SendAsync(
                    SettingsAccountAction.SignOut, account.Provider, account.AccountId,
                    scope: SettingsSignOutScope.Vehicle, eraseHistory: eraseHistory, vin: target.Vin);
                return;
            }

            if (answer != ContentDialogResult.Secondary)
            {
                return;
            }
        }

        if (await ConfirmSignOutAsync(eraseHistory, displayName) is { } scope)
        {
            await SendAsync(SettingsAccountAction.SignOut, account.Provider,
                account.AccountId, scope: scope, eraseHistory: eraseHistory);
        }
    }

    private async Task SendAsync(
        SettingsAccountAction action,
        string provider,
        string account,
        SettingsSignOutScope scope = SettingsSignOutScope.Account,
        bool eraseHistory = false,
        string clientId = "",
        string clientSecret = "",
        string apiKey = "",
        string vin = "")
    {
        if (pending)
        {
            status.Text = SettingsUi.Loc(
                "Settings.Account.Pending",
                "An account action is already pending. Check its status before trying again.");
            return;
        }

        if (ActionRequested is null)
        {
            status.Text = SettingsUi.Loc("Settings.Account.Unavailable",
                "Account actions are not available in this build.");
            return;
        }

        SetPending(SettingsUi.Loc(
            "Settings.Account.Updating", "Updating this account…"));
        var completion = new TaskCompletionSource<SettingsActionResult>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            ActionRequested.Invoke(this, new AccountActionArgs
            {
                Action = action,
                Provider = provider,
                AccountId = account,
                Vin = vin,
                ClientId = clientId,
                ClientSecret = clientSecret,
                ApiKey = apiKey,
                Scope = scope,
                EraseLocalHistory = eraseHistory,
                Completion = completion
            });

            var result = await SettingsUi.AwaitResult(
                completion, message => status.Text = message);
            status.Text = result.Message;
            if (result.Succeeded)
            {
                context.Refresh();
            }
        }
        catch (Exception)
        {
            status.Text = SettingsUi.Loc(
                "Settings.Account.Failed",
                "The account action could not be completed. Check its status before trying again.");
        }
        finally
        {
            pending = false;
            RefreshActionAvailability();
        }
    }

    private void SetPending(string message)
    {
        pending = true;
        status.Text = message;
        RefreshActionAvailability();
    }

    internal void RefreshActionAvailability()
    {
        var actionsAvailable = ActionRequested is not null;
        foreach (var button in accountActions)
        {
            button.IsEnabled = actionsAvailable && !pending;
        }

        if (addAccount is not null)
        {
            addAccount.IsEnabled = AddRequested is not null && !pending;
        }

        if (vinSignIn is not null)
        {
            vinSignIn.IsEnabled = VinSignInRequested is not null && !pending;
        }

        if (pending)
        {
            return;
        }

        if (!actionsAvailable)
        {
            status.Text = SettingsUi.Loc(
                "Settings.Account.ActionsUnavailable",
                "Account actions are not available in this build.");
        }
        else if (AddRequested is null)
        {
            status.Text = SettingsUi.Loc(
                "Settings.Account.SignInUnavailable",
                "Account sign-in is not available in this build.");
        }
        else if (!pending
            && (status.Text == SettingsUi.Loc(
                    "Settings.Account.ActionsUnavailable",
                    "Account actions are not available in this build.")
                || status.Text == SettingsUi.Loc(
                    "Settings.Account.SignInUnavailable",
                    "Account sign-in is not available in this build.")))
        {
            // The first refresh runs before the page subscribes; clear that provisional notice
            // once the handlers exist instead of leaving a false unavailable banner.
            status.Text = string.Empty;
        }
    }

    /// <summary>
    /// The vehicle named in the sign-out dialog. Redaction hides the VIN everywhere else in
    /// Settings, so the dialog shows the nickname or label alone, never a bare VIN, when it is on.
    /// </summary>
    private string SignOutVehicleName(FleetVehicle vehicle)
    {
        var name = string.IsNullOrWhiteSpace(vehicle.Label) ? null : vehicle.Label.Trim();
        if (!preferences.Get(PreferenceKeys.PrivacyRedactionEnabled))
        {
            return name ?? vehicle.Vin;
        }

        var redacted = name is null
            ? string.Empty
            : DiagnosticRedactor.RedactVins(
                name.Replace(vehicle.Vin, string.Empty, StringComparison.OrdinalIgnoreCase)).Trim();
        return string.IsNullOrWhiteSpace(redacted)
            ? SettingsUi.Loc("HomeChargerVehicleLabel.Text", "Vehicle")
            : redacted;
    }

    private async Task<SettingsSignOutScope?> ConfirmSignOutAsync(
        bool eraseHistory,
        string displayName)
    {
        try
        {
            var dialog = new ContentDialog
            {
                XamlRoot = status.XamlRoot,
                PrimaryButtonStyle = (Style)Application.Current.Resources["HisPrimaryButtonStyle"],
                CloseButtonStyle = (Style)Application.Current.Resources["HisOutlinedButtonStyle"],
                Title = SettingsUi.Loc("Settings.Account.SignOutTitle", "Sign out?")
                    + " · " + displayName,
                Content = SettingsUi.Label(
                    displayName + Environment.NewLine
                    + (eraseHistory
                        ? SettingsUi.Loc("Settings.Account.SignOutAndErase",
                            "Sign out and erase saved history for every vehicle on this account? Erasure cannot be undone.")
                        : SettingsUi.Loc("Settings.Account.AccountSignOutBody",
                            "Signing out removes the stored grants for every vehicle on this account."))),
                PrimaryButtonText = SettingsUi.Loc("Settings.Account.SignOutConfirm", "Sign out"),
                CloseButtonText = SettingsUi.Loc("Settings.Common.Cancel", "Cancel"),
                DefaultButton = ContentDialogButton.Close
            };
            DialogTheme.Apply(dialog);
            var answer = await dialog.ShowAsync();
            return answer switch
            {
                ContentDialogResult.Primary => SettingsSignOutScope.Account,
                _ => null
            };
        }
        catch (Exception)
        {
            // No answer means no sign-out: a dialog that cannot open never grants consent.
            return null;
        }
    }
}
