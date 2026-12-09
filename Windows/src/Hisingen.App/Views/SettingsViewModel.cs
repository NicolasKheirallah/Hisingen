using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using Hisingen.App.Views.Settings;
using Hisingen.Domain;
using Microsoft.UI.Xaml;

namespace Hisingen.App.Views;

/// <summary>
/// The single transferable-key list used by reset, export, import and the confirmation count.
/// It is the intersection of the shipped transfer allowlist and the Domain policy. Identity,
/// credential and consent keys are never in it, whatever the storage layer allows.
/// </summary>
public static class SettingsResetScope
{
    public static readonly IReadOnlyList<string> Keys = BuildKeys();

    public static bool HasTransferableKeys => Keys.Count > 0;

    public static bool IsResettable(string? key)
    {
        if (string.IsNullOrEmpty(key))
        {
            return false;
        }

        return SettingsResetPolicy.IsTransferable(key)
            && !key.Contains("consent", StringComparison.OrdinalIgnoreCase)
            && !key.Contains("identity", StringComparison.OrdinalIgnoreCase)
            && !key.Contains("credential", StringComparison.OrdinalIgnoreCase);
    }

    private static IReadOnlyList<string> BuildKeys() =>
        (string[])[.. SettingsResetPolicy.TransferableKeys.Where(IsResettable)];
}

public sealed record SettingsRow(string Title, SettingsPageId SectionId, string? TargetId = null);

public sealed class SettingsGroup : List<SettingsRow>
{
    public SettingsGroup(string title, IEnumerable<SettingsRow> rows) : base(rows) => Title = title;

    public string Title { get; }
    public Visibility HeaderVisibility => string.IsNullOrEmpty(Title) ? Visibility.Collapsed : Visibility.Visible;
}

public sealed class SettingsViewModel : INotifyPropertyChanged
{
    internal static readonly IReadOnlySet<string> NoFeatures = new HashSet<string>();

    private SettingsGroup[] groups = [];
    private IReadOnlySet<string> enabledFeatures = NoFeatures;
    private bool signedIn;
    private string? query;
    private SettingsPageId sectionId = SettingsPageId.Accounts;
    private Visibility resetNoticeVisibility = Visibility.Collapsed;
    private string resetResultText = string.Empty;

    public SettingsViewModel(IReadOnlySet<string> enabledFeatures)
    {
        SetFeatures(enabledFeatures);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public IReadOnlyList<SettingsGroup> Groups => groups;
    public SettingsRow? FirstResult => IsSearching ? Groups.SelectMany(group => group).FirstOrDefault() : null;
    public SettingsRow? SelectedRow => IsSearching ? null : Groups.SelectMany(group => group)
        .FirstOrDefault(row => row.SectionId == SectionId);
    public bool IsSearching => !string.IsNullOrWhiteSpace(query);
    public SettingsPageId SectionId => sectionId;
    public string SelectedLabel => SettingsNavigation.FindSection(sectionId).Title;
    public string SelectedSectionLabel => SettingsNavigation.FindSection(sectionId).Description;
    public Visibility EmptyVisibility => IsSearching && FirstResult is null ? Visibility.Visible : Visibility.Collapsed;
    public Visibility ResetRowVisibility => sectionId == SettingsPageId.PrivacyData && SettingsResetScope.HasTransferableKeys
        ? Visibility.Visible : Visibility.Collapsed;
    public Visibility ResetNoticeVisibility => resetNoticeVisibility;
    public string ResetResultText => resetResultText;

    public string ResetButtonName => SettingsPage.Text("SettingsResetButton.Content", "Reset preferences");
    public string ResetConfirmName => SettingsPage.Text("SettingsResetConfirmButton.Content", "Reset");
    public string ResetCancelName => SettingsPage.Text("SettingsResetCancelButton.Content", "Cancel");

    public void SetFeatures(IReadOnlySet<string> features)
    {
        enabledFeatures = features;
        Search(query);
    }

    /// <summary>Sign-in state gates the account-scoped destinations in search and the sidebar.</summary>
    public void SetSignedIn(bool value)
    {
        if (signedIn == value)
        {
            return;
        }

        signedIn = value;
        Search(query);
    }

    public void Search(string? value)
    {
        query = value;
        groups = IsSearching
            ? SettingsNavigation.Sections.Select(section => new SettingsGroup(section.Title,
                SettingsNavigation.Search(section, query, signedIn, enabledFeatures)))
                .Where(group => group.Count > 0).ToArray()
            : [new(string.Empty, SettingsNavigation.NavigationRows())];
        Notify(nameof(Groups));
        Notify(nameof(EmptyVisibility));
    }

    public void SelectSection(SettingsPageId value)
    {
        if (sectionId == value)
        {
            return;
        }

        sectionId = value;
        CancelReset();
        Notify(nameof(SectionId));
        Notify(nameof(SelectedLabel));
        Notify(nameof(SelectedSectionLabel));
        Notify(nameof(ResetRowVisibility));
    }

    public void CancelReset()
    {
        resetNoticeVisibility = Visibility.Collapsed;
        Notify(nameof(ResetNoticeVisibility));
    }

    public void CompleteReset(int removed) => ShowResetResult(string.Format(
        CultureInfo.CurrentCulture,
        SettingsPage.Text("SettingsResetResult", "Reset {0} transferable preferences. Accounts and consent were kept."),
        removed));

    public void FailReset() => ShowResetResult(
        SettingsPage.Text("SettingsResetFailed", "Preferences could not be reset."));

    private void ShowResetResult(string message)
    {
        resetResultText = message;
        resetNoticeVisibility = Visibility.Visible;
        Notify(nameof(ResetResultText));
        Notify(nameof(ResetNoticeVisibility));
    }

    private void Notify([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
