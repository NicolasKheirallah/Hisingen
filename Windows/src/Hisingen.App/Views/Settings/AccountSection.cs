using Hisingen.Persistence.Auth;
using Hisingen.Persistence.Preferences;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;

namespace Hisingen.App.Views.Settings;

internal sealed class AccountSection : IDisposable
{
    private readonly SettingsServiceContext context;
    private readonly PreferencesStore preferences;
    private readonly TextBlock status;
    private readonly StackPanel accounts;
    private readonly List<Button> accountActions = [];
    private Button? addAccount;
    private bool pending;

    public AccountSection(SettingsServiceContext context, PreferencesStore preferences)
    {
        this.context = context;
        this.preferences = preferences;
        context.Changed += RefreshAccounts;

        status = SettingsUi.Label(string.Empty, "HisBodyTextStyle", muted: true);
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        accounts = new StackPanel { Spacing = 8 };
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

        Content = SettingsUi.Stack(accounts, addAccount, status);
        Content.Loaded += (_, _) => RefreshActionAvailability();
    }

    public event EventHandler<AccountActionArgs>? ActionRequested;

    public event EventHandler? AddRequested;

    public FrameworkElement Content { get; }

    public void Dispose() => context.Changed -= RefreshAccounts;

    private void RefreshAccounts()
    {
        accounts.Children.Clear();
        accountActions.Clear();
        if (context.Accounts.Count == 0)
        {
            accounts.Children.Add(SettingsUi.Label(
                SettingsUi.Loc("Settings.Account.NoAccounts",
                    "No account is connected."), "HisLabelTextStyle", muted: true));
            return;
        }

        foreach (var account in context.Accounts)
        {
            var row = new Grid { ColumnSpacing = 12 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var displayName = SettingsUi.AccountDisplayName(
                preferences, account.Provider, account.AccountId);
            var label = SettingsUi.Label(displayName);
            AutomationProperties.SetName(label, displayName);
            Grid.SetColumn(label, 0);
            row.Children.Add(label);

            var active = SettingsUi.Button(
                SettingsUi.Loc("Settings.Account.SetActive", "Set active"),
                SettingsUi.Loc("Settings.Account.SetActiveHelp", "Use this account for the selected car."));
            AutomationProperties.SetName(
                active,
                SettingsUi.Loc("Settings.Account.SetActive", "Set active") + ": " + displayName);
            active.Click += (_, _) => _ = SendAsync(
                SettingsAccountAction.SetActive, account.Provider, account.AccountId);
            accountActions.Add(active);
            Grid.SetColumn(active, 1);
            row.Children.Add(active);

            var signOut = SettingsUi.Button(
                SettingsUi.Loc("Settings.Account.SignOut", "Sign out…"),
                SettingsUi.Loc("Settings.Account.SignOutHelp", "Choose a vehicle or the whole account."));
            AutomationProperties.SetName(
                signOut,
                SettingsUi.Loc("Settings.Account.SignOut", "Sign out…") + ": " + displayName);
            signOut.Click += async (_, _) =>
            {
                var eraseHistory = preferences.Get(SettingsPreferences.EraseOnSignOut);
                var scope = await ConfirmSignOutAsync(eraseHistory, displayName);
                if (scope is { } selected)
                {
                    await SendAsync(SettingsAccountAction.SignOut, account.Provider,
                        account.AccountId, scope: selected, eraseHistory: eraseHistory);
                }
            };
            accountActions.Add(signOut);
            Grid.SetColumn(signOut, 2);
            row.Children.Add(signOut);
            accounts.Children.Add(row);
        }

        RefreshActionAvailability();
    }

    private async Task SendAsync(
        SettingsAccountAction action,
        string provider,
        string account,
        SettingsSignOutScope scope = SettingsSignOutScope.Account,
        bool eraseHistory = false)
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

    private void RefreshActionAvailability()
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
