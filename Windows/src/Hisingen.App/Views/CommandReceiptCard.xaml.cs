using System.Collections.Generic;
using System.ComponentModel;
using Hisingen.Persistence.Commands;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Controls;

namespace Hisingen.App.Views;

/// <summary>
/// The receipt states in evidence order: the service accepted the send, the service handed it
/// to the car, the car completed it, a matching reading was observed, or the outcome could not be
/// confirmed. A filled success mark belongs only to <see cref="CommandReceiptState.Confirmed"/>.
/// </summary>
public enum CommandReceiptState
{
    Sent,
    Delivered,
    Completed,
    Confirmed,
    Failed,
    Uncertain
}

/// <summary>
/// Values only. No send, verify or navigation happens in the card; each action raises an event for
/// the host to dispatch through its normal gate. Fixed copy is localized by the XAML x:Uid keys.
/// </summary>
public sealed class CommandReceiptViewModel : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    private CommandReceiptState status;
    private string commandTitleText = string.Empty;
    public string? ReceiptId { get; init; }
    public CommandCase? Command { get; init; }
    public int? RequestedValue { get; init; }
    private string commandTitleAutomationName = string.Empty;
    private string detailText = string.Empty;
    private string retryAfterText = string.Empty;
    private string retryAfterAutomationName = string.Empty;
    private string feedbackTitleText = string.Empty;
    private string feedbackMessageText = string.Empty;
    private bool canVerify;
    private bool canRetry = true;
    private bool isCooldownRefusal;
    private bool showFeedbackBanner;
    private bool suppressSuccessBanner;
    private bool isSuccessFeedback = true;
    private bool showAuthorize;
    private bool showFeedbackRetry;
    private bool showUndo;

    public CommandReceiptState Status { get => status; set => Set(ref status, value, nameof(Status)); }

    public string CommandTitleText
    {
        get => commandTitleText;
        set
        {
            if (Set(ref commandTitleText, value ?? string.Empty, nameof(CommandTitleText)))
            {
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasCommandTitle)));
            }
        }
    }

    public string CommandTitleAutomationName
    {
        get => commandTitleAutomationName;
        set => Set(ref commandTitleAutomationName, value ?? string.Empty, nameof(CommandTitleAutomationName));
    }

    public bool HasCommandTitle => commandTitleText.Length > 0;

    public string DetailText
    {
        get => detailText;
        set
        {
            if (Set(ref detailText, value ?? string.Empty, nameof(DetailText)))
            {
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasDetail)));
            }
        }
    }

    public bool HasDetail => detailText.Length > 0;

    public string RetryAfterText
    {
        get => retryAfterText;
        set
        {
            if (Set(ref retryAfterText, value ?? string.Empty, nameof(RetryAfterText)))
            {
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasRetryAfter)));
            }
        }
    }

    public string RetryAfterAutomationName { get => retryAfterAutomationName; set => Set(ref retryAfterAutomationName, value ?? string.Empty, nameof(RetryAfterAutomationName)); }
    public string FeedbackTitleText { get => feedbackTitleText; set => Set(ref feedbackTitleText, value ?? string.Empty, nameof(FeedbackTitleText)); }
    public string FeedbackMessageText { get => feedbackMessageText; set => Set(ref feedbackMessageText, value ?? string.Empty, nameof(FeedbackMessageText)); }

    public bool CanVerify { get => canVerify; set => Set(ref canVerify, value, nameof(CanVerify)); }
    public bool CanRetry { get => canRetry; set => Set(ref canRetry, value, nameof(CanRetry)); }
    public bool IsCooldownRefusal { get => isCooldownRefusal; set => Set(ref isCooldownRefusal, value, nameof(IsCooldownRefusal)); }

    public bool HasRetryAfter => retryAfterText.Length > 0;

    /// <summary>
    /// True for a success banner. The default keeps the existing suppression contract for hosts
    /// that only set <see cref="SuppressSuccessBanner"/>; a host can mark non-success feedback so a
    /// confirmed receipt hides only the duplicate success banner, not the whole feedback panel.
    /// </summary>
    public bool IsSuccessFeedback { get => isSuccessFeedback; set => Set(ref isSuccessFeedback, value, nameof(IsSuccessFeedback)); }

    /// <summary>Whether a feedback banner exists at all. The card never invents one.</summary>
    public bool ShowFeedbackBanner { get => showFeedbackBanner; set => Set(ref showFeedbackBanner, value, nameof(ShowFeedbackBanner)); }

    /// <summary>
    /// Set by the host when a matching receipt already describes the same successful send. A
    /// success feedback banner must not be drawn twice on a screen that shows the receipt.
    /// </summary>
    public bool SuppressSuccessBanner { get => suppressSuccessBanner; set => Set(ref suppressSuccessBanner, value, nameof(SuppressSuccessBanner)); }

    public bool ShowAuthorize { get => showAuthorize; set => Set(ref showAuthorize, value, nameof(ShowAuthorize)); }
    public bool ShowFeedbackRetry { get => showFeedbackRetry; set => Set(ref showFeedbackRetry, value, nameof(ShowFeedbackRetry)); }
    public bool ShowUndo { get => showUndo; set => Set(ref showUndo, value, nameof(ShowUndo)); }

    private bool Set<T>(ref T field, T value, string name)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        return true;
    }
}

