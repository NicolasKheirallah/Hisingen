using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using Hisingen.Persistence.Diagnostics;
using Hisingen.Persistence.History;
using Hisingen.Persistence.Lifecycle;
using Hisingen.App.Platform;
using Hisingen.App.Views;
using Hisingen.App.Views.History;
using Hisingen.App.Views.Settings;
using Hisingen.Domain;
using Hisingen.Persistence.Auth;
using Hisingen.Persistence.Automation;
using Hisingen.Persistence.Commands;
using Hisingen.Persistence.Energy;
using Hisingen.Persistence.Preferences;
using Hisingen.Persistence.Providers;
using Hisingen.Persistence.Refresh;
using Hisingen.Persistence.Security;
using Hisingen.Persistence.Trips;
using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.Windows.ApplicationModel.Resources;
using Windows.Graphics;
using Windows.System;
using WinRT.Interop;

namespace Hisingen.App;

public sealed partial class MainWindow
{
    // Onboarding choices. They sit beside PreferenceKeys rather than in it, and no transfer prefix
    // matches them, so remote-control consent never travels in a settings archive.
    private static readonly PreferenceDescriptor<string> OnboardingBrand = new(
        "onboarding_brand", "none",
        value => value is "polestar" or "volvo" ? value : "none");

    private static WelcomePage.VehicleBrandChoice BrandOf(string? wire) => wire switch
    {
        "polestar" => WelcomePage.VehicleBrandChoice.Polestar,
        "volvo" => WelcomePage.VehicleBrandChoice.Volvo,
        _ => WelcomePage.VehicleBrandChoice.None
    };

    private static string BrandWire(WelcomePage.VehicleBrandChoice brand) => brand switch
    {
        WelcomePage.VehicleBrandChoice.Polestar => "polestar",
        WelcomePage.VehicleBrandChoice.Volvo => "volvo",
        _ => "none"
    };

    private static WelcomePage.FeaturePresetChoice PresetOf(string? wire) => wire switch
    {
        "recommended" => WelcomePage.FeaturePresetChoice.Recommended,
        "safe" => WelcomePage.FeaturePresetChoice.Safe,
        "remote" => WelcomePage.FeaturePresetChoice.Remote,
        _ => WelcomePage.FeaturePresetChoice.None
    };

    private static string PresetWire(WelcomePage.FeaturePresetChoice preset) => preset switch
    {
        WelcomePage.FeaturePresetChoice.Recommended => "recommended",
        WelcomePage.FeaturePresetChoice.Safe => "safe",
        WelcomePage.FeaturePresetChoice.Remote => "remote",
        _ => "none"
    };

    /// <summary>
    /// Hosts the one-time pass the App raises after a fresh sign-in. Only an explicit Done records
    /// the applied preset and the separately granted remote consent.
    /// </summary>
    private void OnSetupPassRequested(SetupPassLaunch launch)
    {
        try
        {
            var page = new SetupPassPage();
            page.Configure(launch.Provider, launch.AccountLabel);
            page.AuthorizeRequested += (_, _) => OnRemoteAuthorizationRequested();
            page.DoneRequested += (_, _) =>
            {
                var preset = page.AppliedPresetWire;
                var consent = page.RemoteConsentGranted;
                OnboardingHost.Content = null;
                setupPassPage = null;
                if (Application.Current is App host)
                {
                    host.CompleteSetupPass(preset, consent);
                }

                // The pass arrives after the welcome/sign-in flow has already closed. Restore
                // the shell the reader was left in once the pass exits.
                FinishOnboarding();
                if (surfaceTabs.Count == 0)
                {
                    ComposePages();
                }
            };
            setupPassPage = page;
            HideOnboardingNotice();
            onboardingActive = true;
            HideStaleShellNoticeForSignInSurface();
            MainTabs.Visibility = Visibility.Collapsed;
            SettingsButton.Visibility = Visibility.Collapsed;
            RefreshButton.Visibility = Visibility.Collapsed;
            PageHost.Visibility = Visibility.Collapsed;
            OnboardingHost.Content = page;
            OnboardingHost.Visibility = Visibility.Visible;
            UpdateTitleBarLayout();
        }
        catch (Exception exception)
        {
            StartupLog.Write("setup-pass", exception);
        }
    }

