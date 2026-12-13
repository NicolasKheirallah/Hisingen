using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.System;
using Hisingen.Domain;

namespace Hisingen.App.Views;

public enum NowControlMotion
{
    Still,
    Spin,
    Breathe
}

/// <summary>
/// One control card on Now. It only draws what it is given and raises <see cref="Click"/> and
/// <see cref="EditClick"/>; the page decides which cards draw and what pressing one asks for.
/// </summary>
public sealed partial class NowControlCard : UserControl
{
    private Storyboard? ambientMotion;
    private Storyboard? entranceMotion;
    private Storyboard? symbolMotion;
    private Storyboard? valueMotion;
    private Storyboard? cardPressMotion;
    private Storyboard? editPressMotion;
    private bool active;
    private bool ambientMotionAllowed = true;
    private bool hasApplied;
    private bool hasAction;
    private bool reducedMotion;
    private bool sending;
    private bool waiting;
    private double stateOpacity = 1d;
    private int? entranceIndex;
    private string iconKey = string.Empty;
    private NowControlMotion motion;
    private bool isAdjustable;
    // Last applied inputs (agent 77): a projection that hands this card identical values
    // must not rewrite every text, automation name and ambient storyboard per snapshot.
    private bool hasCachedInputs;
    private string? appliedTitle;
    private string? appliedState;
    private double appliedStateOpacity;
    private string? appliedSub;
    private string? appliedVerb;
    private string? appliedReason;
    private bool appliedActive;
    private bool appliedCanEdit;
    private string? appliedHelp;
    private string? appliedEditName;
    private bool appliedReducedMotion;
    private NowControlMotion appliedMotion;
    private bool appliedSending;
    private bool appliedWaiting;
    private string? appliedSymbolKey;
    private string? appliedNotReported;
    private double? adjustmentValue;
    private double adjustmentMinimum;
    private double adjustmentMaximum;
    private double adjustmentStep = 1d;

