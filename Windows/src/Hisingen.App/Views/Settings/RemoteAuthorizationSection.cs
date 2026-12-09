using Hisingen.Persistence.Preferences;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;

namespace Hisingen.App.Views.Settings;

internal sealed class RemoteAuthorizationSection : IDisposable
{
    private readonly SettingsServiceContext context;
    private readonly PreferencesStore preferences;
    private readonly StackPanel scopes = new() { Spacing = 8 };

    public RemoteAuthorizationSection(SettingsServiceContext context, PreferencesStore preferences)
    {
        this.context = context;
        this.preferences = preferences;
        context.RemoteStatusChanged += Refresh;
        context.Changed += Refresh;

        var restricted = SettingsUi.Toggle(
            SettingsUi.Loc(
                "Settings.RemoteAuthorization.RestrictedOptIn",
                "Ask for Volvo's restricted command scopes"),
            preferences.Get(SettingsParityPreferences.RestrictedVolvoScopes),
            SettingsUi.Loc(
                "Settings.RemoteAuthorization.RestrictedOptInHelp",
                "Off by default. Turning this on asks for lock/unlock, engine start/stop, honk/flash and location during the next Volvo sign-in. Volvo must approve the application for these scopes; declining the request keeps the read scopes."));
        restricted.Toggled += (_, _) =>
        {
            preferences.Set(SettingsParityPreferences.RestrictedVolvoScopes, restricted.IsOn);
        };

        Content = SettingsUi.Stack(
            SettingsUi.Label(
                SettingsUi.Loc("Settings.RemoteAuthorization.Grants", "Authorized scopes"),
                "HisBodyTextStyle"),
            SettingsUi.Row(
                SettingsUi.Loc(
                    "Settings.RemoteAuthorization.RestrictedOptIn",
                    "Ask for Volvo's restricted command scopes"),
                restricted,
                SettingsUi.Loc(
                    "Settings.RemoteAuthorization.RestrictedOptInNote",
                    "Only an explicit opt-in adds lock, engine, honk/flash or location scopes. Read scopes are requested either way. The provider still narrows the tier when Volvo refuses.")),
            scopes);
        AutomationProperties.SetLiveSetting(scopes, AutomationLiveSetting.Polite);
        Refresh();
    }

    public UIElement Content { get; }

    public void Dispose()
    {
        context.RemoteStatusChanged -= Refresh;
        context.Changed -= Refresh;
    }

    private void Refresh()
    {
        scopes.Children.Clear();
        if (context.ReadRemoteStatus?.Invoke() is not { } remote)
        {
            scopes.Children.Add(SettingsUi.Label(
                SettingsUi.Loc("Settings.RemoteAuthorization.NoScopes",
                    "No scope information is available in this build."),
                "HisLabelTextStyle", muted: true));
            return;
        }

        scopes.Children.Add(SettingsUi.Label(remote.Status));
        foreach (var summary in remote.Grants)
        {
            var verdict = summary.Granted
                ? SettingsUi.Loc("Settings.RemoteAuthorization.Granted", "Granted")
                : SettingsUi.Loc("Settings.RemoteAuthorization.NotGranted", "Not granted");
            if (summary.Restricted)
            {
                verdict += " · " + SettingsUi.Loc("Settings.RemoteAuthorization.Restricted", "restricted");
            }

            scopes.Children.Add(SettingsUi.Label($"{summary.Provider} · {summary.Scope} · {verdict}"));
        }
    }
}
