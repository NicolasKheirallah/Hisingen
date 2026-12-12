using Hisingen.App.Platform;
using Hisingen.Domain;
using Hisingen.Persistence.Preferences;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace Hisingen.App.Views.Settings;

/// <summary>
/// Small native controls shared by the Settings sections. Everything is built in code so a
/// section can be rebuilt from a store without a XAML page and without keeping view state alive.
/// Copy always comes from a resource key first, with an English fallback matching the rest of
/// the Windows settings surface.
/// </summary>
internal static class SettingsUi
{
    public static string Loc(string key, string fallback) => SettingsPage.Text(key, fallback);

    public static Style? Res(string key) =>
        Application.Current.Resources.TryGetValue(key, out var value) ? value as Style : null;

    public static TextBlock Label(string text, string styleKey = "HisBodyTextStyle", bool muted = false)
    {
        var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
        if (Res(styleKey) is { } style)
        {
            block.Style = style;
        }

        if (muted && Application.Current.Resources.TryGetValue("HisingenMutedBrush", out var brush)
            && brush is Brush mutedBrush)
        {
            block.Foreground = mutedBrush;
        }

        return block;
    }

    public static TextBlock HeadingOrLabel(string text) => Label(text, "HisBodyTextStyle");

    public static TextBlock Error(string text)
    {
        var block = Label(text, "HisLabelTextStyle");
        block.Visibility = Visibility.Collapsed;
        AutomationProperties.SetLiveSetting(block, AutomationLiveSetting.Polite);
        return block;
    }

    /// <summary>
    /// Settings rows: each <see cref="Row"/> sits in its own band with a hairline beneath it.
    /// Other content (a failure line, a notice) is added as it is.
    /// </summary>
    public static StackPanel Rows(params UIElement[] rows)
    {
        var panel = new StackPanel { Spacing = 0 };
        foreach (var row in rows)
        {
            if (row is Grid)
            {
                panel.Children.Add(new Border { Padding = new Thickness(0, 14, 0, 14), Child = row });
                panel.Children.Add(new Rectangle { Style = Res("HisHairline") });
            }
            else
            {
                panel.Children.Add(row);
            }
        }

        return panel;
    }

