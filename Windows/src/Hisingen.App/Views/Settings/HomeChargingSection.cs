using System.Text.Json;
using Hisingen.Domain;
using Hisingen.Persistence.Energy;
using Hisingen.Persistence.Preferences;
using Hisingen.Persistence.Security;
using Hisingen.Persistence.Storage;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;

using Hisingen.App.Platform;
namespace Hisingen.App.Views.Settings;

/// <summary>
/// Home Assistant setup. The address is the only part kept in preferences; the token is read
/// from a masked box, passed to the host in a transient event argument and cleared immediately.
/// Discovery, pairing, reconnect and erase all go through host events. Without a host answer the
/// panel says so, and without a configured session it never shows charger readings.
/// </summary>
internal sealed class HomeChargingSection
{
    private readonly PreferencesStore preferences;
    private readonly SettingsServiceContext context;
    private readonly TextBox address;
    private readonly PasswordBox token;
    private readonly TextBlock error;
    private readonly TextBlock status;
    private readonly TextBlock availability;
    private readonly ComboBox chargers;
    private readonly StackPanel mapping;
    private readonly Button reconnect;
    private readonly Button discover;
    private readonly Button pair;
    private readonly Button erase;
    private readonly List<Button> actions = [];
    private bool actionPending;
    // Unsaved account/username text per direct source, so switching vendor never carries
    // one vendor's typed account id into another vendor's save.
    private readonly Dictionary<string, (string Account, string Username)> directDrafts = new(StringComparer.Ordinal);
    private string? directDraftSource;

    private readonly List<(string Label, Func<HomeChargerEntityMap, string?> Get,
        Action<HomeChargerEntityMap, string?> Set)> fields = EntityFields();
    private readonly Dictionary<string, ComboBox> entityChoices = new(StringComparer.Ordinal);
    private HomeChargerEntityMap editing = new();
    private readonly ComboBox directSource;
    private readonly TextBox directAccount;
    private readonly TextBox directUsername;
    private readonly PasswordBox directSecret;
    private readonly StackPanel directForm;
    private readonly TextBlock directStatus;
    private readonly TextBlock directAvailability;
    private readonly Button directConnect;
    private readonly Button directDisconnect;

