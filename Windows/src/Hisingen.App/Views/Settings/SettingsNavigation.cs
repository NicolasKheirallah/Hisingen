using Hisingen.Domain;

namespace Hisingen.App.Views.Settings;

public enum SettingsPageId
{
    Accounts,
    Charging,
    Notifications,
    Layout,
    General,
    PrivacyData,
    Support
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

    internal static readonly Section[] Sections =
    [
        new(SettingsPageId.Accounts, () => SettingsPage.Text("Settings.Section.accounts", "Accounts"),
            () => Summary("account", "garage", "remoteFeatures"),
            [new("account"), new("garage"), new("vehicleReferences"), new("remoteFeatures"),
             new("remoteAuthorization", "remoteFeatures"), new("vehicleData"), new(SettingsCatalog.VehicleCapabilitiesId)]),
        new(SettingsPageId.Charging, () => SettingsPage.Text("Settings.Section.electricity", "Electricity"),
            () => Summary("homeCharging", "electricity", "plannerSettings"),
            [new("electricity"), new("gridTariff"), new("homeCharging"), new("electricitySupplier"),
             new("houseMeter"), new("plannerSettings")]),
        new(SettingsPageId.Notifications, () => SettingsPage.Text("Settings.Section.notifications", "Notifications"),
            () => Summary("notifications", "plannerAlerts"),
            [new("notifications"), new("plannerAlerts")]),
        new(SettingsPageId.Layout, () => SettingsPage.Text("Settings.Section.appearance", "Appearance"),
            () => Summary("appearance", "tabLayout", SettingsCatalog.NowControlsId),
            [new("appearance"), new("vehicleAppearance"), new("menuBar"),
             new(SettingsCatalog.PanelId), new("tabLayout"), new(SettingsCatalog.ChargingLayoutId),
             new(SettingsCatalog.NowControlsId)]),
        new(SettingsPageId.General, () => SettingsPage.Text("Settings.Section.general", "General"),
            () => Summary("general", "automation"),
            [new("general"), new("automation")]),
        new(SettingsPageId.PrivacyData, () => SettingsPage.Text("Settings.Section.privacyData", "Privacy & data"),
            () => Summary("privacy", "localData", "backup"),
            [new("privacy"), new("localData"), new("backup")]),
        new(SettingsPageId.Support, () => SettingsPage.Text("Settings.Section.updates", "Updates"),
            () => Summary("updates", "diagnostics"),
            [new("updates"), new("diagnostics")])
    ];

    internal static Section FindSection(SettingsPageId id) => Sections.Single(section => section.Id == id);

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

    internal static IEnumerable<SettingsRow> Search(Section section, string? query, IReadOnlySet<string> features)
    {
        foreach (var target in section.Destinations.GroupBy(destination => destination.Target))
        {
            var main = SettingsCatalog.Find(target.Key);
            if (main is null)
            {
                continue;
            }

            if (!CanShow(main, features))
            {
                continue;
            }

            var candidates = target.Select(destination => SettingsCatalog.Find(destination.Id)).OfType<SettingsDestination>();
            var label = Label(main);
            var alternatives = main.StableId == "notifications"
                ? SettingsPage.Text("Settings.Notifications.Test", "Send test notification…")
                : string.Empty;
            var localized = main with { LabelKey = $"{label} {alternatives}" };
            if (SettingsSearch.Search(query, candidates.Append(localized).ToArray()).Count > 0)
            {
                yield return new SettingsRow(label, section.Id, target.Key);
            }
        }
    }

    internal static bool CanShow(SettingsDestination destination, IReadOnlySet<string> features) =>
        destination.StableId is not ("plannerSettings" or "plannerAlerts")
        || SettingsCatalog.Visible(new[] { destination }, true, features).Count > 0;

    internal static string Label(SettingsDestination destination) => destination.StableId == "electricitySupplier"
        ? SettingsPage.Text("Settings.Electricity.Tibber", "Tibber")
        : SettingsPage.Text($"Settings.{destination.StableId}.Label", destination.LabelKey);

    private static string Summary(params string[] ids) => string.Join(" · ", ids
        .Select(SettingsCatalog.Find)
        .OfType<SettingsDestination>()
        .Select(Label));
}