    private void StartOnboarding(FleetVehicle? reconnect = null)
    {
        try
        {
            onboardingFlow = new WelcomePage.WelcomeViewModel();
            var page = new WelcomePage(onboardingFlow);
            // BUG-30: a relaunch, an Add account tap after Skip and a cancelled sign-in all start
            // from the choices the reader actually saved, never from a default that grants consent.
            var brand = BrandOf(reconnect?.Provider ?? preferences?.Get(OnboardingBrand));
            page.ApplyPersisted(
                brand,
                PresetOf(preferences?.Get(PreferenceKeys.OnboardingPreset)),
                preferences?.Get(PreferenceKeys.RemoteControlsConsent) ?? false);
            page.SignInRequested += OnSignInRequested;
            // P2-13: the welcome pass uses the same remote-authorization path as the setup pass.
            page.AuthorizeRemoteRequested += (_, _) => OnRemoteAuthorizationRequested();
            page.RetryRequested += OnOnboardingRetry;
            page.CompleteRequested += OnOnboardingComplete;
            welcomePage = page;

            MainTabs.Visibility = Visibility.Collapsed;
            SettingsButton.Visibility = Visibility.Collapsed;
            RefreshButton.Visibility = Visibility.Collapsed;
            PageHost.Visibility = Visibility.Collapsed;
            OnboardingHost.Content = page;
            OnboardingHost.Visibility = Visibility.Visible;
            onboardingActive = true;
            HideStaleShellNoticeForSignInSurface();
            UpdateTitleBarLayout();
            if (reconnect is { } vehicle)
            {
                onboardingFlow.SetAccountLabel(vehicle.AccountId);
                onboardingFlow.OpenSignIn();
                OnSignInRequested(page, brand, vehicle.Vin);
            }
        }
        catch (Exception exception)
        {
            StartupLog.Write("onboarding", exception);
            FinishOnboarding();
            if (surfaceTabs.Count == 0)
            {
                ComposePages();
            }
        }
    }

    private void OnOnboardingRetry(object? sender, EventArgs args) => HideOnboardingNotice();

    private void OnBackRequested(object? sender, EventArgs args)
    {
        if (welcomePage is null)
        {
            return;
        }

        HideOnboardingNotice();
        // SignInPage's Cancel raises BackRequested. ReturnToWelcome drops only the transient
        // sign-in state; the brand, preset and consent the reader chose stay on the welcome page.
        onboardingFlow?.ReturnToWelcome();
        OnboardingHost.Content = welcomePage;
    }