    public HomeChargingSection(PreferencesStore preferences, SettingsServiceContext context)
    {
        this.preferences = preferences;
        this.context = context;

        address = SettingsUi.TextBox(
            SettingsUi.Loc("Settings.HomeCharging.Address", "Home Assistant address"),
            preferences.Get(SettingsPreferences.HomeAssistantAddress), 260);
        token = SettingsUi.Password(
            SettingsUi.Loc("Settings.HomeCharging.Token", "Long-lived access token"));
        error = SettingsUi.Error(
            SettingsUi.Loc("Settings.HomeCharging.AddressError",
                "Enter an http or https address with no credentials in the URL."));
        status = SettingsUi.Label(string.Empty, "HisBodyTextStyle", muted: true);
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        availability = SettingsUi.Label(string.Empty, "HisLabelTextStyle", muted: true);
        AutomationProperties.SetLiveSetting(availability, AutomationLiveSetting.Polite);
        chargers = new ComboBox { MinWidth = 220 };
        AutomationProperties.SetName(chargers,
            SettingsUi.Loc("Settings.HomeCharging.Charger", "Discovered charger"));
        mapping = new StackPanel { Spacing = 8 };

        var savedSource = preferences.Get(SettingsParityPreferences.DirectChargerSource);
        directSource = SettingsUi.Choice(
            SettingsUi.Loc("Settings.HomeCharging.DirectSource", "Charger account"),
            new[]
            {
                ("Easee", "easee"), ("Zaptec", "zaptec"), ("NexBlue", "nexblue")
            },
            savedSource is "zaptec" or "nexblue" ? savedSource : "easee");
        directSource.SelectionChanged += (_, _) => RebuildDirectForm();
        directAccount = SettingsUi.TextBox(
            SettingsUi.Loc("Settings.HomeCharging.DirectAccountId", "Account id"), string.Empty, 220);
        directUsername = SettingsUi.TextBox(
            SettingsUi.Loc("Settings.HomeCharging.DirectUsername", "Username"), string.Empty, 220);
        directSecret = SettingsUi.Password(
            SettingsUi.Loc("Settings.HomeCharging.DirectPassword", "Password"));
        directForm = new StackPanel { Spacing = 8 };
        directStatus = SettingsUi.Label(string.Empty, "HisBodyTextStyle", muted: true);
        AutomationProperties.SetLiveSetting(directStatus, AutomationLiveSetting.Polite);
        directAvailability = SettingsUi.Label(string.Empty, "HisLabelTextStyle", muted: true);
        AutomationProperties.SetLiveSetting(directAvailability, AutomationLiveSetting.Polite);

        directConnect = SettingsUi.Button(
            SettingsUi.Loc("Settings.HomeCharging.DirectConnect", "Save charger account"),
            SettingsUi.Loc("Settings.HomeCharging.DirectConnectHelp",
                "Store this account in protected storage. The password or token is never written to preferences."));
        directConnect.Click += (_, _) => SaveDirectAccount();
        directDisconnect = SettingsUi.Button(
            SettingsUi.Loc("Settings.HomeCharging.DirectDisconnect", "Remove charger account…"),
            SettingsUi.Loc("Settings.HomeCharging.DirectDisconnectHelp",
                "Remove this account id and its protected credential."));
        directDisconnect.Click += async (_, _) =>
        {
            if (await ConfirmDirectDisconnectAsync())
            {
                DisconnectDirectAccount();
            }
        };

        var connect = SettingsUi.Button(
            SettingsUi.Loc("Settings.HomeCharging.Connect", "Connect…"),
            SettingsUi.Loc("Settings.HomeCharging.ConnectHelp", "Validate the address and token, then discover chargers."));
        connect.Click += (_, _) => AsyncFaults.FireAndForget("send-connect", () => SendConnectAsync(forceStoredToken: false));

        reconnect = SettingsUi.Button(
            SettingsUi.Loc("Settings.HomeCharging.Reconnect", "Reconnect with saved token…"),
            SettingsUi.Loc("Settings.HomeCharging.ReconnectHelp", "Use the token already in protected storage."));
        reconnect.Click += (_, _) => AsyncFaults.FireAndForget("send-connect", () => SendConnectAsync(forceStoredToken: true));

        discover = SettingsUi.Button(
            SettingsUi.Loc("Settings.HomeCharging.Discover", "Refresh discovery…"),
            SettingsUi.Loc("Settings.HomeCharging.DiscoverHelp", "Ask the configured session for its charger list."));
        discover.Click += (_, _) => AsyncFaults.FireAndForget("send-home", () => SendHomeAsync(SettingsHomeAssistantAction.RefreshDiscovery));

        pair = SettingsUi.Button(
            SettingsUi.Loc("Settings.HomeCharging.Pair", "Pair charger…"),
            SettingsUi.Loc("Settings.HomeCharging.PairHelp", "Save the selected entity mapping for this charger."));
        pair.Click += (_, _) => AsyncFaults.FireAndForget("send-pair", Pair);

        erase = SettingsUi.Button(
            SettingsUi.Loc("Settings.HomeCharging.Erase", "Erase connection…"),
            SettingsUi.Loc("Settings.HomeCharging.EraseHelp", "Remove the stored token and paired session."));
        erase.Click += (_, _) => AsyncFaults.FireAndForget("send-erase", async () =>
        {
            if (await ConfirmEraseAsync())
            {
                await SendHomeAsync(SettingsHomeAssistantAction.Erase);
            }
        });

        actions.AddRange(new[] { connect, reconnect, discover, pair, erase });
        var actionPanel = new NowWrapPanel();
        foreach (var button in actions)
        {
            actionPanel.Children.Add(button);
        }

        Refresh();
        Content = SettingsUi.Rows(
            SettingsUi.Row(
                SettingsUi.Loc("Settings.HomeCharging.Address", "Home Assistant address"), address,
                SettingsUi.Loc("Settings.HomeCharging.AddressNote",
                    "Only the address is saved. The token stays in protected storage.")),
            SettingsUi.Row(
                SettingsUi.Loc("Settings.HomeCharging.Token", "Long-lived access token"), token,
                SettingsUi.Loc("Settings.HomeCharging.TokenNote",
                    "Masked, never written to preferences, logs or diagnostics.")),
            error,
            actionPanel,
            availability,
            SettingsUi.Row(
                SettingsUi.Loc("Settings.HomeCharging.Charger", "Discovered charger"), chargers,
                SettingsUi.Loc("Settings.HomeCharging.ChargerNote",
                    "Populated only after a successful discovery.")),
            SettingsUi.Label(
                SettingsUi.Loc("Settings.HomeCharging.Entities", "Entity mapping"), "HisBodyTextStyle"),
            mapping,
            status,
            SettingsUi.Label(
                SettingsUi.Loc("Settings.HomeCharging.DirectHeading", "Direct charger accounts"),
                "HisBodyTextStyle"),
            SettingsUi.Label(
                SettingsUi.Loc("Settings.HomeCharging.DirectNote",
                    "Easee, Zaptec and NexBlue accounts are signed in here. The account id is saved; the password or refresh token goes to protected storage and is erased from the field after saving. Restart Hisingen to apply a new account."),
                "HisLabelTextStyle", muted: true),
            SettingsUi.Row(
                SettingsUi.Loc("Settings.HomeCharging.DirectSource", "Charger account"),
                directSource),
            directForm,
            new NowWrapPanel { Children = { directConnect, directDisconnect } },
            directAvailability,
            directStatus);
        RebuildDirectForm();
        if (Content is FrameworkElement root)
        {
            root.Loaded += (_, _) =>
            {
                RefreshActionAvailability();
                RefreshDirectAvailability();
            };
        }
    }

