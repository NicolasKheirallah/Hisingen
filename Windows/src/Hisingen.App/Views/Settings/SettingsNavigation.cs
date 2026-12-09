using Hisingen.Domain;

namespace Hisingen.App.Views.Settings;

public enum SettingsPageId
{
    All,
    Accounts,
    Appearance,
    TabsAndCards,
    General,
    Electricity,
    Features,
    Notifications,
    PrivacyData,
    Updates
}

internal static class SettingsNavigation
{
    internal sealed record Destination(string Id, string? AliasTarget = null)
    {
        internal string Target => AliasTarget ?? Id;
    }

    internal sealed record Section(SettingsPageId Id, Func<string> ReadTitle, Func<string> ReadDescription, Destination[] Destinations)
    {
        internal string Title => ReadTitle();
        internal string Description => ReadDescription();
    }

    /// <summary>
    /// The ten macOS sections in their source order. The All row stays first in the sidebar; the
    /// nine grouped sections below mirror SettingsSection in the macOS app.
    /// </summary>
    internal static readonly Section[] Sections =
    [
        new(SettingsPageId.Accounts, () => SettingsPage.Text("Settings.Section.accounts", "Accounts"),
            () => Summary("account", "garage", "vehicleReferences"),
            [new("account"), new("garage"), new("vehicleReferences"), new("remoteAuthorization")]),
        new(SettingsPageId.Appearance, () => SettingsPage.Text("Settings.Section.appearance", "Appearance"),
            () => Summary("appearance", "vehicleAppearance", "menuBar"),
            [new("appearance"), new("vehicleAppearance"), new("menuBar"),
             new(SettingsCatalog.PanelId)]),
        new(SettingsPageId.TabsAndCards, () => SettingsPage.Text("Settings.Section.tabsAndCards", "Tabs & Cards"),
            () => Summary("tabLayout", SettingsCatalog.NowControlsId, SettingsCatalog.ChargingLayoutId),
            [new("tabLayout"), new(SettingsCatalog.NowControlsId),
             new(SettingsCatalog.ChargingLayoutId)]),
        new(SettingsPageId.General, () => SettingsPage.Text("Settings.Section.general", "General"),
            () => Summary("general"),
            [new("general")]),
        new(SettingsPageId.Electricity, () => SettingsPage.Text("Settings.Section.electricity", "Electricity"),
            () => Summary("homeCharging", "electricity", "plannerSettings"),
            [new("electricity"), new("gridTariff"), new("homeCharging"), new("electricitySupplier"),
             new("houseMeter"), new("plannerSettings")]),
        new(SettingsPageId.Features, () => SettingsPage.Text("Settings.Section.features", "Features"),
            () => Summary("vehicleData", "remoteFeatures", "automation"),
            [new("vehicleData"), new("remoteFeatures"), new(SettingsCatalog.VehicleCapabilitiesId),
             new("automation")]),
        new(SettingsPageId.Notifications, () => SettingsPage.Text("Settings.Section.notifications", "Notifications"),
            () => Summary("notifications", "plannerAlerts"),
            [new("notifications"), new("plannerAlerts")]),
        new(SettingsPageId.PrivacyData, () => SettingsPage.Text("Settings.Section.privacyData", "Privacy & data"),
            () => Summary("privacy", "localData", "backup"),
            [new("privacy"), new("localData"), new("backup")]),
        new(SettingsPageId.Updates, () => SettingsPage.Text("Settings.Section.updates", "Updates"),
            () => Summary("updates", "diagnostics"),
            [new("updates"), new("diagnostics")])
    ];

    /// <summary>Every destination in catalog order, mirroring the source sidebar's All section.</summary>
    internal static readonly Section All = new(
        SettingsPageId.All,
        () => SettingsPage.Text("Settings.Section.all", "All"),
        () => SettingsPage.Text("Settings.Section.allDescription", "Every destination in one list"),
        [.. SettingsCatalog.All.Select(destination => new Destination(destination.StableId))]);

    internal static Section FindSection(SettingsPageId id) =>
        id == SettingsPageId.All ? All : Sections.Single(section => section.Id == id);

    internal static SettingsRow[] NavigationRows() =>
        [new(All.Title, All.Id), .. Sections.Select(section => new SettingsRow(section.Title, section.Id))];

    internal static SettingsRow? Resolve(string id)
    {
        foreach (var section in Sections)
        {
            var destination = section.Destinations.FirstOrDefault(entry => entry.Id == id);
            if (destination is not null)
            {
                return new SettingsRow(section.Title, section.Id, destination.Target);
            }
        }

        return null;
    }

    internal static IEnumerable<SettingsRow> Search(
        Section section, string? query, bool signedIn, IReadOnlySet<string> features)
    {
        foreach (var target in section.Destinations.GroupBy(destination => destination.Target))
        {
            var main = SettingsCatalog.Find(target.Key);
            if (main is null)
            {
                continue;
            }

            if (!CanShow(main, signedIn, features))
            {
                continue;
            }

            var candidates = target.Select(destination => SettingsCatalog.Find(destination.Id)).OfType<SettingsDestination>();
            var label = Label(main);
            var alternatives = main.StableId == "notifications"
                ? SettingsPage.Text("Settings.Notifications.Test", "Send test notification…")
                : string.Empty;
            var localized = main with { LabelKey = $"{label} {alternatives}" };
            if (SettingsSearch.Search(query, candidates.Append(localized).ToArray(), section.Title).Count > 0)
            {
                yield return new SettingsRow(label, section.Id, target.Key);
            }
        }
    }

    /// <summary>
    /// Applies the account and feature prerequisite from the catalog. The account destination
    /// stays reachable while signed out because it is where sign-in starts. Charging Planner owns
    /// the feature switch that reveals it, so it cannot itself be gated on that feature.
    /// </summary>
    internal static bool CanShow(
        SettingsDestination destination, bool signedIn, IReadOnlySet<string> features) =>
        destination.StableId is "account" or "plannerSettings"
        || SettingsCatalog.Visible(new[] { destination }, signedIn, features).Count > 0;

    internal static string Label(SettingsDestination destination) => destination.StableId == "electricitySupplier"
        ? SettingsPage.Text("Settings.Electricity.Tibber", "Tibber")
        : SettingsPage.Text($"Settings.{destination.StableId}.Label", destination.LabelKey);

    private static string Summary(params string[] ids) => string.Join(" · ", ids
        .Select(SettingsCatalog.Find)
        .OfType<SettingsDestination>()
        .Select(Label));
}
