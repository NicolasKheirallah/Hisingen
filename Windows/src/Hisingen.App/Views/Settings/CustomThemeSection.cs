using Hisingen.App.Platform;
using Hisingen.Domain;
using Hisingen.Persistence.Preferences;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace Hisingen.App.Views.Settings;

/// <summary>The custom theme editor: a name, three picked colours, both appearances and the
/// domain contrast verdict. Saving writes one entry to <see cref="ThemeDefinitionStore"/> and
/// selects it; deleting removes it and clears any selection that named it. Runtime palette
/// application stays with the host, which receives <see cref="Saved"/> as its cue to re-read
/// the selection.
/// </summary>
internal sealed class CustomThemeSection
{
    private readonly PreferencesStore preferences;
    private readonly ThemeDefinitionStore store;
    private readonly TextBlock note;
    private readonly Border lightPreview;
    private readonly Border darkPreview;
    private readonly TextBlock lightText;
    private readonly TextBlock darkText;
    private readonly TextBox name;
    private readonly TextBox accentHex;
    private readonly TextBox lightHex;
    private readonly TextBox darkHex;
    private readonly ComboBox selection;
    private readonly Button delete;
    private readonly Expander editorExpander;
    private CustomThemeDefinition editing;

    public CustomThemeSection(PreferencesStore preferences)
    {
        this.preferences = preferences;
        store = new ThemeDefinitionStore(preferences);
        store.Changed += () => RefreshChoices();

        editing = CustomThemeDefinition.Blank(
            SettingsUi.Loc("Settings.Appearance.NewTheme", "New theme"));

        name = SettingsUi.TextBox(
            SettingsUi.Loc("Settings.Appearance.ThemeName", "Theme name"), editing.Name);
        name.MaxLength = 60;
        accentHex = SettingsUi.TextBox(
            SettingsUi.Loc("Settings.Appearance.Accent", "Accent colour"), editing.AccentHex);
        lightHex = SettingsUi.TextBox(
            SettingsUi.Loc("Settings.Appearance.LightBackground", "Light background"), editing.LightBackgroundHex);
        darkHex = SettingsUi.TextBox(
            SettingsUi.Loc("Settings.Appearance.DarkBackground", "Dark background"), editing.DarkBackgroundHex);

        var accentPicker = Picker(editing.AccentHex, value => Copy(value, accentHex));
        var lightPicker = Picker(editing.LightBackgroundHex, value => Copy(value, lightHex));
        var darkPicker = Picker(editing.DarkBackgroundHex, value => Copy(value, darkHex));

        foreach (var (box, picker) in new[]
        {
            (accentHex, accentPicker), (lightHex, lightPicker), (darkHex, darkPicker)
        })
        {
            box.LostFocus += (_, _) =>
            {
                if (ThemeRgb.TryFromHex(box.Text, out var parsed))
                {
                    picker.Color = ToColor(parsed);
                }

                RefreshPreview();
            };
        }

        lightText = SettingsUi.Label(
            SettingsUi.Loc("Settings.Appearance.PreviewText", "Aa · Sample card"),
            "HisBodyTextStyle");
        darkText = SettingsUi.Label(
            SettingsUi.Loc("Settings.Appearance.PreviewText", "Aa · Sample card"),
            "HisBodyTextStyle");
        lightPreview = new Border { Padding = new Thickness(16), MinHeight = 64, Child = lightText };
        darkPreview = new Border { Padding = new Thickness(16), MinHeight = 64, Child = darkText };

        note = SettingsUi.Label(string.Empty, "HisLabelTextStyle", muted: true);
        AutomationProperties.SetLiveSetting(note, AutomationLiveSetting.Polite);

        var save = SettingsUi.Button(
            SettingsUi.Loc("Settings.Appearance.SaveTheme", "Save theme"),
            SettingsUi.Loc("Settings.Appearance.SaveThemeHelp", "Store this theme and select it."));
        save.Click += (_, _) => SaveTheme();
        delete = SettingsUi.Button(
            SettingsUi.Loc("Settings.Appearance.DeleteTheme", "Delete theme"),
            SettingsUi.Loc("Settings.Appearance.DeleteThemeHelp", "Remove the saved theme."));
        delete.Click += (_, _) => AsyncFaults.FireAndForget("custom-theme-delete", DeleteThemeAsync);

        selection = new ComboBox { MinWidth = 220 };
        AutomationProperties.SetName(selection,
            SettingsUi.Loc("Settings.Appearance.Theme", "Theme"));
        RefreshChoices();

        var previews = new Grid { ColumnSpacing = 12 };
        previews.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        previews.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(lightPreview, 0);
        Grid.SetColumn(darkPreview, 1);
        previews.Children.Add(lightPreview);
        previews.Children.Add(darkPreview);

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Children = { save, delete }
        };