    public event EventHandler<HomeAssistantRequestArgs>? Requested;

    public event EventHandler<HomeAssistantPairArgs>? PairRequested;

    /// <summary>Raised after a direct charger account changes so the host can re-read settings.</summary>
    public event Action? Saved;

    public UIElement Content { get; }

    /// <summary>Re-reads discovery and the mapping after a host action completes.</summary>
    public void Refresh()
    {
        chargers.SelectionChanged -= OnChargerChanged;
        chargers.Items.Clear();
        var host = context.HomeAssistant;
        if (host is null || !host.IsConfigured)
        {
            chargers.Items.Add(new ComboBoxItem
            {
                Content = SettingsUi.Loc("Settings.HomeCharging.NotConfigured",
                    "No configured Home Assistant session"),
                Tag = string.Empty
            });
            chargers.SelectedIndex = 0;
            chargers.IsEnabled = false;
        }
        else
        {
            foreach (var charger in host.DiscoveredChargers)
            {
                chargers.Items.Add(new ComboBoxItem { Content = charger.Name, Tag = charger.Id });
            }

            chargers.SelectedIndex = chargers.Items.Count == 0 ? -1 : 0;
            chargers.IsEnabled = chargers.Items.Count > 0;
        }

        chargers.SelectionChanged += OnChargerChanged;
        OnChargerChanged(null, null!);
    }

    private void OnChargerChanged(object? sender, SelectionChangedEventArgs args)
    {
        if (SettingsUi.Selected<string>(chargers) is not { Length: > 0 } id
            || context.HomeAssistant?.DiscoveredChargers.FirstOrDefault(charger => charger.Id == id)
                is not { } charger)
        {
            editing = new HomeChargerEntityMap();
        }
        else
        {
            editing = charger.Entities with { };
        }

        mapping.Children.Clear();
        entityChoices.Clear();
        var entities = context.HomeAssistant?.LastDiscovery?.Entities ?? [];
        foreach (var field in fields)
        {
            var choices = new List<(string Label, string Value)>
            {
                (SettingsUi.Loc("Settings.HomeCharging.NotMapped", "Not mapped"), string.Empty)
            };
            choices.AddRange(entities.Select(entity => (entity.Name, entity.Id)));
            var combo = SettingsUi.Choice(field.Label, choices, field.Get(editing) ?? string.Empty);
            entityChoices[field.Label] = combo;
            combo.SelectionChanged += (_, _) =>
            {
                var value = SettingsUi.Selected<string>(combo) ?? string.Empty;
                field.Set(editing, value);
                RefreshActionAvailability();
            };
            mapping.Children.Add(SettingsUi.Row(field.Label, combo));
        }

        RefreshActionAvailability();
    }

