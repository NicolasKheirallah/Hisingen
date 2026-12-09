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
