using Hisingen.App.Views;
using Hisingen.App.Views.Settings;
using Hisingen.Domain;
using Hisingen.Persistence.Refresh;

namespace Hisingen.App;

public sealed partial class App
{
    private string VehicleDisplayName(FleetVehicle vehicle, bool forJumpList = false)
    {
        var nickname = preferences is { } store ? VehiclePreferenceStore.Nickname(store, vehicle.Vin) : null;
        var name = string.IsNullOrWhiteSpace(nickname) ? vehicle.Label : nickname;
        if (forJumpList || PrivacyRedactionEnabled)
        {
            var safe = DiagnosticRedactor.RedactVins(name?.Replace(vehicle.Vin, DiagnosticRedactor.VinMask, StringComparison.OrdinalIgnoreCase));
            return string.IsNullOrWhiteSpace(safe) ? vehicle.Provider : safe;
        }

        return string.IsNullOrWhiteSpace(name) ? vehicle.Vin : name;
    }

    /// <summary>The model title the hero shows, kept apart from the reader's nickname.</summary>
    private static string? VehicleModelTitle(FleetVehicle vehicle)
    {
        var model = !string.IsNullOrWhiteSpace(vehicle.Build?.ModelName)
            ? vehicle.Build!.ModelName
            : vehicle.Label;
        if (string.IsNullOrWhiteSpace(model))
        {
            return null;
        }

        var year = vehicle.Build?.ModelYear?.Trim();
        return string.IsNullOrWhiteSpace(year) ? model.Trim() : model.Trim() + " · " + year;
    }

    /// <summary>
    /// The title and badge text the Appearance settings choose. The page receives already
    /// formatted strings so it never re-reads a preference or invents a missing value.
    /// </summary>
    private NowVehiclePresentation? NowPresentationOf(FleetVehicle vehicle, bool redacted)
    {
        if (preferences is not { } prefs)
        {
            return null;
        }

        var presentation = SettingsPreferences.Presentation(prefs);
        var nickname = VehiclePreferenceStore.Nickname(prefs, vehicle.Vin);
        var model = vehicle.Build?.ModelName ?? vehicle.Label;
        var year = vehicle.Build?.ModelYear;
        var registration = vehicle.Build?.RegistrationNumber;
        var title = VehiclePresentation.Title(
            VehiclePresentation.ParseLabelFormat(presentation.VehicleLabelFormat),
            nickname, registration, model, year, vehicle.Provider, redacted);
        return new NowVehiclePresentation(
            title,
            VehiclePresentation.ModelBadge(title, model, year),
            VehiclePresentation.RegistrationBadge(title, registration, redacted),
            presentation.ModelBadgePosition,
            presentation.RegistrationBadgePosition,
            presentation.ReadingsPosition,
            presentation.FirstReading)
        {
            Greeting = OwnerGreetingOf(vehicle, redacted)
        };
    }

    /// <summary>The name the greeting may use: the owner's first name only when the
    /// owner-greeting feature is on, privacy redaction is off, and a name was actually
    /// reported. A missing name (Volvo reports none) yields no greeting, never a guess.</summary>
    internal static string? GatedOwnerFirstName(string? ownerFirstName, bool greetingEnabled, bool redacted) =>
        greetingEnabled && !redacted && !string.IsNullOrWhiteSpace(ownerFirstName)
            ? ownerFirstName.Trim()
            : null;

    private string? OwnerGreetingOf(FleetVehicle vehicle, bool redacted) =>
        GatedOwnerFirstName(
            vehicle.OwnerFirstName,
            EnabledFeaturesOf().Contains(AppFeatures.Id(AppFeature.OwnerGreeting)),
            redacted) is { } name
            ? Localized("NowGreeting", "Hi, {0}", name)
            : null;

    internal void ApplyGaragePreferences()
    {
        jumpListGeneration = long.MinValue;
        PresentSettingsChange();
    }

    internal void ApplyGarageVisibility()
    {
        if (providers is not { } registry)
        {
            return;
        }

        if (registry.ApplyVisibilityChange())
        {
            if (registry.SelectedScope is null)
            {
                commands?.ClearSelection();
            }
            SyncRemoteCommandConsent();
            PresentUnavailable();
        }
        else
        {
            PresentSettingsChange();
        }

        OnRefreshRequested();
    }
}