    public NowControlCard()
    {
        InitializeComponent();
        CardButton.Card = this;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    /// <summary>Raised when the card itself is pressed. The sender is this card; its Tag names the control.</summary>
    public event RoutedEventHandler? Click;

    /// <summary>Raised when the pencil beside a limit card is pressed.</summary>
    public event RoutedEventHandler? EditClick;

    /// <summary>Raised when an assistive-technology range action asks for a new limit value.</summary>
    public event EventHandler<double>? AdjustRequested;

    /// <summary>Shows the card's outline glyph named by key, such as "NowIconLocks".</summary>
    public void Configure(string key) => SetIcon(key);

    /// <summary>
    /// Makes the card adjustable when the page has both a reported value and the vehicle's
    /// admitted range. The value never changes here; the page owns the command path. The step is
    /// the reader's limit-step preference, carried on the command intent, so the accessibility
    /// range action steps by the same amount as the visual card press.
    /// </summary>
    public void SetAdjustment(double? value, IntegerRange? range, LimitStep step = LimitStep.Five)
    {
        var previous = adjustmentValue;
        var wasAdjustable = isAdjustable;
        isAdjustable = value is { } current && range is { } limits
            && current >= limits.Lower && current <= limits.Upper;
        if (isAdjustable)
        {
            adjustmentValue = value;
            adjustmentMinimum = range!.Value.Lower;
            adjustmentMaximum = range.Value.Upper;
            adjustmentStep = LimitStepping.Size(range.Value.Upper, step);
        }
        else
        {
            adjustmentValue = null;
            adjustmentMinimum = 0d;
            adjustmentMaximum = 0d;
            adjustmentStep = 1d;
        }

        if (!wasAdjustable && !isAdjustable)
        {
            return;
        }

        if (FrameworkElementAutomationPeer.FromElement(CardButton) is NowControlButtonAutomationPeer peer)
        {
            peer.RaiseValueChanged(previous, adjustmentValue);
        }
    }

    internal bool IsAdjustable => isAdjustable;

    internal double AdjustmentValue => adjustmentValue ?? 0d;

    internal double AdjustmentMinimum => adjustmentMinimum;

    internal double AdjustmentMaximum => adjustmentMaximum;

    internal double AdjustmentStep => adjustmentStep;

    internal void RequestAdjustment(double value) => AdjustRequested?.Invoke(this, value);

    /// <summary>Shows or hides the card and plays one capped, reading-order entrance.</summary>
    public void SetShown(bool shown, int order = 0)
    {
        var wasShown = Visibility == Visibility.Visible;
        Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
        if (!shown)
        {
            entranceMotion?.Stop();
            entranceMotion = null;
            entranceIndex = null;
            MotionRoot.Opacity = 1d;
            SyncMotion();
            return;
        }

        if (wasShown)
        {
            // Already shown: a later projection must not replay the entrance, but it must
            // also not leave the card at the entrance's starting opacity. The entrance
            // holds its end value through the storyboard alone; once that entrance is
            // finished (or was stopped), the local value is the only thing left, so
            // restore it here instead of trusting a later Loaded replay.
            if (entranceIndex is null && entranceMotion is null)
            {
                MotionRoot.Opacity = 1d;
            }

            return;
        }

        entranceIndex = order;
        if (IsLoaded)
        {
            PlayEntrance();
            SyncMotion();
        }
        else
        {
            MotionRoot.Opacity = 0d;
        }
    }

    /// <summary>Stops all continuous motion while the hosting window or panel is hidden.</summary>
    public void SetAmbientMotionAllowed(bool allowed)
    {
        ambientMotionAllowed = allowed;
        if (!allowed)
        {
            entranceMotion?.Stop();
            entranceMotion = null;
            MotionRoot.Opacity = 1d;
        }

        SyncMotion();
    }

    /// <summary>Shows the one command currently being sent, without changing the authority path.</summary>
    public void SetSending(bool value)
    {
        sending = value;
        UpdateActionAvailability();
        SyncMotion();
    }

    /// <summary>
    /// Writes the card. A missing state is a muted dash, never blank and never zero. A verb means the
    /// card acts and draws the arrow; a reason stands in its place, muted, when the card cannot act.
    /// </summary>
    public void Apply(
        string title,
        string? state,
        string notReportedName,
        string? sub,
        string? verb,
        string? reason,
        bool isActive,
        bool canEdit,
        string helpText,
        string editName,
        bool reducedMotion,
        NowControlMotion motion = NowControlMotion.Still,
        bool isSending = false,
        bool isWaiting = false,
        string? symbolKey = null)
    {
        active = isActive;
        this.motion = motion;
        sending = isSending;
        waiting = isWaiting;
        this.reducedMotion = reducedMotion;

        // Keep the code-set style in step with the theme even on an unchanged repeat
        // (one lookup; a no-op while the same style is already applied).
        var styleKeyNow = isActive ? "NowActiveCardStyle" : "NowCardStyle";
        if (Resources[styleKeyNow] is Style nowStyle && !ReferenceEquals(CardButton.Style, nowStyle))
        {
            CardButton.Style = nowStyle;
        }

        var missing = string.IsNullOrWhiteSpace(state);
        var stateText = missing ? "—" : state!.Trim();
        stateOpacity = missing ? 0.72d : 1d;

        var verbText = verb?.Trim() ?? string.Empty;
        var subText = sub?.Trim() ?? string.Empty;
        if (missing && subText.Length == 0)
        {
            subText = notReportedName;
        }

        var restingNote = verbText.Length == 0 && !isActive
            && (reason is null || reason.Trim().Length == 0);
        var footNote = restingNote && subText.Length > 0 ? subText : string.Empty;
        if (restingNote)
        {
            subText = string.Empty;
        }

        var derivedReason = verbText.Length > 0
            ? string.Empty
            : reason?.Trim() is { Length: > 0 } blockedNow ? blockedNow : footNote;
        var effectiveSymbol = string.IsNullOrWhiteSpace(symbolKey) ? iconKey : symbolKey;
        if (hasCachedInputs
            && string.Equals(appliedTitle, title, StringComparison.Ordinal)
            && string.Equals(appliedState, stateText, StringComparison.Ordinal)
            && appliedStateOpacity == stateOpacity
            && string.Equals(appliedSub, subText, StringComparison.Ordinal)
            && string.Equals(appliedVerb, verbText, StringComparison.Ordinal)
            && string.Equals(appliedReason, derivedReason, StringComparison.Ordinal)
            && appliedActive == isActive
            && appliedCanEdit == canEdit
            && string.Equals(appliedHelp, helpText, StringComparison.Ordinal)
            && string.Equals(appliedEditName, editName, StringComparison.Ordinal)
            && appliedReducedMotion == reducedMotion
            && appliedMotion == motion
            && appliedSending == isSending
            && appliedWaiting == isWaiting
            && string.Equals(appliedSymbolKey, effectiveSymbol, StringComparison.Ordinal)
            && string.Equals(appliedNotReported, notReportedName, StringComparison.Ordinal))
        {
            // Identical repeat from a later projection: every element already carries
            // these values, and ambient motion is already running (OnLoaded re-syncs
            // it after an unload). Rewriting would only churn layout and UIA.
            return;
        }

        appliedTitle = title;
        appliedState = stateText;
        appliedStateOpacity = stateOpacity;
        appliedSub = subText;
        appliedVerb = verbText;
        appliedReason = derivedReason;
        appliedActive = isActive;
        appliedCanEdit = canEdit;
        appliedHelp = helpText;
        appliedEditName = editName;
        appliedReducedMotion = reducedMotion;
        appliedMotion = motion;
        appliedSending = isSending;
        appliedWaiting = isWaiting;
        appliedSymbolKey = effectiveSymbol;
        appliedNotReported = notReportedName;
        hasCachedInputs = true;

        var iconChanged = !string.IsNullOrWhiteSpace(symbolKey) && SetIcon(symbolKey);
        TitleText.Text = title;
        ApplyState(stateText);

        SubText.Text = subText;
        SubText.Visibility = subText.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        var reasonText = verbText.Length > 0
            ? string.Empty
            : reason?.Trim() is { Length: > 0 } blocked ? blocked : footNote;
        VerbText.Text = verbText;
        VerbText.Visibility = verbText.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        ArrowText.Visibility = verbText.Length > 0 && !sending ? Visibility.Visible : Visibility.Collapsed;
        ReasonText.Text = reasonText;
        ReasonText.Visibility = reasonText.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        FootRow.Visibility = verbText.Length > 0 || reasonText.Length > 0
            ? Visibility.Visible : Visibility.Collapsed;
        hasAction = verbText.Length > 0;
        EditButton.Visibility = canEdit ? Visibility.Visible : Visibility.Collapsed;
        EditButton.IsEnabled = canEdit && !sending;
        AutomationProperties.SetName(EditButton, editName);
        NowResources.SyncToolTip(EditButton);
        UpdateActionAvailability();
        AutomationProperties.SetItemStatus(
            CardButton, hasAction ? string.Empty : reasonText);

        var parts = new List<string> { title, missing ? notReportedName : stateText };
        if (verbText.Length > 0)
        {
            parts.Add(verbText);
        }

        AutomationProperties.SetName(CardButton, string.Join(", ", parts));
        AutomationProperties.SetHelpText(CardButton, helpText);

        var key = isActive ? "NowActiveCardStyle" : "NowCardStyle";
        if (Resources[key] is Style style && !ReferenceEquals(CardButton.Style, style))
        {
            CardButton.Style = style;
        }

        if (iconChanged && hasApplied)
        {
            PlaySymbolChange();
        }
        else
        {
            SyncMotion();
        }

        hasApplied = true;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (entranceIndex is not null && Visibility == Visibility.Visible)
        {
            PlayEntrance();
        }
        else
        {
            MotionRoot.Opacity = 1d;
        }

        SyncMotion();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        ambientMotion?.Stop();
        ambientMotion = null;
        entranceMotion?.Stop();
        entranceMotion = null;
        // Stopping the entrance reverts Opacity to its local value, which PlayEntrance
        // set to 0. A card swapped out of the tree (tab switch, panel rebuild) must not
        // come back invisible, so the unload restores the resting value and drops the
        // pending entrance instead of relying on the next Loaded to replay it.
        entranceIndex = null;
        MotionRoot.Opacity = 1d;
        symbolMotion?.Stop();
        symbolMotion = null;
        valueMotion?.Stop();
        valueMotion = null;
        ResetPress(CardPressScale, ref cardPressMotion);
        ResetPress(EditPressScale, ref editPressMotion);
        SendingRing.IsActive = false;
        PreviousStateText.Visibility = Visibility.Collapsed;
        StateMotion.Y = 0d;
        // Same revert-on-stop as the entrance: a value-change fade stopped here must
        // not leave the state text at its animated-from opacity.
        StateText.Opacity = stateOpacity;
        StateIcon.Opacity = 1d;
        StateIconRotation.Angle = 0d;
    }

    private bool SetIcon(string key)
    {
        var changed = !string.Equals(iconKey, key, StringComparison.Ordinal);
        iconKey = key;
        foreach (var (name, glyph) in new (string Key, Microsoft.UI.Xaml.Shapes.Path Glyph)[]
        {
            ("NowIconLocks", IconLocks), ("NowIconLocksOpen", IconLocksOpen),
            ("NowIconLocksUnknown", IconLocksUnknown),
            ("NowIconClimate", IconClimate), ("NowIconCharging", IconCharging),
            ("NowIconChargeLimit", IconChargeLimit), ("NowIconCurrentLimit", IconCurrentLimit),
            ("NowIconHonkFlash", IconHonkFlash), ("NowIconAirCleaning", IconAirCleaning),
            ("NowIconWindows", IconWindows), ("NowIconTailgate", IconTailgate)
        })
        {
            glyph.Visibility = name == key ? Visibility.Visible : Visibility.Collapsed;
        }

        return changed;
    }

    private void ApplyState(string next)
    {
        valueMotion?.Stop();
        valueMotion = null;
        PreviousStateText.Visibility = Visibility.Collapsed;
        PreviousStateMotion.Y = 0d;
        StateMotion.Y = 0d;

        var previous = StateText.Text;
        var previousOpacity = StateText.Opacity;
        var unchanged = string.Equals(previous, next, StringComparison.Ordinal)
            && Math.Abs(previousOpacity - stateOpacity) < 0.001d;
        StateText.Text = next;
        StateText.Opacity = stateOpacity;
        if (!hasApplied || !IsLoaded || unchanged || !NowMotion.AllowsMotion(reducedMotion))
        {
            return;
        }

        PreviousStateText.Text = previous;
        PreviousStateText.Opacity = previousOpacity;
        PreviousStateText.Visibility = Visibility.Visible;
        PreviousStateMotion.Y = 0d;
        StateText.Opacity = 0d;
        StateMotion.Y = 7d;

        var previousOpacityAnimation = Animation(PreviousStateText, "Opacity", previousOpacity, 0d);
        var previousOffsetAnimation = Animation(PreviousStateMotion, "Y", 0d, -7d);
        var nextOpacityAnimation = Animation(StateText, "Opacity", 0d, stateOpacity);
        var nextOffsetAnimation = Animation(StateMotion, "Y", 7d, 0d);
        var storyboard = new Storyboard();
        storyboard.Children.Add(previousOpacityAnimation);
        storyboard.Children.Add(previousOffsetAnimation);
        storyboard.Children.Add(nextOpacityAnimation);
        storyboard.Children.Add(nextOffsetAnimation);
        storyboard.Completed += (_, _) =>
        {
            if (ReferenceEquals(valueMotion, storyboard))
            {
                valueMotion = null;
                PreviousStateText.Visibility = Visibility.Collapsed;
                StateText.Opacity = stateOpacity;
                StateMotion.Y = 0d;
            }
        };
        valueMotion = storyboard;
        storyboard.Begin();
    }

    private static DoubleAnimation Animation(
        DependencyObject target,
        string property,
        double from,
        double to)
    {
        var animation = new DoubleAnimation
        {
            From = from,
            To = to,
            Duration = new Duration(NowMotion.Standard),
            EnableDependentAnimation = true,
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        Storyboard.SetTarget(animation, target);
        Storyboard.SetTargetProperty(animation, property);
        return animation;
    }

    private void PlayEntrance()
    {
        entranceMotion?.Stop();
        if (!entranceIndex.HasValue)
        {
            MotionRoot.Opacity = 1d;
            return;
        }

        if (!NowMotion.AllowsMotion(reducedMotion))
        {
            entranceMotion = null;
            MotionRoot.Opacity = 1d;
            return;
        }

        MotionRoot.Opacity = 0d;
        var storyboard = NowMotion.CreateEntrance(MotionRoot, entranceIndex.Value);
        // Commit the resting value when the entrance finishes. Until now completion
        // was held only by the storyboard's fill, so any later Stop (unload, tab
        // swap, rebuild) reverted the card to the local 0 and left it blank while
        // its layout and UIA stayed correct.
        storyboard.Completed += (_, _) =>
        {
            if (ReferenceEquals(entranceMotion, storyboard))
            {
                entranceMotion = null;
                entranceIndex = null;
                MotionRoot.Opacity = 1d;
            }
        };
        entranceMotion = storyboard;
        storyboard.Begin();
    }

    private void PlaySymbolChange()
    {
        StopAmbientMotion();
        symbolMotion?.Stop();
        symbolMotion = null;
        if (sending || !NowMotion.AllowsMotion(reducedMotion) || !IsLoaded)
        {
            StateIcon.Opacity = 1d;
            SyncMotion();
            return;
        }

        StateIcon.Opacity = 0.35d;
        var storyboard = NowMotion.CreateStateFade(StateIcon);
        storyboard.Completed += (_, _) =>
        {
            if (ReferenceEquals(symbolMotion, storyboard))
            {
                symbolMotion = null;
                StateIcon.Opacity = 1d;
                SyncMotion();
            }
        };
        symbolMotion = storyboard;
        storyboard.Begin();
    }

    private void SyncMotion()
    {
        StopAmbientMotion();
        StateIcon.Visibility = sending ? Visibility.Collapsed : Visibility.Visible;
        SendingRing.Visibility = sending ? Visibility.Visible : Visibility.Collapsed;
        SendingRing.IsActive = sending && IsLoaded && ambientMotionAllowed
            && NowMotion.AllowsMotion(reducedMotion);
        if (sending || symbolMotion is not null || Visibility != Visibility.Visible
            || !IsLoaded || !ambientMotionAllowed
            || !NowMotion.AllowsMotion(reducedMotion))
        {
            return;
        }

        if (waiting)
        {
            ambientMotion = NowMotion.CreateBreath(
                StateIcon, TimeSpan.FromMilliseconds(600), 0.38d);
        }
        else if (motion == NowControlMotion.Spin && active)
        {
            ambientMotion = NowMotion.CreateSpin(StateIconRotation, TimeSpan.FromSeconds(1.4));
        }
        else if (motion == NowControlMotion.Breathe && active)
        {
            ambientMotion = NowMotion.CreateBreath(
                StateIcon, TimeSpan.FromSeconds(1.6), 0.45d);
        }

        ambientMotion?.Begin();
    }

    private void StopAmbientMotion()
    {
        ambientMotion?.Stop();
        ambientMotion = null;
        StateIcon.Opacity = 1d;
        StateIconRotation.Angle = 0d;
    }

    private void UpdateActionAvailability()
    {
        // A blocked tile stays focusable and activatable: pressing it routes to the settings
        // that unblock it (the page re-checks applicability and intents, so no command can be
        // sent from it). Only an in-flight send disables the card, against a double tap.
        CardButton.IsEnabled = !sending;
        EditButton.IsEnabled = EditButton.Visibility == Visibility.Visible && !sending;
        ArrowText.Visibility = hasAction && !sending ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnCardClick(object sender, RoutedEventArgs e)
    {
        ResetPress(CardPressScale, ref cardPressMotion);
        Click?.Invoke(this, e);
    }

    private void OnEditClick(object sender, RoutedEventArgs e)
    {
        ResetPress(EditPressScale, ref editPressMotion);
        EditClick?.Invoke(this, e);
    }

    private void OnCardPointerPressed(object sender, PointerRoutedEventArgs e) =>
        Press(ref cardPressMotion, CardPressScale, true);

    private void OnCardPointerReleased(object sender, PointerRoutedEventArgs e) =>
        Press(ref cardPressMotion, CardPressScale, false);

    private void OnCardPointerEnded(object sender, PointerRoutedEventArgs e) =>
        Press(ref cardPressMotion, CardPressScale, false);

    private void OnEditPointerPressed(object sender, PointerRoutedEventArgs e) =>
        Press(ref editPressMotion, EditPressScale, true);

    private void OnEditPointerReleased(object sender, PointerRoutedEventArgs e) =>
        Press(ref editPressMotion, EditPressScale, false);

    private void OnEditPointerEnded(object sender, PointerRoutedEventArgs e) =>
        Press(ref editPressMotion, EditPressScale, false);

    private void OnCardKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (IsActivationKey(e.Key))
        {
            Press(ref cardPressMotion, CardPressScale, true);
        }
    }

    private void OnCardKeyUp(object sender, KeyRoutedEventArgs e)
    {
        if (IsActivationKey(e.Key))
        {
            Press(ref cardPressMotion, CardPressScale, false);
        }
    }

    // Focus can leave between KeyDown and KeyUp (a flyout, a window switch), and the KeyUp then goes
    // to another element; without this the card stays scaled down.
    private void OnCardLostFocus(object sender, RoutedEventArgs e) =>
        ResetPress(CardPressScale, ref cardPressMotion);

    private void OnEditLostFocus(object sender, RoutedEventArgs e) =>
        ResetPress(EditPressScale, ref editPressMotion);

    private void OnEditKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (IsActivationKey(e.Key))
        {
            Press(ref editPressMotion, EditPressScale, true);
        }
    }

    private void OnEditKeyUp(object sender, KeyRoutedEventArgs e)
    {
        if (IsActivationKey(e.Key))
        {
            Press(ref editPressMotion, EditPressScale, false);
        }
    }

    private static bool IsActivationKey(VirtualKey key) =>
        key is VirtualKey.Enter or VirtualKey.Space;

    private void Press(ref Storyboard? current, ScaleTransform target, bool pressed)
    {
        current?.Stop();
        current = null;
        if (!NowMotion.AllowsMotion(reducedMotion))
        {
            target.ScaleX = 1d;
            target.ScaleY = 1d;
            return;
        }

        var storyboard = NowMotion.CreatePress(target, pressed);
        current = storyboard;
        storyboard.Begin();
    }

    private static void ResetPress(ScaleTransform target, ref Storyboard? storyboard)
    {
        storyboard?.Stop();
        storyboard = null;
        target.ScaleX = 1d;
        target.ScaleY = 1d;
    }
}
