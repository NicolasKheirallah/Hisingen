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
