using Hisingen.App.Platform;
using System.ComponentModel;
using System.Globalization;
using Hisingen.App.Views.History;
using Hisingen.Domain;
using Hisingen.Domain.Trips;
using Hisingen.Persistence.Export;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;

namespace Hisingen.App.Views;

/// <summary>One underlined choice in the period or group row.</summary>
public sealed class LogChoice : INotifyPropertyChanged
{
    private bool isSelected;

    public LogChoice(string title, object value)
    {
        Title = title;
        Value = value;
    }

    public string Title { get; }

    public object Value { get; }

    public bool IsSelected => isSelected;

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>
    /// Always notifies, even when the value is unchanged, so a radio button the reader has just
    /// checked without the page accepting the choice is put back to the page's state.
    /// </summary>
    public void SetSelected(bool value)
    {
        isSelected = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
    }
}

/// <summary>
/// A read-only spec row. The figure sits over its label; an optional second figure and label sit
/// at the trailing edge. An empty figure means the reading is unknown and draws as a muted dash.
/// </summary>
public sealed record LogValueRow(
    string Figure,
    string Label,
    string Trailing = "",
    string TrailingLabel = "",
    string Key = "",
    string AccessibleName = "")
{
    public Visibility FigureVisibility => Figure.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

    public Visibility MissingVisibility => Figure.Length > 0 ? Visibility.Collapsed : Visibility.Visible;

    public Visibility TrailingVisibility => Trailing.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
}

/// <summary>
/// The Log summary-card registration rules, kept free of controls so the gating and ordering
/// can be verified with a fixture composition. A card draws only when the reader placed it on
/// the Log tab, did not switch it off, and the selected group contains its section — All
/// contains every section, a named group only its own (the Domain section mapping).
/// </summary>
public static class LogCompositionPlan
{
    public static bool IsComposed(TabComposition composition, TabItemId item)
    {
        var canonical = TabCatalog.Canonical(item);
        return composition.Items(TabRef.History).Contains(canonical)
            && composition.Shows(canonical, TabRef.History);
    }

    public static bool SummaryCardInGroup(HistoryGroup group, TabItemId id) => id switch
    {
        TabItemId.HistoryOverview => true,
        TabItemId.HistoryChargingHistory => group.Contains("charging-history"),
        TabItemId.HistoryMonth => group.Contains("month"),
        TabItemId.HistoryDrivingPatterns => group.Contains("driving-patterns"),
        TabItemId.HistoryEmissions => group.Contains("emissions"),
        TabItemId.HistoryEfficiency or TabItemId.HistoryConsumption =>
            group.Contains("efficiency") || group.Contains("consumption"),
        TabItemId.HistoryTyrePressure => group.Contains("tyre-pressure"),
        TabItemId.HistoryAirQuality => group.Contains("air-quality"),
        TabItemId.HistoryBatteryHealth => group.Contains("battery-health"),
        _ => false
    };

    /// <summary>The candidates in the reader's saved Log order; unplaced candidates keep their given order at the end.</summary>
    public static IReadOnlyList<TabItemId> InCompositionOrder(
        TabComposition composition, IEnumerable<TabItemId> candidates)
    {
        var wanted = candidates.Select(TabCatalog.Canonical).ToList();
        var seen = new HashSet<TabItemId>();
        var ordered = new List<TabItemId>();
        foreach (var id in composition.Items(TabRef.History))
        {
            var canonical = TabCatalog.Canonical(id);
            if (wanted.Contains(canonical) && seen.Add(canonical))
            {
                ordered.Add(canonical);
            }
        }

        foreach (var canonical in wanted)
        {
            if (seen.Add(canonical))
            {
                ordered.Add(canonical);
            }
        }

        return ordered;
    }
}

/// <summary>One charging session as a table row: date, place, energy, time and price, in that order.</summary>
public sealed record LogSessionRow(
    string Date,
    string Place,
    string Energy,
    string Time,
    string Price,
    bool PriceKnown,
    string Key,
    bool Selected,
    bool IsActive = false,
    string AccessibleName = "")
{
    public Visibility SelectedVisibility => Selected ? Visibility.Visible : Visibility.Collapsed;

    public Visibility PricedVisibility => PriceKnown ? Visibility.Visible : Visibility.Collapsed;

    public Visibility UnpricedVisibility => PriceKnown ? Visibility.Collapsed : Visibility.Visible;

    public Visibility ActiveVisibility => IsActive ? Visibility.Visible : Visibility.Collapsed;
}
