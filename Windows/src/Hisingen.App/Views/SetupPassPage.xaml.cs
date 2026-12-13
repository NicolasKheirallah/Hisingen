using System.Globalization;
using Hisingen.App.Platform;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Hisingen.App.Views;

/// <summary>The three feature presets offered once after a fresh sign-in.</summary>
public enum SetupPreset
{
    Recommended = 1,
    Safe = 2,
    Remote = 3
}

/// <summary>
/// One-time post-sign-in setup pass. It mirrors the macOS pass: three presets, a confirmation
/// before remote controls, the Polestar authorization card and a Done exit. The page never signs
/// in, writes a preference, sends a command or opens a browser; it only asks the host to do so.
/// </summary>
public sealed partial class SetupPassPage : Page
{
    private enum ButtonStyleKey
    {
        HisPrimaryButtonStyle,
        HisOutlinedButtonStyle
    }

    private const string PolestarProvider = "polestar";
    private bool remoteConfirmationOpen;

    private static string Text(string uid, string property, string fallback) =>
        NowResources.Get(uid, property, fallback);

    private static string Text(string key, string fallback) => NowResources.Get(key, fallback);

    public SetupPassPage()
    {
        InitializeComponent();
        AutomationProperties.SetName(RecommendedButton,
            Text("SetupPassRecommended.Content", "Recommended"));
        AutomationProperties.SetHelpText(RecommendedButton,
            Text("SetupPassPresetHelp.Text", "You can change this later in Settings."));
        AutomationProperties.SetHelpText(SafeButton,
            Text("SetupPassPresetHelp.Text", "You can change this later in Settings."));
        AutomationProperties.SetHelpText(RemoteButton,
            Text("SetupPassPresetHelp.Text", "You can change this later in Settings."));
    }

    /// <summary>Raised when a preset is explicitly applied; Remote is never implied by selection.</summary>
    public event EventHandler<SetupPreset>? PresetApplied;

    /// <summary>Raised for the Polestar remote-command authorization card.</summary>
    public event EventHandler? AuthorizeRequested;

    /// <summary>Raised when the reader leaves the pass, whatever preset was applied.</summary>
    public event EventHandler? DoneRequested;

    /// <summary>The last preset the reader explicitly applied, or null when none was chosen.</summary>
    public SetupPreset? AppliedPreset { get; private set; }

    /// <summary>True only after the reader confirmed the remote preset; never from a selection.</summary>
    public bool RemoteConsentGranted { get; private set; }

    /// <summary>The wire form the host stores, or "none" when no preset was applied.</summary>
    public string AppliedPresetWire => AppliedPreset switch
    {
        SetupPreset.Safe => "safe",
        SetupPreset.Remote => "remote",
        SetupPreset.Recommended => "recommended",
        _ => "none"
    };

    /// <summary>Sets the account context and shows the authorization card for Polestar only.</summary>
    public void Configure(string provider, string accountLabel)
    {
        var brand = string.IsNullOrWhiteSpace(provider) ? string.Empty : provider.Trim();
        var isPolestar = brand.Equals(PolestarProvider, StringComparison.OrdinalIgnoreCase);
        PolestarCard.Visibility = isPolestar ? Visibility.Visible : Visibility.Collapsed;
        var name = string.IsNullOrWhiteSpace(accountLabel) ? brand : accountLabel.Trim();
        AccountSummary.Text = name.Length == 0
            ? Text("SetupPassAccountSummary", "Pick a starting point. Everything here can be changed later in Settings.")
            : string.Format(CultureInfo.CurrentCulture,
                Text("SetupPassAccountSummaryFormat", "Connected to {0}. Pick a starting point."), name);
    }

    private void RecommendedClick(object sender, RoutedEventArgs e) => Apply(SetupPreset.Recommended);

    private void SafeClick(object sender, RoutedEventArgs e) => Apply(SetupPreset.Safe);

    private async void RemoteClick(object sender, RoutedEventArgs e)
    {
        try
        {
            await RemoteClickCoreAsync(sender, e);
        }
        catch (Exception exception)
        {
            AsyncFaults.Report("remote-click", exception);
        }
    }

    private async Task RemoteClickCoreAsync(object sender, RoutedEventArgs e)
    {
        if (remoteConfirmationOpen || XamlRoot is null)
        {
            return;
        }

        remoteConfirmationOpen = true;
        try
        {
            var dialog = new ContentDialog
            {
                XamlRoot = XamlRoot,
                RequestedTheme = ActualTheme,
                Title = Text("SetupPassConfirmTitle.Text", "Enable every remote-control feature?"),
                Content = new TextBlock
                {
                    Text = Text(
                        "SetupPassConfirmMessage.Text",
                        "Remote features can change charging, climate, locks, windows, and vehicle software. Each command still requires an explicit action."),
                    TextWrapping = TextWrapping.Wrap
                },
                PrimaryButtonText = Text(
                    "SetupPassConfirmEnable.Content",
                    "Enable Remote Controls"),
                CloseButtonText = Text("SetupPassConfirmCancel.Content", "Cancel"),
                DefaultButton = ContentDialogButton.Close
            };
            if (await dialog.ShowAsync() == ContentDialogResult.Primary)
            {
                Apply(SetupPreset.Remote, remoteConsent: true);
            }
        }
        catch (Exception exception)
        {
            StartupLog.Write("setup-remote-confirm", exception);
        }
        finally
        {
            remoteConfirmationOpen = false;
        }
    }

    private void AuthorizeClick(object sender, RoutedEventArgs e) => AuthorizeRequested?.Invoke(this, EventArgs.Empty);

    private void DoneClick(object sender, RoutedEventArgs e) => DoneRequested?.Invoke(this, EventArgs.Empty);

    private void Apply(SetupPreset preset, bool remoteConsent = false)
    {
        AppliedPreset = preset;
        RemoteConsentGranted = remoteConsent && preset == SetupPreset.Remote;
        AppliedPresetText.Text = string.Format(CultureInfo.CurrentCulture,
            Text("SetupPassAppliedFormat", "{0} selected"),
            preset switch
            {
                SetupPreset.Recommended => Text("SetupPassRecommended.Content", "Recommended"),
                SetupPreset.Safe => Text("SetupPassSafe.Content", "Enable All Safe Features"),
                _ => Text("SetupPassRemote.Content", "Enable Remote Controls")
            });
        AppliedPresetText.Visibility = Visibility.Visible;
        MarkAppliedPreset(preset);
        PresetApplied?.Invoke(this, preset);
    }

    private void MarkAppliedPreset(SetupPreset preset)
    {
        MarkPresetButton(RecommendedButton, preset == SetupPreset.Recommended);
        MarkPresetButton(SafeButton, preset == SetupPreset.Safe);
        MarkPresetButton(RemoteButton, preset == SetupPreset.Remote);
    }

    private void MarkPresetButton(Button button, bool applied)
    {
        var styleKey = (applied
            ? ButtonStyleKey.HisPrimaryButtonStyle
            : ButtonStyleKey.HisOutlinedButtonStyle).ToString();
        if (Application.Current.Resources.TryGetValue(styleKey, out var resource)
            && resource is Style style)
        {
            button.Style = style;
        }

        AutomationProperties.SetItemStatus(
            button,
            applied ? AppliedPresetText.Text : string.Empty);
    }
}
