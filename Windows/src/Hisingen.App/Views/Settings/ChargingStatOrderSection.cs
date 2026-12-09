using Hisingen.App.Platform;
using Hisingen.Domain;
using Hisingen.Persistence.Preferences;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Hisingen.App.Views.Settings;

internal sealed class ChargingStatOrderSection
{
    private readonly PreferencesStore preferences;
    private readonly StackPanel rows = new() { Spacing = 6 };
    private ChargingStat[] order;

    internal ChargingStatOrderSection(PreferencesStore preferences)
    {
        this.preferences = preferences;
        order = ChargingStatOrder.Read(preferences.Get(PreferenceKeys.ChargingStats));
        var reset = SettingsUi.Button(SettingsUi.Loc("Reset", "Reset"),
            SettingsUi.Loc("Settings.ChargingOrder.ResetHelp", "Restore the default charging stat order."));
        reset.Click += (_, _) => Save(ChargingStatOrder.Read(null));
        Content = SettingsUi.Rows(
            SettingsUi.Label(SettingsUi.Loc("Settings.ChargingOrder.Note",
                "Changes the order of reported stats in the Charging card on Now. The twelve macOS rows are followed by the live charging-power row this Windows card adds."),
                "HisLabelTextStyle", muted: true),
            rows, reset);
        Render();
    }

    internal event Action? Saved;
    internal UIElement Content { get; }

    internal static string Title(ChargingStat stat) => stat switch
    {
        ChargingStat.Connection => AppStrings.Get("Settings.ChargingOrder.Connection", "Charger connection"),
        ChargingStat.Type => AppStrings.Get("Settings.ChargingOrder.Type", "Charging type"),
        ChargingStat.Draw => AppStrings.Get("Settings.ChargingOrder.Draw", "Current draw"),
        ChargingStat.Limit => AppStrings.Get("Settings.ChargingOrder.Limit", "Current limit"),
        ChargingStat.Voltage => AppStrings.Get("Settings.ChargingOrder.Voltage", "Voltage"),
        ChargingStat.Target => AppStrings.Get("Settings.ChargingOrder.Target", "Target limit"),
        ChargingStat.PowerModule => AppStrings.Get("Settings.ChargingOrder.PowerModule", "Power module"),
        ChargingStat.TimeToTarget => AppStrings.Get("Settings.ChargingOrder.TimeToTarget", "Time to target"),
        ChargingStat.TimeToMinSoc => AppStrings.Get("Settings.ChargingOrder.TimeToMinSoc", "Time to minimum SOC"),
        ChargingStat.AvgConsumption => AppStrings.Get("Settings.ChargingOrder.AvgConsumption", "Average consumption"),
        ChargingStat.AvgSinceCharge => AppStrings.Get("Settings.ChargingOrder.AvgSinceCharge", "Average since last charge"),
        ChargingStat.EnergySinceCharge => AppStrings.Get("Settings.ChargingOrder.EnergySinceCharge", "Energy since charge"),
        _ => AppStrings.Get("Settings.ChargingOrder.Power", "Charging power")
    };

    private void Save(ChargingStat[] updated, ChargingStat? moved = null, int direction = 0)
    {
        preferences.Set(PreferenceKeys.ChargingStats, ChargingStatOrder.Write(updated));
        order = updated;
        Render(moved, direction);
        Saved?.Invoke();
    }

    private void Render(ChargingStat? moved = null, int direction = 0)
    {
        rows.Children.Clear();
        Button? focus = null;
        for (var index = 0; index < order.Length; index++)
        {
            var stat = order[index];
            var label = Title(stat);
            var rowIndex = index;
            var up = MoveButton(label, rowIndex, -1);
            var down = MoveButton(label, rowIndex, 1);
            rows.Children.Add(SettingsUi.Row(label, new NowWrapPanel { Children = { up, down } }));
            if (moved == stat)
            {
                var matching = direction < 0 ? up : down;
                focus = matching.IsEnabled ? matching : direction < 0 ? down : up;
            }
        }
        focus?.Focus(FocusState.Programmatic);
    }

    private Button MoveButton(string label, int index, int delta)
    {
        var caption = delta < 0 ? SettingsUi.Loc("Settings.ChargingOrder.Up", "Move up")
            : SettingsUi.Loc("Settings.ChargingOrder.Down", "Move down");
        var button = SettingsUi.Button(caption, $"{caption} · {label}");
        AutomationProperties.SetName(button, $"{caption} · {label}");
        var destination = index + delta;
        button.IsEnabled = destination >= 0 && destination < order.Length;
        button.Click += (_, _) =>
        {
            var moved = order[index];
            var updated = order.ToArray();
            (updated[index], updated[destination]) = (updated[destination], updated[index]);
            Save(updated, moved, delta);
        };
        return button;
    }
}