    /// <summary>A failure notice appears only when there is a real message to show.</summary>
    private void ShowOnboardingNotice(string message)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            HideOnboardingNotice();
            return;
        }

        OnboardingNoticeText.Text = message;
        OnboardingNotice.Visibility = Visibility.Visible;
    }

    private void HideOnboardingNotice()
    {
        OnboardingNoticeText.Text = string.Empty;
        OnboardingNotice.Visibility = Visibility.Collapsed;
    }

    /// <summary>P2-11: completion is written only after discovery reports a usable car.</summary>
    private bool onboardingAwaitingDiscovery;

    private void OnOnboardingComplete(object? sender, EventArgs args)
    {
        if (!onboardingActive)
        {
            return;
        }

        // Skip and Done both end here, but only Done is a completion the reader chose. Capture the
        // page and flow before FinishOnboarding releases them.
        var page = sender as WelcomePage ?? welcomePage;
        var choices = onboardingFlow?.Flow;
        var skipped = OnboardingWasSkipped(page, choices);
        FinishOnboarding();

        // A reader who re-entered setup from Now already has tabs; composing again would duplicate them.
        if (surfaceTabs.Count == 0)
        {
            ComposePages();
        }

        if (skipped)
        {
            // BUG-30: Skip leaves no persisted completion or consent. The account stays reachable
            // through Settings and the Now empty state, which reopen setup on request.
            return;
        }

        // Discovery continues in the background after the sign-in callback. Persisting
        // OnboardingComplete here would claim a usable car before the account list has answered,
        // so the write waits for the first connected projection. The reader is not held in the
        // onboarding surface while that happens.
        onboardingAwaitingDiscovery = true;
        SaveOnboardingChoices(page);
    }

    /// <summary>
    /// Called with each projection: a connected car settles the deferred completion. A failed
    /// discovery leaves completion unset, so the next launch offers the same retry path.
    /// </summary>
    internal void ApplyDiscoveryToOnboarding(bool connected)
    {
        if (!connected || !onboardingAwaitingDiscovery)
        {
            return;
        }

        onboardingAwaitingDiscovery = false;
        try
        {
            preferences?.Set(PreferenceKeys.OnboardingComplete, true);
        }
        catch (Exception exception)
        {
            StartupLog.Write("onboarding-complete", exception);
        }
    }

    /// <summary>
    /// Detects Skip without touching the Views project. A Views owner may add an explicit flag on
    /// the page, the view model or the flow; any of those wins. Until then the welcome screen is
    /// the only place Skip is offered, so a flow with neither a brand nor a preset was skipped.
    /// </summary>
    private static bool OnboardingWasSkipped(object? sender, WelcomePage.OnboardingFlow? flow)
    {
        // The page and the flow both expose an explicit Skipped flag; read it directly before the
        // heuristic fallback. The reflection below stays as a compatibility path for older flows.
        if (sender is WelcomePage page && page.Skipped)
        {
            return true;
        }

        if (flow is { Skipped: true })
        {
            return true;
        }

        foreach (var candidate in new object?[] { sender, flow })
        {
            if (candidate is null)
            {
                continue;
            }

            var type = candidate.GetType();
            foreach (var name in new[] { "Skipped", "WasSkipped" })
            {
                if (type.GetProperty(name)?.GetValue(candidate) is bool skipped)
                {
                    return skipped;
                }
            }

            if (type.GetProperty("CompletionKind")?.GetValue(candidate)?.ToString()
                is { } kind && kind.Equals("skip", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (type.GetProperty("ExplicitlyCompleted")?.GetValue(candidate) is bool explicitCompletion
                && !explicitCompletion)
            {
                return true;
            }
        }

        return flow is
        {
            Preset: WelcomePage.FeaturePresetChoice.None,
            Brand: WelcomePage.VehicleBrandChoice.None
        };
    }

    /// <summary>
    /// Persists only an explicit completion's choices. The page getters are the Views contract; a
    /// skipped flow never reaches this method, so consent is never granted by Skip.
    /// </summary>
    private void SaveOnboardingChoices(WelcomePage? page)
    {
        if (preferences is null || page is null)
        {
            return;
        }

        try
        {
            preferences.Set(OnboardingBrand, BrandWire(page.SelectedBrand));
            // The preset and remote-command consent are chosen in Settings. Setup only fills in the
            // recommended preset when none is saved, and never grants or revokes consent.
            if (PresetOf(preferences.Get(PreferenceKeys.OnboardingPreset)) == WelcomePage.FeaturePresetChoice.None)
            {
                preferences.Set(PreferenceKeys.OnboardingPreset, PresetWire(page.SelectedPreset));
            }
        }
        catch (Exception exception)
        {
            StartupLog.Write("onboarding-choices", exception);
        }
    }

    private void FinishOnboarding()
    {
        onboardingActive = false;
        HideOnboardingNotice();
        OnboardingHost.Content = null;
        OnboardingHost.Visibility = Visibility.Collapsed;
        PageHost.Visibility = Visibility.Visible;
        MainTabs.Visibility = Visibility.Visible;
        RefreshButton.Visibility = Visibility.Visible;
        SettingsButton.Visibility = settingsPage is null ? Visibility.Collapsed : Visibility.Visible;
        welcomePage = null;
        signInPage = null;
        onboardingFlow = null;
    }

    /// <summary>
    /// Opens the sign-in part of setup again when no car is connected, so Skip never leaves the
    /// reader without a way to add an account. The setup welcome page leads to the same sign-in.
    /// </summary>
    private void OpenAccountSetup()
    {
        if (onboardingActive)
        {
            return;
        }

        StartOnboarding();
    }
}