/// <summary>
/// Reusable command-receipt and feedback control. Every action is an event; the host owns the
/// cooldown, authorization and telemetry that decide what those actions mean.
/// </summary>
public sealed partial class CommandReceiptCard : UserControl
{
    public static readonly DependencyProperty ViewModelProperty = DependencyProperty.Register(
        nameof(ViewModel),
        typeof(CommandReceiptViewModel),
        typeof(CommandReceiptCard),
        new PropertyMetadata(null, OnViewModelChanged));

    public static readonly DependencyProperty ReducedMotionProperty = DependencyProperty.Register(
        nameof(ReducedMotion),
        typeof(bool),
        typeof(CommandReceiptCard),
        new PropertyMetadata(false, OnReducedMotionChanged));

    private Storyboard? statusPulse;

    public CommandReceiptCard()
    {
        ViewModel = new CommandReceiptViewModel();
        ReducedMotion = DetectReducedMotion();
        InitializeComponent();
        NowResources.SyncToolTip(DismissButton);
        NowResources.SyncToolTip(DismissFeedbackButton);
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    public CommandReceiptViewModel ViewModel
    {
        get => (CommandReceiptViewModel)GetValue(ViewModelProperty);
        set => SetValue(ViewModelProperty, value ?? new CommandReceiptViewModel());
    }

    /// <summary>True when the system prefers reduced motion: the status cue stays without a pulse.</summary>
    public bool ReducedMotion
    {
        get => (bool)GetValue(ReducedMotionProperty);
        set => SetValue(ReducedMotionProperty, value);
    }

    public event EventHandler? VerifyRequested;
    public event EventHandler? DismissRequested;
    public event EventHandler? RetryRequested;
    public event EventHandler? AuthorizeRequested;
    public event EventHandler? UndoRequested;
    public event EventHandler? DismissFeedbackRequested;

    private static void OnViewModelChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var card = (CommandReceiptCard)d;
        if (e.NewValue is not CommandReceiptViewModel)
        {
            card.SetValue(ViewModelProperty, new CommandReceiptViewModel());
            return;
        }

        card.Bindings?.Update();
    }

    /// <summary>The host may override the detected preference by setting <see cref="ReducedMotion"/>.</summary>
    private static bool DetectReducedMotion() => NowMotion.ReducedMotionPreferred;