    private void RefreshActionAvailability()
    {
        var configured = context.HomeAssistant?.IsConfigured == true;
        var hasCharger = SettingsUi.Selected<string>(chargers) is { Length: > 0 };
        var mappingUsable = editing.IsUsable;
        actions[0].IsEnabled = Requested is not null && !actionPending;
        reconnect.IsEnabled = Requested is not null && !actionPending && configured;
        discover.IsEnabled = Requested is not null && !actionPending && configured;
        pair.IsEnabled = FunctionalUxPresentation.CanPairHomeCharger(
            handlerAvailable: PairRequested is not null,
            hasCharger,
            mappingUsable,
            actionPending)
            && configured;
        erase.IsEnabled = Requested is not null && !actionPending && configured;
        availability.Text = actionPending
            ? SettingsUi.Loc(
                "Settings.HomeCharging.Pending",
                "Home Assistant action in progress…")
            : Requested is null || PairRequested is null
                ? SettingsUi.Loc(
                    "Settings.HomeCharging.Unavailable",
                    "Home Assistant actions are not available in this build.")
            : !configured
            ? SettingsUi.Loc(
                "Settings.HomeCharging.ActionsUnavailable",
                "Connect Home Assistant before reconnecting, discovering or pairing a charger.")
            : !hasCharger
                ? SettingsUi.Loc(
                    "Settings.HomeCharging.NoChargers",
                    "The configured connection has not discovered a charger.")
                : !mappingUsable
                    ? string.Format(
                        System.Globalization.CultureInfo.CurrentCulture,
                        SettingsUi.Loc(
                            "Settings.HomeCharging.MappingRequired",
                            "Map {0} before pairing."),
                        string.Join(", ", MissingFieldNames(editing)))
                : SettingsUi.Loc(
                    "Settings.HomeCharging.ChargerReady",
                    "The selected charger can be paired with the entity mapping below.");
    }

    private void RebuildDirectForm()
    {
        directForm.Children.Clear();
        var source = SettingsUi.Selected<string>(directSource) ?? "easee";
        if (!string.Equals(directDraftSource, source, StringComparison.Ordinal))
        {
            if (directDraftSource is not null)
            {
                directDrafts[directDraftSource] = (directAccount.Text, directUsername.Text);
            }

            if (directDrafts.TryGetValue(source, out var draft))
            {
                directAccount.Text = draft.Account;
                directUsername.Text = draft.Username;
            }
            else
            {
                directAccount.Text = preferences.Get(SettingsParityPreferences.DirectChargerAccount(source));
                directUsername.Text = string.Empty;
            }

            directDraftSource = source;
        }

        directForm.Children.Add(SettingsUi.Row(
            SettingsUi.Loc("Settings.HomeCharging.DirectAccountId", "Account id"),
            directAccount,
            SettingsUi.Loc("Settings.HomeCharging.DirectAccountIdNote",
                "The vendor account id or email this credential belongs to.")));
        if (source != "nexblue")
        {
            directUsername.Header = SettingsUi.Loc(
                "Settings.HomeCharging.DirectUsername", "Username");
            directForm.Children.Add(SettingsUi.Row(
                SettingsUi.Loc("Settings.HomeCharging.DirectUsername", "Username"),
                directUsername,
                SettingsUi.Loc("Settings.HomeCharging.DirectUsernameNote",
                    "The sign-in name Easee or Zaptec uses. Defaults to the account id when left empty.")));
            directSecret.Header = SettingsUi.Loc(
                "Settings.HomeCharging.DirectPassword", "Password");
        }
        else
        {
            directSecret.Header = SettingsUi.Loc(
                "Settings.HomeCharging.DirectToken", "Refresh token");
        }

        directForm.Children.Add(SettingsUi.Row(
            directSecret.Header?.ToString() ?? SettingsUi.Loc(
                "Settings.HomeCharging.DirectPassword", "Password"),
            directSecret,
            SettingsUi.Loc("Settings.HomeCharging.DirectSecretNote",
                "Masked and transient. It is written to protected storage only when you save.")));
        RefreshDirectAvailability();
    }

