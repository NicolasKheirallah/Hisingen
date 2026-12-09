using Hisingen.Domain;
using Hisingen.Persistence.Preferences;
using Hisingen.Persistence.Refresh;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;

namespace Hisingen.App.Views.Settings;

/// <summary>Vehicle reference overrides: warranty in-service date, usable battery capacity and
/// WLTP range. All three live under the car's VIN scope and use the source bounds, so a bad
/// number is rejected before it can change a health or warranty calculation.
/// </summary>
internal sealed class VehicleReferencesSection : IDisposable
{
    public event Action? Saved;
    private readonly PreferencesStore preferences;
    private readonly SettingsServiceContext context;
    private readonly StackPanel rows;

    public VehicleReferencesSection(PreferencesStore preferences, SettingsServiceContext context)
    {
        this.preferences = preferences;
        this.context = context;
        context.Changed += Refresh;

        rows = new StackPanel { Spacing = 16 };
        Refresh();

        Content = SettingsUi.Rows(
            SettingsUi.Label(
                SettingsUi.Loc("Settings.VehicleReferences.Note",
                    "These values are not reported by the vehicle API. They stay on this machine and are used only as references."),
                "HisLabelTextStyle", muted: true),
            rows);
    }

    public UIElement Content { get; }

    public void Dispose() => context.Changed -= Refresh;

    private void Refresh()
    {
        rows.Children.Clear();
        if (context.Vehicles.Count == 0)
        {
            rows.Children.Add(SettingsUi.Label(
                SettingsUi.Loc("Settings.VehicleReferences.NoVehicles",
                    "Add a car before setting its references."),
                "HisLabelTextStyle", muted: true));
            return;
        }

        foreach (var vehicle in context.Vehicles)
        {
            rows.Children.Add(Row(vehicle));
        }
    }