    /// <summary>Name and note on the left, the native control on the right.</summary>
    public static Grid Row(string label, FrameworkElement control, string? note = null)
    {
        var text = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(Label(label));
        if (note is not null)
        {
            text.Children.Add(Label(note, "HisLabelTextStyle", muted: true));
        }

        var grid = new Grid { ColumnSpacing = 16 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        control.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(control, 1);
        grid.Children.Add(text);
        grid.Children.Add(control);
        return grid;
    }

    /// <summary>A full-width label and explanation for a row that has no control on the right.</summary>
    public static Grid Explained(string label, string note)
    {
        var text = new StackPanel { Spacing = 2 };
        text.Children.Add(Label(label));
        text.Children.Add(Label(note, "HisLabelTextStyle", muted: true));
        var grid = new Grid();
        grid.Children.Add(text);
        return grid;
    }

    /// <summary>
    /// Asks before an action that removes something. Cancel is the default, so Enter and Escape
    /// both keep it. A dialog that cannot open counts as a refusal.
    /// </summary>
    public static async Task<bool> ConfirmAsync(XamlRoot? root, string title, string body, string confirm)
    {
        if (root is null)
        {
            return false;
        }

        try
        {
            var dialog = new ContentDialog
            {
                XamlRoot = root,
                PrimaryButtonStyle = (Style)Application.Current.Resources["HisPrimaryButtonStyle"],
                CloseButtonStyle = (Style)Application.Current.Resources["HisOutlinedButtonStyle"],
                Title = title,
                Content = Label(body),
                PrimaryButtonText = confirm,
                CloseButtonText = Loc("Settings.Common.Cancel", "Cancel"),
                DefaultButton = ContentDialogButton.Close
            };
            DialogTheme.Apply(dialog);
            return await dialog.ShowAsync() == ContentDialogResult.Primary;
        }
        catch (Exception exception)
        {
            Platform.StartupLog.Write("settings-confirm-dialog", exception);
            return false;
        }
    }

    public static StackPanel Stack(params UIElement[] children)
    {
        var panel = new StackPanel { Spacing = 6 };
        foreach (var child in children)
        {
            panel.Children.Add(child);
        }

        return panel;
    }

    public static Button Button(string caption, string help)
    {
        var button = new Button { Content = caption, Style = Res("HisOutlinedButtonStyle") };
        AutomationProperties.SetName(button, caption);
        AutomationProperties.SetHelpText(button, help);
        return button;
    }

    public static TextBox TextBox(string name, string value, double minWidth = 160)
    {
        var box = new Microsoft.UI.Xaml.Controls.TextBox { Text = value, MinWidth = minWidth };
        AutomationProperties.SetName(box, name);
        return box;
    }

    public static PasswordBox Password(string name)
    {
        var box = new Microsoft.UI.Xaml.Controls.PasswordBox { MinWidth = 160 };
        AutomationProperties.SetName(box, name);
        return box;
    }

    public static ToggleSwitch Toggle(string name, bool on, string? help = null)
    {
        var toggle = new ToggleSwitch { IsOn = on };
        AutomationProperties.SetName(toggle, name);
        if (help is not null)
        {
            AutomationProperties.SetHelpText(toggle, help);
        }

        return toggle;
    }

    public static ComboBox Choice<T>(string name, IReadOnlyList<(string Label, T Value)> options, T current)
        where T : notnull
    {
        var combo = new ComboBox { MinWidth = 200 };
        AutomationProperties.SetName(combo, name);
        var index = 0;
        for (var item = 0; item < options.Count; item++)
        {
            combo.Items.Add(new ComboBoxItem { Content = options[item].Label, Tag = options[item].Value });
            if (EqualityComparer<T>.Default.Equals(options[item].Value, current))
            {
                index = item;
            }
        }

        combo.SelectedIndex = combo.Items.Count == 0 ? -1 : index;
        return combo;
    }

    public static T? Selected<T>(ComboBox combo) =>
        combo.SelectedItem is ComboBoxItem { Tag: T value } ? value : default;

    /// <summary>A single-line, culture-aware decimal field with an inline error label.</summary>
    public static (TextBox Field, TextBlock Error) Number(
        string name, string value, Func<string, bool> validate, string errorText)
    {
        var field = TextBox(name, value);
        var error = Error(errorText);
        void Commit()
        {
            error.Visibility = validate(field.Text) ? Visibility.Collapsed : Visibility.Visible;
        }

        field.LostFocus += (_, _) => Commit();
        field.KeyDown += (_, args) =>
        {
            if (args.Key == Windows.System.VirtualKey.Enter)
            {
                Commit();
                args.Handled = true;
            }
        };

        return (field, error);
    }

    /// <summary>
    /// Reads a typed decimal. A dot is accepted as the decimal mark even where the culture groups
    /// thousands with a dot, so "1.5" is never read as 15; grouping is accepted only when the
    /// culture's decimal and group marks differ and the plain forms did not parse.
    /// </summary>
    public static bool TryDecimal(string? text, out double value)
    {
        var culture = System.Globalization.CultureInfo.CurrentCulture;
        var trimmed = text?.Trim();
        value = 0;
        if (string.IsNullOrEmpty(trimmed))
        {
            return false;
        }

        // "." and "," are each either the culture's decimal mark or the other one. The other one
        // is a thousands separator only when the digits are grouped in threes; a lone one that is
        // not grouped that way is read as a decimal mark ("1.5" in de-DE, "1,5" in en-US).
        var format = culture.NumberFormat;
        var decimalMark = format.NumberDecimalSeparator;
        var other = decimalMark == "," ? "." : ",";
        if (trimmed.Contains(other, StringComparison.Ordinal))
        {
            var grouped = format.NumberGroupSeparator == other
                && System.Text.RegularExpressions.Regex.IsMatch(
                    trimmed,
                    @"^[+-]?[1-9][0-9]{0,2}(" + System.Text.RegularExpressions.Regex.Escape(other)
                        + @"[0-9]{3})+(" + System.Text.RegularExpressions.Regex.Escape(decimalMark) + @"[0-9]*)?$");
            if (!grouped)
            {
                if (trimmed.Contains(decimalMark, StringComparison.Ordinal)
                    || trimmed.IndexOf(other, StringComparison.Ordinal)
                        != trimmed.LastIndexOf(other, StringComparison.Ordinal))
                {
                    return false;
                }

                trimmed = trimmed.Replace(other, decimalMark, StringComparison.Ordinal);
            }
        }

        return double.TryParse(trimmed, System.Globalization.NumberStyles.Number, culture, out value)
            && double.IsFinite(value);
    }

    public static string Format(double value) =>
        value.ToString("0.##", System.Globalization.CultureInfo.CurrentCulture);

    public static string AccountDisplayName(
        PreferencesStore preferences,
        string provider,
        string accountId)
    {
        var providerName = string.IsNullOrWhiteSpace(provider)
            ? Loc("Settings.Account.HiddenIdentifier", "Connected account")
            : provider.Trim();
        if (!preferences.Get(PreferenceKeys.PrivacyRedactionEnabled))
        {
            return string.IsNullOrWhiteSpace(accountId)
                ? providerName
                : providerName + " · " + accountId.Trim();
        }

        return providerName + " · " + Loc(
                "Settings.Account.HiddenIdentifier", "Connected account")
            + " · " + FunctionalUxPresentation.RedactedAccountDiscriminator(
                providerName, accountId);
    }

    /// <summary>
    /// A host action stays pending until its original operation answers. The ten-second mark only
    /// updates status; it never releases the panel's action lock or turns an uncertain outcome
    /// into success.
    /// </summary>
    public static async Task<SettingsActionResult> AwaitResult(
        TaskCompletionSource<SettingsActionResult> completion,
        Action<string>? stillPending = null) =>
        await FunctionalUxPresentation.AwaitSettingsOperation(
            completion.Task,
            TimeSpan.FromSeconds(10),
            () => stillPending?.Invoke(
                Loc("Settings.Action.Pending",
                    "The action is taking longer than expected. Check its status before trying again.")));

    public static async Task<string?> AwaitNullable(
        TaskCompletionSource<string?> completion,
        Action<string>? stillPending = null) =>
        await FunctionalUxPresentation.AwaitSettingsOperation(
            completion.Task,
            TimeSpan.FromSeconds(10),
            () => stillPending?.Invoke(
                Loc("Settings.Action.Pending",
                    "The action is taking longer than expected. Check its status before trying again.")));
}