    private void RefreshDirectAvailability()
    {
        var source = SettingsUi.Selected<string>(directSource) ?? "easee";
        var account = SettingsParityPreferences.DirectChargerAccount(source);
        var saved = preferences.Get(account);
        var hasCredential = false;
        try
        {
            hasCredential = CredentialStore() is { } store
                && (store.Read(new CredentialScope(source, saved, CredentialGrant.Password)) is { Length: > 0 }
                    || store.Read(new CredentialScope(source, saved, CredentialGrant.ApiKey)) is { Length: > 0 });
        }
        catch (Exception)
        {
            hasCredential = false;
        }

        directConnect.IsEnabled = CredentialStore() is not null;
        directDisconnect.IsEnabled = saved.Length > 0 || hasCredential;
        directAvailability.Text = CredentialStore() is null
            ? SettingsUi.Loc("Settings.HomeCharging.DirectUnavailable",
                "Protected credential storage is not available in this build.")
            : saved.Length == 0
                ? SettingsUi.Loc("Settings.HomeCharging.DirectNotConfigured",
                    "No direct charger account is saved for this vendor.")
                : hasCredential
                    ? string.Format(
                        System.Globalization.CultureInfo.CurrentCulture,
                        SettingsUi.Loc("Settings.HomeCharging.DirectConfigured",
                            "A credential is stored for {0}."), saved)
                    : SettingsUi.Loc("Settings.HomeCharging.DirectCredentialMissing",
                        "The account id is saved but its protected credential is missing. Save it again.");
    }

    private void SaveDirectAccount()
    {
        var source = SettingsUi.Selected<string>(directSource) ?? "easee";
        var account = directAccount.Text.Trim();
        var username = directUsername.Text.Trim();
        var secret = directSecret.Password;
        if (account.Length == 0)
        {
            directStatus.Text = SettingsUi.Loc(
                "Settings.HomeCharging.DirectAccountRequired", "Enter the account id first.");
            return;
        }

        if ((source is "easee" or "zaptec") && username.Length == 0)
        {
            username = account;
        }

        if ((source is "easee" or "zaptec") && secret.Length == 0)
        {
            directStatus.Text = SettingsUi.Loc(
                "Settings.HomeCharging.DirectCredentialsRequired",
                "Enter the password for Easee or Zaptec.");
            return;
        }

        if (source == "nexblue" && secret.Length == 0)
        {
            directStatus.Text = SettingsUi.Loc(
                "Settings.HomeCharging.DirectTokenRequired", "Enter the NexBlue refresh token.");
            return;
        }

        var store = CredentialStore();
        if (store is null)
        {
            directStatus.Text = SettingsUi.Loc(
                "Settings.HomeCharging.DirectUnavailable",
                "Protected credential storage is not available in this build.");
            return;
        }

        try
        {
            if (source == "nexblue")
            {
                store.Write(new CredentialScope("nexblue", account, CredentialGrant.ApiKey), secret);
            }
            else
            {
                store.Write(
                    new CredentialScope(source, account, CredentialGrant.Password),
                    JsonSerializer.Serialize(new { Username = username, Password = secret }));
            }

            preferences.Set(SettingsParityPreferences.DirectChargerAccount(source), account);
            preferences.Set(SettingsParityPreferences.DirectChargerSource, source);
            directSecret.Password = string.Empty;
            directStatus.Text = SettingsUi.Loc(
                "Settings.HomeCharging.DirectSaved",
                "Charger account saved to protected storage. Restart Hisingen to connect it.");
            Saved?.Invoke();
        }
        catch (Exception)
        {
            directStatus.Text = SettingsUi.Loc(
                "Settings.HomeCharging.DirectSaveFailed",
                "The charger account could not be saved. Nothing changed.");
        }
        finally
        {
            directSecret.Password = string.Empty;
            RefreshDirectAvailability();
        }
    }