        var editor = new StackPanel { Spacing = 16 };
        editor.Children.Add(Field(
            SettingsUi.Loc("Settings.Appearance.ThemeName", "Theme name"), name));
        editor.Children.Add(ColourField(
            SettingsUi.Loc("Settings.Appearance.Accent", "Accent colour"), accentHex, accentPicker));
        editor.Children.Add(ColourField(
            SettingsUi.Loc("Settings.Appearance.LightBackground", "Light background"),
            lightHex, lightPicker));
        editor.Children.Add(ColourField(
            SettingsUi.Loc("Settings.Appearance.DarkBackground", "Dark background"),
            darkHex, darkPicker));
        editor.Children.Add(previews);
        editor.Children.Add(note);
        editor.Children.Add(actions);
        editor.Children.Add(SettingsUi.Label(
            SettingsUi.Loc("Settings.Appearance.EditorNote",
                "Colours are adjusted when needed so text stays readable in both appearances."),
            "HisLabelTextStyle", muted: true));

        editorExpander = new Expander
        {
            Header = new StackPanel
            {
                Spacing = 2,
                Children =
                {
                    SettingsUi.Label(
                        SettingsUi.Loc("Settings.Appearance.CustomTheme", "Custom theme")),
                    SettingsUi.Label(
                        SettingsUi.Loc("Settings.Appearance.CustomThemeNote",
                            "Create a palette, or edit the theme selected above."),
                        "HisLabelTextStyle", muted: true)
                }
            },
            Content = editor,
            IsExpanded = HasCustomThemeSelected()
        };

        Content = SettingsUi.Rows(
            SettingsUi.Row(
                SettingsUi.Loc("Settings.Appearance.Theme", "Theme"), selection,
                SettingsUi.Loc("Settings.Appearance.ThemeNote",
                    "Shipped palettes and themes saved on this machine.")),
            editorExpander);

        // The header is a stack of two lines, which gives the expander no name of its own.
        AutomationProperties.SetName(editorExpander,
            SettingsUi.Loc("Settings.Appearance.CustomTheme", "Custom theme"));
        AutomationProperties.SetHelpText(editorExpander,
            SettingsUi.Loc("Settings.Appearance.CustomThemeNote",
                "Create a palette, or edit the theme selected above."));
        RefreshPreview();

