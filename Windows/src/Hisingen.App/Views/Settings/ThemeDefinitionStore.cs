using System.Text.Json;
using System.Text.Json.Serialization;
using Hisingen.Domain;
using Hisingen.Persistence.Preferences;

namespace Hisingen.App.Views.Settings;

/// <summary>
/// Reader-made themes, mirrored in the same preferences key as the macOS store. This is a view
/// service, not a persistence project change: it only reads and writes one JSON preference and
/// validates every colour with the domain contrast contracts before a definition is accepted.
/// A malformed archive degrades to an empty list; it never produces a fabricated palette.
/// </summary>
public sealed class ThemeDefinitionStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly PreferencesStore preferences;

    public ThemeDefinitionStore(PreferencesStore preferences)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        this.preferences = preferences;
    }

    public event Action? Changed;

    public IReadOnlyList<CustomThemeDefinition> All()
    {
        var raw = preferences.Get(SettingsPreferences.CustomThemes);
        if (string.IsNullOrWhiteSpace(raw) || raw == "[]")
        {
            return [];
        }

        try
        {
            var items = JsonSerializer.Deserialize<List<ThemeDto>>(raw, Options) ?? [];
            return items
                .Where(item => IsValid(item))
                .GroupBy(item => item.Id!, StringComparer.Ordinal)
                .Select(group => group.First())
                .Select(item => new CustomThemeDefinition(
                    item.Id!, item.Name!, item.AccentHex!, item.LightBackgroundHex!, item.DarkBackgroundHex!))
                .OrderBy(definition => definition.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToArray();
        }
        catch (JsonException)
        {
            return [];
        }
    }

    public CustomThemeDefinition? Find(string id)
    {
        var match = All().FirstOrDefault(definition =>
            string.Equals(definition.Id, id, StringComparison.Ordinal));
        return string.Equals(match.Id, id, StringComparison.Ordinal) ? match : null;
    }

    /// <summary>Saves a new or replaced definition. Returns false without writing on bad input.</summary>
    public bool Save(CustomThemeDefinition definition)
    {
        if (!IsValid(definition))
        {
            return false;
        }

        var list = All().Where(item => item.Id != definition.Id).ToList();
        list.Add(definition);
        return Write(list);
    }

    /// <summary>
    /// Removes a definition and clears selections that named it, so no scope keeps pointing at
    /// a palette that no longer exists.
    /// </summary>
    public bool Delete(string id)
    {
        var list = All();
        if (list.All(definition => definition.Id != id))
        {
            return false;
        }

        var raw = ThemeSelection.ForCustom(id).RawId;
        if (string.Equals(preferences.Get(PreferenceKeys.AppTheme), raw, StringComparison.Ordinal))
        {
            preferences.Set(PreferenceKeys.AppTheme, ThemeCatalog.SourceId(ThemeId.Hisingen));
        }

        foreach (var key in preferences.Keys(PreferenceScope.Global)
                     .Where(key => key.StartsWith("theme_for_", StringComparison.Ordinal)).ToArray())
        {
            var descriptor = new PreferenceDescriptor<string>(key, string.Empty, value => value,
                transferable: true);
            if (string.Equals(preferences.Get(descriptor), raw, StringComparison.Ordinal))
            {
                preferences.Set(descriptor, string.Empty);
            }
        }

        // Write raises Changed once the list no longer holds the theme.
        return Write(list.Where(definition => definition.Id != id).ToList());
    }

    public static bool IsValid(CustomThemeDefinition definition) =>
        !string.IsNullOrWhiteSpace(definition.Id)
        && !string.IsNullOrWhiteSpace(definition.Name)
        && definition.Name.Trim().Length <= 60
        && ThemeRgb.TryFromHex(definition.AccentHex, out _)
        && ThemeRgb.TryFromHex(definition.LightBackgroundHex, out _)
        && ThemeRgb.TryFromHex(definition.DarkBackgroundHex, out _);

    /// <summary>Readable-verdict note for the editor: the domain resolves a palette until its text
    /// clears the contrast floor, so a pick can be accepted but still adjusted.</summary>
    public static string ContrastNote(CustomThemeDefinition definition)
    {
        if (!IsValid(definition))
        {
            return SettingsUi.Loc("Settings.Appearance.ContrastInvalid",
                "Enter a name and three #RRGGBB colours.");
        }

        var colors = CustomThemeColors.Resolve(definition);
        var tokens = colors.ToTokens();
        var light = ThemeContrast.Ratio(tokens.InkLight, tokens.CanvasLight);
        var dark = ThemeContrast.Ratio(tokens.InkDark, tokens.CanvasDark);
        var text = SettingsUi.Loc("Settings.Appearance.ContrastNote",
            "Text contrast: light {0}:1, dark {1}:1. The editor keeps text at or above {2}:1.");
        return string.Format(System.Globalization.CultureInfo.CurrentCulture, text,
            light.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture),
            dark.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture),
            ThemeContrast.TextFloor.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture));
    }

    private bool Write(IReadOnlyList<CustomThemeDefinition> list)
    {
        var payload = JsonSerializer.Serialize(list.Select(definition => new ThemeDto
        {
            Id = definition.Id,
            Name = definition.Name.Trim(),
            AccentHex = definition.AccentHex,
            LightBackgroundHex = definition.LightBackgroundHex,
            DarkBackgroundHex = definition.DarkBackgroundHex
        }));
        preferences.Set(SettingsPreferences.CustomThemes, payload);
        Changed?.Invoke();
        return true;
    }

    private static bool IsValid(ThemeDto dto) =>
        dto.Id is { Length: > 0 }
        && dto.Name is { Length: > 0 }
        && ThemeRgb.TryFromHex(dto.AccentHex, out _)
        && ThemeRgb.TryFromHex(dto.LightBackgroundHex, out _)
        && ThemeRgb.TryFromHex(dto.DarkBackgroundHex, out _);

    private sealed class ThemeDto
    {
        [JsonPropertyName("id")]
        public string? Id { get; set; }

        [JsonPropertyName("name")]
        public string? Name { get; set; }

        [JsonPropertyName("accentHex")]
        public string? AccentHex { get; set; }

        [JsonPropertyName("lightBackgroundHex")]
        public string? LightBackgroundHex { get; set; }

        [JsonPropertyName("darkBackgroundHex")]
        public string? DarkBackgroundHex { get; set; }
    }
}