    private void DisconnectDirectAccount()
    {
        var source = SettingsUi.Selected<string>(directSource) ?? "easee";
        var account = preferences.Get(SettingsParityPreferences.DirectChargerAccount(source));
        if (account.Length == 0)
        {
            directStatus.Text = SettingsUi.Loc(
                "Settings.HomeCharging.DirectNotConfigured",
                "No direct charger account is saved for this vendor.");
            return;
        }

        try
        {
            if (CredentialStore() is { } store)
            {
                store.Delete(new CredentialScope(source, account, CredentialGrant.Password));
                store.Delete(new CredentialScope(source, account, CredentialGrant.ApiKey));
            }

            preferences.Set(SettingsParityPreferences.DirectChargerAccount(source), string.Empty);
            if (string.Equals(
                    preferences.Get(SettingsParityPreferences.DirectChargerSource),
                    source, StringComparison.Ordinal))
            {
                preferences.Set(SettingsParityPreferences.DirectChargerSource, string.Empty);
            }

            directStatus.Text = SettingsUi.Loc(
                "Settings.HomeCharging.DirectRemoved", "The charger account was removed.");
            Saved?.Invoke();
        }
        catch (Exception)
        {
            directStatus.Text = SettingsUi.Loc(
                "Settings.HomeCharging.DirectRemoveFailed",
                "The charger account could not be removed. Nothing changed.");
        }
        finally
        {
            directSecret.Password = string.Empty;
            RefreshDirectAvailability();
        }
    }

    private DpapiCredentialStore? CredentialStore()
    {
        try
        {
            var directory = AppDataDirectory.Combine("Credentials");
            Directory.CreateDirectory(directory);
            return new DpapiCredentialStore(directory,
                report: exception => StartupLog.Write("credential-store", exception));
        }
        catch (Exception)
        {
            return null;
        }
    }

