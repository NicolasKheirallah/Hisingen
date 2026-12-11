using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;

namespace Hisingen.App.Views;

/// <summary>
/// A main-window tab. Its automation peer keeps the stock SelectorBarItem selection
/// behaviour and additionally raises <see cref="SelectionRequested"/> from the UIA
/// SelectionItem pattern, so a programmatic <c>Select()</c> activates the tab through
/// the host exactly like a pointer click. The stock peer only flips the item's
/// <c>IsSelected</c> flag; with no bar selection to sync from (Settings shows with
/// <c>SelectedItem</c> null) that never raised the bar's SelectionChanged and the
/// Settings surface stayed up while UIA reported the Select as successful.
/// </summary>
public sealed class MainTabItem : SelectorBarItem
{
    /// <summary>Raised by the automation peer's Select/AddToSelection; the host owns the page swap.</summary>
    internal Action<SelectorBarItem>? SelectionRequested { get; set; }

    protected override AutomationPeer OnCreateAutomationPeer() =>
        new MainTabItemAutomationPeer(this);
}

/// <summary>
/// The tab item's peer: stock selection state first (so IsSelected and the visual
/// underline agree with a click), then the host activation the click would have caused.
/// RemoveFromSelection never navigates, matching the stock peer.
/// </summary>
internal sealed class MainTabItemAutomationPeer : SelectorBarItemAutomationPeer, ISelectionItemProvider
{
    private readonly MainTabItem item;

    public MainTabItemAutomationPeer(MainTabItem owner) : base(owner) =>
        item = owner;

    public new bool IsSelected => base.IsSelected;

    public new IRawElementProviderSimple? SelectionContainer => base.SelectionContainer;

    public new void Select()
    {
        base.Select();
        item.SelectionRequested?.Invoke(item);
    }

    public new void AddToSelection()
    {
        base.AddToSelection();
        item.SelectionRequested?.Invoke(item);
    }

    public new void RemoveFromSelection() => base.RemoveFromSelection();
}
