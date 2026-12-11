using Hisingen.Domain;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;

namespace Hisingen.App.Views;

/// <summary>
/// The card button. It keeps the normal button peer until the page gives the card a limit value;
/// then the same focused button also exposes the adjustable RangeValue pattern, so assistive
/// technology can change a charge or current limit through the same command intent as the pencil.
/// </summary>
public sealed class NowControlButton : Button
{
    internal NowControlCard? Card { get; set; }

    protected override AutomationPeer OnCreateAutomationPeer() =>
        new NowControlButtonAutomationPeer(this);
}

internal sealed class NowControlButtonAutomationPeer : ButtonAutomationPeer, IRangeValueProvider
{
    private readonly NowControlButton button;

    public NowControlButtonAutomationPeer(NowControlButton owner) : base(owner) =>
        button = owner;

    private NowControlCard? Card => button.Card;

    protected override object? GetPatternCore(PatternInterface patternInterface)
    {
        if (patternInterface == PatternInterface.RangeValue && Card?.IsAdjustable == true)
        {
            return this;
        }

        return base.GetPatternCore(patternInterface);
    }

    public double Value => Card?.AdjustmentValue ?? 0d;

    public bool IsReadOnly => Card?.IsAdjustable != true;

    public double Maximum => Card?.AdjustmentMaximum ?? 0d;

    public double Minimum => Card?.AdjustmentMinimum ?? 0d;

    public double LargeChange => Card?.AdjustmentStep ?? 1d;

    public double SmallChange => Card?.AdjustmentStep ?? 1d;

    public void SetValue(double value)
    {
        if (Card?.IsAdjustable != true)
        {
            return;
        }

        // Out-of-range requests are ignored, never thrown and never clamped: an adjuster can
        // only ever ask for a limit inside the range the car advertised (NowLimitAutomation).
        if (NowLimitAutomation.Requested(value, new IntegerRange((int)Minimum, (int)Maximum))
            is not { } adjusted)
        {
            return;
        }

        Card.RequestAdjustment(adjusted);
    }

    internal void RaiseValueChanged(double? previous, double? current)
    {
        RaisePropertyChangedEvent(RangeValuePatternIdentifiers.ValueProperty, previous, current);
    }
}
