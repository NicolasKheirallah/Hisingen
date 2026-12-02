using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;

namespace Hisingen.App.Views.Settings;

internal sealed class RemoteAuthorizationSection : IDisposable
{
    private readonly SettingsServiceContext context;
    private readonly StackPanel scopes = new() { Spacing = 8 };

    public RemoteAuthorizationSection(SettingsServiceContext context)
    {
        this.context = context;
        context.RemoteStatusChanged += Refresh;

        Content = SettingsUi.Stack(
            SettingsUi.Label(
                SettingsUi.Loc("Settings.RemoteAuthorization.Grants", "Authorized scopes"),
                "HisBodyTextStyle"),
            scopes);
        AutomationProperties.SetLiveSetting(scopes, AutomationLiveSetting.Polite);
        Refresh();
    }

    public UIElement Content { get; }

    public void Dispose() => context.RemoteStatusChanged -= Refresh;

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
