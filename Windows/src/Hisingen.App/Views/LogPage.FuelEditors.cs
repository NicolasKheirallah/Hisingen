using System.Globalization;
using Hisingen.App.Platform;
using Hisingen.Domain;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Hisingen.App.Views;

public sealed partial class LogPage
{
    /// <summary>Adds a fill-up. Volume and price are entered in the reader's chosen fuel units.</summary>
    private async void OnAddFuelClick(object sender, RoutedEventArgs e)
    {
        try
        {
            await RunDialogFlowOnceAsync(() => OnAddFuelClickCoreAsync(sender, e));
        }
        catch (Exception exception)
        {
            AsyncFaults.Report("on-add-fuel-click", exception,
                () => Notice(Text("LogActionFailed", "That did not finish. Nothing was changed. Details are in the log.")));
        }
    }

    private async Task OnAddFuelClickCoreAsync(object sender, RoutedEventArgs e)
    {
        var now = DateTimeOffset.Now;
        var date = new DatePicker
        {
            Header = Text("LogFuelDate", "Date"),
            SelectedDate = now
        };
        var time = new TimePicker
        {
            Header = Text("LogFuelTime", "Time"),
            SelectedTime = now.TimeOfDay,
            ClockIdentifier = format.EffectiveClock == ClockCycle.TwelveHour ? "12HourClock" : "24HourClock"
        };
        var volume = NumberBox(
            string.Format(CultureInfo.CurrentCulture, Text("LogFuelVolumeHeader", "Volume ({0})"),
                format.FuelVolume.Suffix()), null, 0, 500);
        var price = NumberBox(
            string.Format(CultureInfo.CurrentCulture, Text("LogFuelPriceHeader", "Price per {0}"),
                format.FuelVolume.Suffix()), null, 0, 1_000);
        var odometer = NumberBox(Text("LogFuelOdometer", "Odometer (km)"), null, 0, 5_000_000);
        var station = new TextBox { Header = Text("LogFuelStation", "Station"), MaxLength = 120 };
        var note = new TextBox
        {
            Header = Text("LogFuelNote", "Note"),
            MaxLength = 500,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap
        };
        var panel = new StackPanel { Spacing = 12 };
        panel.Children.Add(date);
        panel.Children.Add(time);
        panel.Children.Add(volume);
        panel.Children.Add(price);
        panel.Children.Add(odometer);
        panel.Children.Add(station);
        panel.Children.Add(note);
        if (!await ShowEditorAsync(Text("LogAddFuelTitle", "Add fill-up"), panel, delete: false))
        {
            return;
        }

        var draft = new FuelFillDraft(
            AtHome(date.SelectedDate, time.SelectedTime, format.HomeZone),
            HistoryEntryValidation.Liters(Clean(volume), format.FuelVolume),
            Clean(price) is { } perUnit ? perUnit / format.FuelVolume.LitersPerUnit() : null,
            Clean(odometer),
            string.IsNullOrWhiteSpace(station.Text) ? null : station.Text.Trim(),
            string.IsNullOrWhiteSpace(note.Text) ? null : note.Text.Trim());
        var saved = (Application.Current as App)?.TryAddFuelFill(draft) == true;
        Notice(saved
            ? Text("LogFuelSaved", "Fill-up saved.")
            : ValidationMessage(HistoryEntryValidation.Validate(draft, DateTimeOffset.Now)));
        if (saved)
        {
            HistoryRefreshRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Edits or deletes one stored fill-up; the picker makes the target explicit.</summary>
    private async void OnEditFuelClick(object sender, RoutedEventArgs e)
    {
        try
        {
            await RunDialogFlowOnceAsync(() => OnEditFuelClickCoreAsync(sender, e));
        }
        catch (Exception exception)
        {
            AsyncFaults.Report("on-edit-fuel-click", exception,
                () => Notice(Text("LogActionFailed", "That did not finish. Nothing was changed. Details are in the log.")));
        }
    }

    private async Task OnEditFuelClickCoreAsync(object sender, RoutedEventArgs e)
    {
        var fills = context.FuelFills.OrderByDescending(fill => fill.Date).ToArray();
        if (fills.Length == 0)
        {
            Notice(Text("LogFuelNone", "No fill-ups are stored for this car."));
            return;
        }

        var picker = new ComboBox
        {
            Header = Text("LogFuelPick", "Fill-up"),
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        foreach (var fill in fills)
        {
            picker.Items.Add(string.Format(CultureInfo.CurrentCulture,
                Text("LogFuelPickRow", "{0} · {1} · {2}"),
                fill.Date.ToLocalTime().ToString("d MMM yyyy", CultureInfo.CurrentCulture),
                format.FormatFuelVolume(fill.Liters),
                string.IsNullOrWhiteSpace(fill.Station) ? Text("LogUnknownLocation", "Unknown location") : fill.Station));
        }

        picker.SelectedIndex = 0;
        var chooser = new ContentDialog
        {
            XamlRoot = XamlRoot,
            RequestedTheme = ActualTheme,
            PrimaryButtonStyle = (Style)Application.Current.Resources["HisPrimaryButtonStyle"],
            CloseButtonStyle = (Style)Application.Current.Resources["HisOutlinedButtonStyle"],
            Title = Text("LogEditFuelTitle", "Edit fill-up"),
            Content = picker,
            PrimaryButtonText = Text("LogEditContinue", "Continue"),
            CloseButtonText = Text("LogEditCancel", "Cancel"),
            DefaultButton = ContentDialogButton.Primary
        };
        if (await chooser.ShowAsync() != ContentDialogResult.Primary || picker.SelectedIndex < 0)
        {
            return;
        }

        var selected = fills[picker.SelectedIndex];
        var date = new DatePicker { Header = Text("LogFuelDate", "Date"), SelectedDate = selected.Date.ToLocalTime() };
        var time = new TimePicker
        {
            Header = Text("LogFuelTime", "Time"),
            SelectedTime = selected.Date.ToLocalTime().TimeOfDay,
            ClockIdentifier = format.EffectiveClock == ClockCycle.TwelveHour ? "12HourClock" : "24HourClock"
        };
        var volume = NumberBox(
            string.Format(CultureInfo.CurrentCulture, Text("LogFuelVolumeHeader", "Volume ({0})"),
                format.FuelVolume.Suffix()),
            selected.Liters / format.FuelVolume.LitersPerUnit(), 0, 500);
        var price = NumberBox(
            string.Format(CultureInfo.CurrentCulture, Text("LogFuelPriceHeader", "Price per {0}"),
                format.FuelVolume.Suffix()),
            selected.PricePerLiter * format.FuelVolume.LitersPerUnit(), 0, 1_000);
        var odometer = NumberBox(Text("LogFuelOdometer", "Odometer (km)"), selected.OdometerKm, 0, 5_000_000);
        var station = new TextBox
        {
            Header = Text("LogFuelStation", "Station"),
            Text = selected.Station ?? string.Empty,
            MaxLength = 120
        };
        var note = new TextBox
        {
            Header = Text("LogFuelNote", "Note"),
            Text = selected.Note ?? string.Empty,
            MaxLength = 500,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap
        };
        var panel = new StackPanel { Spacing = 12 };
        panel.Children.Add(date);
        panel.Children.Add(time);
        panel.Children.Add(volume);
        panel.Children.Add(price);
        panel.Children.Add(odometer);
        panel.Children.Add(station);
        panel.Children.Add(note);
        var result = await ShowEditorUntilSettledAsync(
            Text("LogEditFuelTitle", "Edit fill-up"), panel, Text("LogFuelDeleteTitle", "Delete this fill-up?"));
        if (result == ContentDialogResult.None)
        {
            return;
        }

        var app = Application.Current as App;
        var saved = result == ContentDialogResult.Secondary
            ? app?.TryDeleteFuelFill(selected.Id) == true
            : app?.TryUpdateFuelFill(selected.Id, new FuelFillDraft(
                AtHome(date.SelectedDate, time.SelectedTime, format.HomeZone),
                HistoryEntryValidation.Liters(Clean(volume), format.FuelVolume),
                Clean(price) is { } perUnit ? perUnit / format.FuelVolume.LitersPerUnit() : null,
                Clean(odometer),
                string.IsNullOrWhiteSpace(station.Text) ? null : station.Text.Trim(),
                string.IsNullOrWhiteSpace(note.Text) ? null : note.Text.Trim())) == true;
        Notice(saved
            ? (result == ContentDialogResult.Secondary
                ? Text("LogFuelDeleted", "Fill-up deleted.")
                : Text("LogFuelSaved", "Fill-up saved."))
            : Text("LogFuelSaveFailed", "The fill-up could not be saved."));
        if (saved)
        {
            HistoryRefreshRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    private async void OnAddMaintenanceClick(object sender, RoutedEventArgs e)
    {
        try
        {
            await RunDialogFlowOnceAsync(() => OnAddMaintenanceClickCoreAsync(sender, e));
        }
        catch (Exception exception)
        {
            AsyncFaults.Report("on-add-maintenance-click", exception,
                () => Notice(Text("LogActionFailed", "That did not finish. Nothing was changed. Details are in the log.")));
        }
    }

    private async Task OnAddMaintenanceClickCoreAsync(object sender, RoutedEventArgs e)
    {
        var now = DateTimeOffset.Now;
        var date = new DatePicker { Header = Text("LogMaintenanceDate", "Date"), SelectedDate = now };
        var kind = MaintenanceKindBox(MaintenanceKind.Service);
        var title = new TextBox { Header = Text("LogMaintenanceTitle", "Title"), MaxLength = 120 };
        var odometer = NumberBox(Text("LogMaintenanceOdometer", "Odometer (km)"), null, 0, 5_000_000);
        var cost = NumberBox(Text("LogMaintenanceCost", "Cost"), null, 0, 10_000_000);
        var note = new TextBox
        {
            Header = Text("LogMaintenanceNote", "Note"),
            MaxLength = 500,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap
        };
        var panel = new StackPanel { Spacing = 12 };
        panel.Children.Add(date);
        panel.Children.Add(kind);
        panel.Children.Add(title);
        panel.Children.Add(odometer);
        panel.Children.Add(cost);
        panel.Children.Add(note);
        if (!await ShowEditorAsync(Text("LogAddMaintenanceTitle", "Add maintenance"), panel, delete: false))
        {
            return;
        }

        var draft = new MaintenanceDraft(
            AtHome(date.SelectedDate, null, format.HomeZone),
            SelectedMaintenanceKind(kind),
            title.Text,
            Clean(odometer) is { } km ? (int?)Math.Round(km) : null,
            Clean(cost),
            string.IsNullOrWhiteSpace(note.Text) ? null : note.Text.Trim());
        var saved = (Application.Current as App)?.TryAddMaintenance(draft) == true;
        Notice(saved
            ? Text("LogMaintenanceSaved", "Maintenance saved.")
            : ValidationMessage(HistoryEntryValidation.Validate(draft, DateTimeOffset.Now)));
        if (saved)
        {
            HistoryRefreshRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    private async void OnEditMaintenanceClick(object sender, RoutedEventArgs e)
    {
        try
        {
            await RunDialogFlowOnceAsync(() => OnEditMaintenanceClickCoreAsync(sender, e));
        }
        catch (Exception exception)
        {
            AsyncFaults.Report("on-edit-maintenance-click", exception,
                () => Notice(Text("LogActionFailed", "That did not finish. Nothing was changed. Details are in the log.")));
        }
    }

    private async Task OnEditMaintenanceClickCoreAsync(object sender, RoutedEventArgs e)
    {
        var entries = context.Maintenance.OrderByDescending(entry => entry.Date)
            .Where(entry => entry.Id is not null).ToArray();
        if (entries.Length == 0)
        {
            Notice(Text("LogMaintenanceNone", "No maintenance entries are stored for this car."));
            return;
        }

        var picker = new ComboBox
        {
            Header = Text("LogMaintenancePick", "Maintenance"),
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        foreach (var entry in entries)
        {
            picker.Items.Add(entry.Date.ToLocalTime().ToString("d MMM yyyy", CultureInfo.CurrentCulture)
                + " · " + entry.Kind.Title() + " · " + entry.Title);
        }

        picker.SelectedIndex = 0;
        var chooser = new ContentDialog
        {
            XamlRoot = XamlRoot,
            RequestedTheme = ActualTheme,
            PrimaryButtonStyle = (Style)Application.Current.Resources["HisPrimaryButtonStyle"],
            CloseButtonStyle = (Style)Application.Current.Resources["HisOutlinedButtonStyle"],
            Title = Text("LogEditMaintenanceTitle", "Edit maintenance"),
            Content = picker,
            PrimaryButtonText = Text("LogEditContinue", "Continue"),
            CloseButtonText = Text("LogEditCancel", "Cancel"),
            DefaultButton = ContentDialogButton.Primary
        };
        if (await chooser.ShowAsync() != ContentDialogResult.Primary || picker.SelectedIndex < 0)
        {
            return;
        }

        var selected = entries[picker.SelectedIndex];
        var date = new DatePicker { Header = Text("LogMaintenanceDate", "Date"), SelectedDate = selected.Date.ToLocalTime() };
        var kind = MaintenanceKindBox(selected.Kind);
        var title = new TextBox
        {
            Header = Text("LogMaintenanceTitle", "Title"),
            Text = selected.Title,
            MaxLength = 120
        };
        var odometer = NumberBox(Text("LogMaintenanceOdometer", "Odometer (km)"), selected.OdometerKm, 0, 5_000_000);
        var cost = NumberBox(Text("LogMaintenanceCost", "Cost"), selected.Cost, 0, 10_000_000);
        var note = new TextBox
        {
            Header = Text("LogMaintenanceNote", "Note"),
            Text = selected.Note ?? string.Empty,
            MaxLength = 500,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap
        };
        var panel = new StackPanel { Spacing = 12 };
        panel.Children.Add(date);
        panel.Children.Add(kind);
        panel.Children.Add(title);
        panel.Children.Add(odometer);
        panel.Children.Add(cost);
        panel.Children.Add(note);
        var result = await ShowEditorUntilSettledAsync(
            Text("LogEditMaintenanceTitle", "Edit maintenance"), panel, Text("LogMaintenanceDeleteTitle", "Delete this maintenance entry?"));
        if (result == ContentDialogResult.None)
        {
            return;
        }

        var app = Application.Current as App;
        var saved = result == ContentDialogResult.Secondary
            ? app?.TryDeleteMaintenance(selected.Id!.Value) == true
            : app?.TryUpdateMaintenance(selected.Id!.Value, new MaintenanceDraft(
                AtHome(date.SelectedDate, null, format.HomeZone),
                SelectedMaintenanceKind(kind),
                title.Text,
                Clean(odometer) is { } km ? (int?)Math.Round(km) : null,
                Clean(cost),
                string.IsNullOrWhiteSpace(note.Text) ? null : note.Text.Trim())) == true;
        Notice(saved
            ? (result == ContentDialogResult.Secondary
                ? Text("LogMaintenanceDeleted", "Maintenance deleted.")
                : Text("LogMaintenanceSaved", "Maintenance saved."))
            : Text("LogMaintenanceSaveFailed", "The maintenance entry could not be saved."));
        if (saved)
        {
            HistoryRefreshRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    private ComboBox MaintenanceKindBox(MaintenanceKind selected)
    {
        var box = new ComboBox
        {
            Header = Text("LogMaintenanceKind", "Kind"),
            SelectedIndex = selected switch
            {
                MaintenanceKind.Repair => 1,
                MaintenanceKind.Inspection => 2,
                MaintenanceKind.Tyres => 3,
                MaintenanceKind.Other => 4,
                _ => 0
            }
        };
        box.Items.Add(Text("LogMaintenanceService", "Service"));
        box.Items.Add(Text("LogMaintenanceRepair", "Repair"));
        box.Items.Add(Text("LogMaintenanceInspection", "Inspection"));
        box.Items.Add(Text("LogMaintenanceTyres", "Tyres"));
        box.Items.Add(Text("LogMaintenanceOther", "Other"));
        return box;
    }

    private static MaintenanceKind SelectedMaintenanceKind(ComboBox box) => box.SelectedIndex switch
    {
        1 => MaintenanceKind.Repair,
        2 => MaintenanceKind.Inspection,
        3 => MaintenanceKind.Tyres,
        4 => MaintenanceKind.Other,
        _ => MaintenanceKind.Service
    };

    private async Task<bool> ShowEditorAsync(string title, UIElement content, bool delete)
    {
        _ = delete;
        return await ShowEditorResultAsync(title, content, allowDelete: false)
            == ContentDialogResult.Primary;
    }

    private async Task<ContentDialogResult> ShowEditorResultAsync(
        string title, UIElement content, bool allowDelete = true)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            RequestedTheme = ActualTheme,
            PrimaryButtonStyle = (Style)Application.Current.Resources["HisPrimaryButtonStyle"],
            CloseButtonStyle = (Style)Application.Current.Resources["HisOutlinedButtonStyle"],
            Title = title,
            Content = new ScrollViewer { Content = content, MaxHeight = 560 },
            PrimaryButtonText = Text("LogEditSave", "Save"),
            CloseButtonText = Text("LogEditCancel", "Cancel"),
            DefaultButton = ContentDialogButton.Primary
        };
        if (allowDelete)
        {
            dialog.SecondaryButtonText = Text("LogEditDelete", "Delete");
        }

        var result = await dialog.ShowAsync();
        // Release the fields so the same ones can be shown again with what was typed.
        ((ScrollViewer)dialog.Content).Content = null;
        return result;
    }

    /// <summary>Backing out of the delete confirmation returns to the editor, edits intact.</summary>
    private async Task<ContentDialogResult> ShowEditorUntilSettledAsync(
        string title, UIElement content, string deleteTitle)
    {
        while (true)
        {
            var result = await ShowEditorResultAsync(title, content);
            if (result != ContentDialogResult.Secondary || await ConfirmEntryDeleteAsync(deleteTitle))
            {
                return result;
            }
        }
    }

    /// <summary>Delete is a second dialog so one press in the editor cannot remove a record.</summary>
    private async Task<bool> ConfirmEntryDeleteAsync(string title)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            RequestedTheme = ActualTheme,
            PrimaryButtonStyle = (Style)Application.Current.Resources["HisPrimaryButtonStyle"],
            CloseButtonStyle = (Style)Application.Current.Resources["HisOutlinedButtonStyle"],
            Title = title,
            Content = Text("LogDeleteBody", "This cannot be undone."),
            PrimaryButtonText = Text("LogEditDelete", "Delete"),
            CloseButtonText = Text("LogEditCancel", "Cancel"),
            DefaultButton = ContentDialogButton.Close
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    private static string ValidationMessage(HistoryEditValidationCode code) =>
        HistoryEntryValidation.Message(code) ?? Text("LogEditFailed", "The entry could not be saved.");
}