    private async Task<bool> ConfirmDirectDisconnectAsync()
    {
        try
        {
            var dialog = new ContentDialog
            {
                XamlRoot = directStatus.XamlRoot,
                PrimaryButtonStyle = (Style)Application.Current.Resources["HisPrimaryButtonStyle"],
                CloseButtonStyle = (Style)Application.Current.Resources["HisOutlinedButtonStyle"],
                Title = SettingsUi.Loc(
                    "Settings.HomeCharging.DirectDisconnectTitle", "Remove charger account?"),
                Content = SettingsUi.Label(SettingsUi.Loc(
                    "Settings.HomeCharging.DirectDisconnectBody",
                    "This removes the saved account id and its protected credential. Vehicle history stays.")),
                PrimaryButtonText = SettingsUi.Loc(
                    "Settings.HomeCharging.DirectDisconnect", "Remove charger account"),
                CloseButtonText = SettingsUi.Loc("Settings.Common.Cancel", "Cancel"),
                DefaultButton = ContentDialogButton.Close
            };
            DialogTheme.Apply(dialog);
            return await dialog.ShowAsync() == ContentDialogResult.Primary;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private bool TryAddress(out Uri? uri)
    {
        uri = null;
        var text = address.Text.Trim();
        if (!Uri.TryCreate(text, UriKind.Absolute, out var parsed)
            || parsed.Scheme is not ("http" or "https")
            || parsed.UserInfo.Length > 0)
        {
            error.Visibility = Visibility.Visible;
            return false;
        }

        error.Visibility = Visibility.Collapsed;
        uri = parsed;
        preferences.Set(SettingsPreferences.HomeAssistantAddress, text);
        return true;
    }

    private async Task SendConnectAsync(bool forceStoredToken)
    {
        if (!TryBeginAction())
        {
            return;
        }

        Uri? uri = null;
        if (!forceStoredToken && !TryAddress(out uri))
        {
            status.Text = SettingsUi.Loc("Settings.HomeCharging.InvalidAddress",
                "Fix the Home Assistant address first.");
            EndAction();
            return;
        }

        var secret = forceStoredToken ? string.Empty : token.Password;
        Uri? fallback = null;
        if (uri is null
            && Uri.TryCreate(preferences.Get(SettingsPreferences.HomeAssistantAddress),
                UriKind.Absolute, out var saved))
        {
            fallback = saved;
        }

        var completion = new TaskCompletionSource<SettingsActionResult>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        if (Requested is null)
        {
            status.Text = SettingsUi.Loc("Settings.HomeCharging.Unavailable",
                "Home Assistant actions are not available in this build.");
            token.Password = string.Empty;
            EndAction();
            return;
        }

        try
        {
            try
            {
                Requested.Invoke(this, new HomeAssistantRequestArgs
                {
                    Action = SettingsHomeAssistantAction.Connect,
                    Address = uri ?? fallback,
                    Token = secret,
                    Completion = completion
                });
            }
            finally
            {
                token.Password = string.Empty;
            }

            var result = await SettingsUi.AwaitResult(
                completion, message => status.Text = message);
            status.Text = result.Message;
            if (result.Succeeded)
            {
                Refresh();
            }
        }
        finally
        {
            EndAction();
        }
    }

    private async Task SendHomeAsync(SettingsHomeAssistantAction action)
    {
        if (!TryBeginAction())
        {
            return;
        }

        if (Requested is null)
        {
            status.Text = SettingsUi.Loc("Settings.HomeCharging.Unavailable",
                "Home Assistant actions are not available in this build.");
            EndAction();
            return;
        }

        var completion = new TaskCompletionSource<SettingsActionResult>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            Requested.Invoke(this, new HomeAssistantRequestArgs
            {
                Action = action,
                Completion = completion
            });
            var result = await SettingsUi.AwaitResult(
                completion, message => status.Text = message);
            status.Text = result.Message;
            Refresh();
        }
        finally
        {
            EndAction();
        }
    }

    private async Task Pair()
    {
        if (!TryBeginAction())
        {
            return;
        }

        if (SettingsUi.Selected<string>(chargers) is not { Length: > 0 } id)
        {
            status.Text = SettingsUi.Loc("Settings.HomeCharging.NoCharger",
                "Pair a charger after a successful discovery.");
            EndAction();
            return;
        }

        if (PairRequested is null)
        {
            status.Text = SettingsUi.Loc("Settings.HomeCharging.Unavailable",
                "Home Assistant actions are not available in this build.");
            EndAction();
            return;
        }

        var completion = new TaskCompletionSource<SettingsActionResult>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var selected = new HomeChargerEntityMap();
        foreach (var field in fields)
        {
            field.Set(selected, entityChoices[field.Label] is { } combo
                ? SettingsUi.Selected<string>(combo)
                : field.Get(editing));
        }

        if (!selected.IsUsable)
        {
            status.Text = string.Format(
                System.Globalization.CultureInfo.CurrentCulture,
                SettingsUi.Loc(
                    "Settings.HomeCharging.MappingRequired",
                    "Map {0} before pairing."),
                string.Join(", ", MissingFieldNames(selected)));
            EndAction();
            return;
        }

        try
        {
            PairRequested.Invoke(this, new HomeAssistantPairArgs
            {
                ChargerId = id,
                Entities = selected,
                Completion = completion
            });
            status.Text = (await SettingsUi.AwaitResult(
                completion, message => status.Text = message)).Message;
        }
        finally
        {
            EndAction();
        }
    }

    private bool TryBeginAction()
    {
        if (actionPending)
        {
            return false;
        }

        actionPending = true;
        status.Text = SettingsUi.Loc(
            "Settings.HomeCharging.Pending", "Home Assistant action in progress…");
        RefreshActionAvailability();
        return true;
    }

    private void EndAction()
    {
        actionPending = false;
        RefreshActionAvailability();
    }

    private async Task<bool> ConfirmEraseAsync()
    {
        try
        {
            var dialog = new ContentDialog
            {
                XamlRoot = status.XamlRoot,
                PrimaryButtonStyle = (Style)Application.Current.Resources["HisPrimaryButtonStyle"],
                CloseButtonStyle = (Style)Application.Current.Resources["HisOutlinedButtonStyle"],
                Title = SettingsUi.Loc("Settings.HomeCharging.EraseTitle", "Erase Home Assistant?"),
                Content = SettingsUi.Label(SettingsUi.Loc("Settings.HomeCharging.EraseBody",
                    "This removes the stored token and the paired session. The address is kept.")),
                PrimaryButtonText = SettingsUi.Loc("Settings.HomeCharging.Erase", "Erase connection"),
                CloseButtonText = SettingsUi.Loc("Settings.Common.Cancel", "Cancel"),
                DefaultButton = ContentDialogButton.Close
            };
            DialogTheme.Apply(dialog);
            return await dialog.ShowAsync() == ContentDialogResult.Primary;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static IReadOnlyList<string> MissingFieldNames(
        HomeChargerEntityMap mapping)
    {
        if (mapping.MissingRequired.Count == 0)
        {
            return [];
        }

        var names = new List<string>();
        if (string.IsNullOrEmpty(mapping.ChargingState))
        {
            names.Add(SettingsUi.Loc(
                "Settings.HomeCharging.ChargingState", "Charging state"));
        }

        if (string.IsNullOrEmpty(mapping.Power))
        {
            names.Add(SettingsUi.Loc(
                "Settings.HomeCharging.Power", "Power"));
        }

        if (string.IsNullOrEmpty(mapping.SessionEnergy))
        {
            names.Add(SettingsUi.Loc(
                "Settings.HomeCharging.SessionEnergy", "Session energy"));
        }

        if (string.IsNullOrEmpty(mapping.ChargingSwitch))
        {
            names.Add(SettingsUi.Loc(
                "Settings.HomeCharging.ChargingSwitch", "Charging switch"));
        }

        if (names.Count == 0)
        {
            names.Add(SettingsUi.Loc(
                "Settings.HomeCharging.Entities", "Entity mapping"));
        }

        return names;
    }

    private static List<(string Label, Func<HomeChargerEntityMap, string?> Get,
        Action<HomeChargerEntityMap, string?> Set)> EntityFields() =>
    [
        (SettingsUi.Loc("Settings.HomeCharging.ChargingState", "Charging state"),
            map => map.ChargingState, (map, value) => map.ChargingState = value),
        (SettingsUi.Loc("Settings.HomeCharging.Power", "Power"),
            map => map.Power, (map, value) => map.Power = value),
        (SettingsUi.Loc("Settings.HomeCharging.SessionEnergy", "Session energy"),
            map => map.SessionEnergy, (map, value) => map.SessionEnergy = value),
        (SettingsUi.Loc("Settings.HomeCharging.LifetimeEnergy", "Lifetime energy"),
            map => map.LifetimeEnergy, (map, value) => map.LifetimeEnergy = value),
        (SettingsUi.Loc("Settings.HomeCharging.CurrentLimit", "Current limit"),
            map => map.CurrentLimit, (map, value) => map.CurrentLimit = value),
        (SettingsUi.Loc("Settings.HomeCharging.CurrentLimitNumber", "Current limit (number)"),
            map => map.CurrentLimitNumber, (map, value) => map.CurrentLimitNumber = value),
        (SettingsUi.Loc("Settings.HomeCharging.ChargingSwitch", "Charging switch"),
            map => map.ChargingSwitch, (map, value) => map.ChargingSwitch = value),
        (SettingsUi.Loc("Settings.HomeCharging.ChargingEnabled", "Charging enabled"),
            map => map.ChargingEnabled, (map, value) => map.ChargingEnabled = value),
        (SettingsUi.Loc("Settings.HomeCharging.CableLock", "Cable lock"),
            map => map.CableLock, (map, value) => map.CableLock = value),
        (SettingsUi.Loc("Settings.HomeCharging.VehicleBattery", "Vehicle battery"),
            map => map.VehicleBattery, (map, value) => map.VehicleBattery = value)
    ];
}