    private UIElement Row(FleetVehicle vehicle)
    {
        var vin = vehicle.Vin;
        var seconds = VehiclePreferenceStore.InServiceSeconds(preferences, vin);
        var hasDate = seconds is not null;
        var maxYear = DateTimeOffset.UtcNow.Year;
        var earliest = new DateTimeOffset(1990, 1, 1, 0, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds();
        var latest = new DateTimeOffset(maxYear, 12, 31, 23, 59, 59, TimeSpan.Zero).ToUnixTimeSeconds();
        var date = new DatePicker
        {
            MinYear = new DateTimeOffset(1990, 1, 1, 0, 0, 0, TimeSpan.Zero),
            MaxYear = new DateTimeOffset(maxYear, 12, 31, 23, 59, 59, TimeSpan.Zero)
        };
        date.Date = seconds is { } value && value >= earliest && value <= latest
            ? DateTimeOffset.FromUnixTimeSeconds((long)value)
            : new DateTimeOffset(maxYear, 1, 1, 0, 0, 0, TimeSpan.Zero);
        AutomationProperties.SetName(date,
            SettingsUi.Loc("Settings.VehicleReferences.InService", "Warranty in-service date"));
        date.IsEnabled = hasDate;

        var dateToggle = SettingsUi.Toggle(
            SettingsUi.Loc("Settings.VehicleReferences.UseInService", "Enter an in-service date"),
            hasDate,
            SettingsUi.Loc("Settings.VehicleReferences.UseInServiceHelp",
                "Off means no date is stored."));

        void PersistDate()
        {
            if (date.Date.Date > DateTime.Today)
            {
                // A future in-service date is never valid; the picker shows the clamped value.
                date.Date = DateTime.Today;
                return;
            }

            VehiclePreferenceStore.SetInServiceSeconds(preferences, vin, date.Date.ToUnixTimeSeconds());
        }

        dateToggle.Toggled += (_, _) =>
        {
            date.IsEnabled = dateToggle.IsOn;
            if (dateToggle.IsOn)
            {
                PersistDate();
            }
            else
            {
                VehiclePreferenceStore.SetInServiceSeconds(preferences, vin, null);
            }
        };
        date.DateChanged += (_, _) =>
        {
            if (dateToggle.IsOn)
            {
                PersistDate();
            }
        };

        var specification = VehiclePreferenceStore.Specification(preferences, vin);
        var capacity = SettingsUi.Number(
            SettingsUi.Loc("Settings.VehicleReferences.Capacity", "Usable battery capacity (kWh)"),
            specification.Capacity is { } c ? SettingsUi.Format(c) : string.Empty,
            text => text.Trim().Length == 0
                || (SettingsUi.TryDecimal(text, out var value) && value >= 5 && value <= 200),
            SettingsUi.Loc("Settings.VehicleReferences.CapacityError",
                "Usable battery capacity must be between 5 and 200 kWh."));
        var range = SettingsUi.Number(
            SettingsUi.Loc("Settings.VehicleReferences.Wltp", "WLTP reference range (km)"),
            specification.Range is { } r ? SettingsUi.Format(r) : string.Empty,
            text => text.Trim().Length == 0
                || (SettingsUi.TryDecimal(text, out var value) && value >= 50 && value <= 1_200),
            SettingsUi.Loc("Settings.VehicleReferences.WltpError",
                "WLTP reference range must be between 50 and 1,200 km."));
        var save = SettingsUi.Button(
            SettingsUi.Loc("Settings.VehicleReferences.Save", "Save references"),
            SettingsUi.Loc("Settings.VehicleReferences.SaveHelp", "Store these overrides for this car."));
        var status = SettingsUi.Label(string.Empty, "HisLabelTextStyle", muted: true);
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        save.Click += (_, _) =>
        {
            if (capacity.Error.Visibility == Visibility.Visible
                || range.Error.Visibility == Visibility.Visible)
            {
                status.Text = SettingsUi.Loc("Settings.VehicleReferences.Invalid",
                    "Enter values in the allowed ranges before saving.");
                return;
            }

            var capacityValue = SettingsUi.TryDecimal(capacity.Field.Text, out var parsedCapacity)
                ? parsedCapacity
                : (double?)null;
            var rangeValue = SettingsUi.TryDecimal(range.Field.Text, out var parsedRange)
                ? parsedRange
                : (double?)null;
            VehiclePreferenceStore.SetSpecification(preferences, vin, capacityValue, rangeValue);
            status.Text = SettingsUi.Loc("Settings.VehicleReferences.Saved", "References saved.");
            Saved?.Invoke();
        };

        var showsBatteryReferences =
            vehicle.Powertrain is VehiclePowertrain.BatteryElectric
                or VehiclePowertrain.PlugInHybrid
                or VehiclePowertrain.MildHybrid;

        return SettingsUi.Rows(
            SettingsUi.Label(ReferenceHeading(vehicle)),
            SettingsUi.Row(
                SettingsUi.Loc("Settings.VehicleReferences.InService", "Warranty in-service date"),
                SettingsUi.Stack(dateToggle, date)),
            showsBatteryReferences
                ? SettingsUi.Row(
                    SettingsUi.Loc("Settings.VehicleReferences.Capacity", "Usable battery capacity (kWh)"),
                    SettingsUi.Stack(capacity.Field, capacity.Error))
                : SettingsUi.Label(
                    SettingsUi.Loc("Settings.VehicleReferences.NoBattery", "Battery capacity and WLTP range do not apply to this vehicle."),
                    "HisLabelTextStyle", muted: true),
            showsBatteryReferences
                ? SettingsUi.Row(
                    SettingsUi.Loc("Settings.VehicleReferences.Wltp", "WLTP reference range (km)"),
                    SettingsUi.Stack(range.Field, range.Error))
                : SettingsUi.Label(string.Empty),
            SettingsUi.Stack(save, status));
    }

    private string ReferenceHeading(FleetVehicle vehicle)
    {
        var name = vehicle.Label ?? SettingsUi.Loc(
            "HomeChargerVehicleLabel.Text", "Vehicle");
        if (!preferences.Get(PreferenceKeys.PrivacyRedactionEnabled))
        {
            return name + " · " + vehicle.Vin;
        }

        var redacted = DiagnosticRedactor.RedactVins(
            name.Replace(vehicle.Vin, string.Empty, StringComparison.OrdinalIgnoreCase)).Trim();
        return string.IsNullOrWhiteSpace(redacted)
            ? SettingsUi.Loc("HomeChargerVehicleLabel.Text", "Vehicle")
            : redacted;
    }
}