    private static void OnReducedMotionChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((CommandReceiptCard)d).UpdateMotion();

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        NowMotion.WindowMotionChanged -= UpdateMotion;
        NowMotion.WindowMotionChanged += UpdateMotion;
        UpdateMotion();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        NowMotion.WindowMotionChanged -= UpdateMotion;
        statusPulse?.Stop();
    }

    /// <summary>The pending cue breathes only while motion is allowed; reduced motion keeps it still.</summary>
    private void UpdateMotion()
    {
        statusPulse?.Stop();
        statusPulse = null;
        if (StatusUnderline is not { } cue)
        {
            return;
        }

        cue.Opacity = 1d;
        if (!NowMotion.AllowsContinuousMotion(ReducedMotion) || !IsLoaded)
        {
            return;
        }

        statusPulse = NowMotion.CreateBreath(cue, TimeSpan.FromSeconds(1.1));
        statusPulse.Begin();
    }

    private void VerifyClick(object sender, RoutedEventArgs e) => VerifyRequested?.Invoke(this, EventArgs.Empty);

    private void DismissClick(object sender, RoutedEventArgs e) => DismissRequested?.Invoke(this, EventArgs.Empty);

    private void RetryClick(object sender, RoutedEventArgs e) => RetryRequested?.Invoke(this, EventArgs.Empty);

    private void AuthorizeClick(object sender, RoutedEventArgs e) => AuthorizeRequested?.Invoke(this, EventArgs.Empty);

    private void UndoClick(object sender, RoutedEventArgs e) => UndoRequested?.Invoke(this, EventArgs.Empty);

    private void DismissFeedbackClick(object sender, RoutedEventArgs e) => DismissFeedbackRequested?.Invoke(this, EventArgs.Empty);

    private Visibility Visible(bool value) => value ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>Only an acknowledged (delivered) receipt can ask for a fresh reading.</summary>
    private Visibility VerifyVisible(CommandReceiptState current, bool canVerify) =>
        current is CommandReceiptState.Delivered or CommandReceiptState.Uncertain && canVerify
            ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>The one line that says how far the command got, in the evidence order.</summary>
    private string StatusText(CommandReceiptState current) => current switch
    {
        CommandReceiptState.Confirmed =>
            NowResources.Get("CommandReceiptConfirmed", "Text", "Matching vehicle reading observed"),
        CommandReceiptState.Delivered =>
            NowResources.Get("CommandReceiptDelivered", "Text", "Command acknowledged by the vehicle service"),
        CommandReceiptState.Completed =>
            NowResources.Get("CommandReceiptCompleted", "Text", "The vehicle completed the command"),
        CommandReceiptState.Failed =>
            NowResources.Get("CommandReceiptFailed", "Text", "Command outcome not confirmed"),
        CommandReceiptState.Uncertain =>
            NowResources.Get("CommandReceiptUncertain", "Text", "The command may have reached the car. Check the car before sending it again."),
        _ => NowResources.Get("CommandReceiptSent", "Text", "Command sent: waiting for the vehicle")
    };

    /// <summary>A waiting receipt carries a live cue; a confirmed reading gets the filled mark alone.</summary>
    private Visibility CueVisible(CommandReceiptState current) =>
        current is CommandReceiptState.Sent or CommandReceiptState.Delivered
            or CommandReceiptState.Completed
            ? Visibility.Visible
            : Visibility.Collapsed;

    /// <summary>The duplicate-success guard hides only success feedback, not other messages.</summary>
    private Visibility FeedbackVisible(bool show, bool suppressed, bool isSuccess) =>
        show && !(suppressed && isSuccess) ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>Segoe Fluent Icons: filled check only once a reading matches, a plain outline once acknowledged.</summary>
    private string Symbol(CommandReceiptState state) => state switch
    {
        CommandReceiptState.Confirmed => "\uEC61",
        CommandReceiptState.Completed => "\uE930",
        CommandReceiptState.Delivered => "\uEA3A",
        CommandReceiptState.Failed => "\uE783",
        CommandReceiptState.Uncertain => "\uE783",
        _ => "\uE121"
    };
}