        // A colour chosen in the picker lands in its hex box as text; the preview follows every
        // change to the three colours, not only the boxes that lose focus.
        foreach (var box in new[] { accentHex, lightHex, darkHex })
        {
            box.TextChanged += (_, _) => RefreshPreview();
        }
    }

    private bool HasCustomThemeSelected() =>
        ThemeCatalog.ResolveSelection(preferences.Get(PreferenceKeys.AppTheme))?.CustomId is not null;

    /// <summary>A label above its control, so a wide editor does not leave the two ends far apart.</summary>
    private static FrameworkElement Field(string label, FrameworkElement control)
    {
        control.HorizontalAlignment = HorizontalAlignment.Stretch;
        var field = new StackPanel { Spacing = 4 };
        field.Children.Add(SettingsUi.Label(label, "HisLabelTextStyle", muted: true));
        field.Children.Add(control);
        return field;
    }

    /// <summary>The hex value with a live swatch; the colour plane opens only when asked for.</summary>
    private static FrameworkElement ColourField(string label, TextBox box, ColorPicker picker)
    {
        var swatch = new Border
        {
            Width = 28,
            Height = 28,
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center
        };
        if (Application.Current.Resources.TryGetValue("HisingenHairlineBrush", out var border)
            && border is Brush borderBrush)
        {
            swatch.BorderBrush = borderBrush;
        }

        void Paint()
        {
            if (ThemeRgb.TryFromHex(box.Text, out var parsed))
            {
                swatch.Background = Brush(parsed);
            }
        }

        Paint();
        box.TextChanged += (_, _) => Paint();
        picker.ColorChanged += (_, args) => swatch.Background = new SolidColorBrush(args.NewColor);

        var pick = SettingsUi.Button(
            SettingsUi.Loc("Settings.Appearance.PickColour", "Pick…"),
            SettingsUi.Loc("Settings.Appearance.PickColourHelp", "Open the colour picker."));
        AutomationProperties.SetName(pick, SettingsUi.Loc("Settings.Appearance.PickColour", "Pick…")
            + " · " + label);
        AutomationProperties.SetName(picker, label);
        pick.Flyout = new Flyout { Content = new StackPanel { Spacing = 8, Children = { picker } } };

        var row = new Grid { ColumnSpacing = 8 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(swatch);
        Grid.SetColumn(swatch, 0);
        row.Children.Add(box);
        Grid.SetColumn(box, 1);
        row.Children.Add(pick);
        Grid.SetColumn(pick, 2);
        return Field(label, row);
    }

    public event Action? Saved;

    public UIElement Content { get; }

    private static ColorPicker Picker(string hex, Action<Color> onChanged)
    {
        var picker = new ColorPicker();
        if (ThemeRgb.TryFromHex(hex, out var parsed))
        {
            picker.Color = ToColor(parsed);
        }

        picker.ColorChanged += (_, args) => onChanged(args.NewColor);
        return picker;
    }

    private static void Copy(Color color, TextBox box)
    {
        var hex = new ThemeRgb(color.R, color.G, color.B).Hex;
        box.Text = hex;
    }

    private static Color ToColor(ThemeRgb value) => new()
    {
        A = 255,
        R = (byte)Math.Round(value.R * 255, MidpointRounding.AwayFromZero),
        G = (byte)Math.Round(value.G * 255, MidpointRounding.AwayFromZero),
        B = (byte)Math.Round(value.B * 255, MidpointRounding.AwayFromZero)
    };

    private static Brush Brush(ThemeRgb value) =>
        new SolidColorBrush(ToColor(value));

    private void RefreshChoices()
    {
        var selected = preferences.Get(PreferenceKeys.AppTheme);
        selection.SelectionChanged -= OnSelectionChanged;
        selection.Items.Clear();
        var index = 0;
        foreach (var palette in ThemeCatalog.All)
        {
            var id = ThemeCatalog.SourceId(palette);
            selection.Items.Add(new ComboBoxItem
            {
                Content = SplitName(palette.ToString()),
                Tag = id
            });
            if (string.Equals(selected, id, StringComparison.Ordinal))
            {
                selection.SelectedIndex = index;
            }

            index++;
        }

        foreach (var definition in store.All())
        {
            var id = ThemeSelection.ForCustom(definition.Id).RawId;
            selection.Items.Add(new ComboBoxItem { Content = definition.Name, Tag = id });
            if (string.Equals(selected, id, StringComparison.Ordinal))
            {
                selection.SelectedIndex = index;
            }

            index++;
        }

        if (selection.SelectedIndex < 0 && selection.Items.Count > 0)
        {
            selection.SelectedIndex = 0;
        }

        selection.SelectionChanged += OnSelectionChanged;
        delete.IsEnabled = store.Find(editing.Id) is not null;
    }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs args)
    {
        if (selection.SelectedItem is not ComboBoxItem { Tag: string id })
        {
            return;
        }

        preferences.Set(PreferenceKeys.AppTheme, id);
        if (ThemeCatalog.ResolveSelection(id)?.CustomId is { } customId
            && store.Find(customId) is { } definition)
        {
            Load(definition);
        }

        Saved?.Invoke();
    }

    private void Load(CustomThemeDefinition definition)
    {
        editing = definition;
        name.Text = definition.Name;
        accentHex.Text = definition.AccentHex;
        lightHex.Text = definition.LightBackgroundHex;
        darkHex.Text = definition.DarkBackgroundHex;
        delete.IsEnabled = true;
        editorExpander.IsExpanded = true;
        RefreshPreview();
    }

    private void SaveTheme()
    {
        var definition = editing with
        {
            Name = name.Text.Trim(),
            AccentHex = accentHex.Text.Trim(),
            LightBackgroundHex = lightHex.Text.Trim(),
            DarkBackgroundHex = darkHex.Text.Trim()
        };
        if (!ThemeDefinitionStore.IsValid(definition))
        {
            note.Text = ThemeDefinitionStore.ContrastNote(definition);
            return;
        }

        if (!store.Save(definition))
        {
            note.Text = SettingsUi.Loc("Settings.Appearance.SaveFailed", "The theme could not be saved.");
            return;
        }

        Load(definition);
        preferences.Set(PreferenceKeys.AppTheme, ThemeSelection.ForCustom(definition.Id).RawId);
        // The store raised Changed before the selection moved to this theme, so the list is
        // rebuilt again to show it chosen.
        RefreshChoices();
        note.Text = ThemeDefinitionStore.ContrastNote(definition);
        Saved?.Invoke();
    }

    private async Task DeleteThemeAsync()
    {
        var doomed = editing;
        if (store.Find(doomed.Id) is null)
        {
            return;
        }

        delete.IsEnabled = false;
        if (!await ConfirmDeleteAsync(doomed.Name))
        {
            delete.IsEnabled = store.Find(editing.Id) is not null;
            return;
        }

        if (!store.Delete(doomed.Id))
        {
            delete.IsEnabled = store.Find(editing.Id) is not null;
            return;
        }

        editing = CustomThemeDefinition.Blank(
            SettingsUi.Loc("Settings.Appearance.NewTheme", "New theme"));
        name.Text = editing.Name;
        accentHex.Text = editing.AccentHex;
        lightHex.Text = editing.LightBackgroundHex;
        darkHex.Text = editing.DarkBackgroundHex;
        delete.IsEnabled = false;
        RefreshPreview();
        note.Text = SettingsUi.Loc("Settings.Appearance.Deleted", "Theme deleted.");
        Saved?.Invoke();
    }

    /// <summary>
    /// Deleting a theme also clears every choice that named it, so it asks first. The dialog
    /// defaults to Cancel, and one that cannot open deletes nothing.
    /// </summary>
    private async Task<bool> ConfirmDeleteAsync(string themeName)
    {
        if (delete.XamlRoot is not { } root)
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
                Title = SettingsUi.Loc("Settings.Appearance.DeleteThemeTitle", "Delete this theme?"),
                Content = SettingsUi.Label(
                    themeName + Environment.NewLine
                    + SettingsUi.Loc("Settings.Appearance.DeleteThemeBody",
                        "Cars and brands that use it fall back to their next theme. This cannot be undone.")),
                PrimaryButtonText = SettingsUi.Loc("Settings.Appearance.DeleteTheme", "Delete theme"),
                CloseButtonText = SettingsUi.Loc("Settings.Common.Cancel", "Cancel"),
                DefaultButton = ContentDialogButton.Close
            };
            DialogTheme.Apply(dialog);
            return await dialog.ShowAsync() == ContentDialogResult.Primary;
        }
        catch (Exception exception)
        {
            StartupLog.Write("custom-theme-delete-dialog", exception);
            return false;
        }
    }

    private void RefreshPreview()
    {
        var definition = editing with
        {
            Name = name.Text.Trim(),
            AccentHex = accentHex.Text.Trim(),
            LightBackgroundHex = lightHex.Text.Trim(),
            DarkBackgroundHex = darkHex.Text.Trim()
        };
        note.Text = ThemeDefinitionStore.ContrastNote(definition);
        if (!ThemeDefinitionStore.IsValid(definition))
        {
            return;
        }

        var tokens = CustomThemeColors.Resolve(definition).ToTokens();
        lightPreview.Background = Brush(tokens.CanvasLight);
        darkPreview.Background = Brush(tokens.CanvasDark);
        lightText.Foreground = Brush(tokens.InkLight);
        darkText.Foreground = Brush(tokens.InkDark);
    }

    private static string SplitName(string value) =>
        string.Concat(value.Select((letter, index) =>
            index > 0 && char.IsUpper(letter) ? " " + letter : letter.ToString()));
}
