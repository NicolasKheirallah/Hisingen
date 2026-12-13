using Hisingen.App.Platform;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;

namespace Hisingen.App.Views;

/// <summary>Everything the reader can see in a notice. No field here is inferred from telemetry.</summary>
public sealed record NoticeContent(
    string Title,
    string? Detail,
    string? Footnote,
    string Glyph,
    string? DismissActionName,
    string? HelpActionName = null,
    string? HelpText = null);

/// <summary>The three notices the shell needs. Text falls back only when a resource is absent.</summary>
public static class NoticePresets
{
    private static string Text(string uid, string fallback) =>
        NowResources.Get(uid, "Text", fallback);

    public static NoticeContent RetainedData(string? detail = null) => new(
        Text("NoticeRetainedDataTitle", "Last known readings"),
        detail ?? Text("NoticeRetainedDataDetail", "The car has not reported a newer value."),
        Text("NoticeRetainedDataFootnote", "Figures stay labelled until a fresh check arrives."),
        "\uE7BA",
        Text("NoticeDismiss", "Dismiss"),
        Text("NoticeHelp", "What this means"),
        Text("NoticeRetainedDataHelp", "A reading the car reported earlier, kept so the panel is not empty."));

    public static NoticeContent StaleReading(string? detail = null) => new(
        Text("NoticeStaleReadingTitle", "Reading is out of date"),
        detail ?? Text("NoticeStaleReadingDetail", "Refresh to check whether the car has answered."),
        Text("NoticeStaleReadingFootnote", "The figures below are not current."),
        "\uE7BA",
        Text("NoticeDismiss", "Dismiss"),
        Text("NoticeHelp", "What this means"),
        Text("NoticeStaleReadingHelp", "A reading grows stale when the car stops reporting."));

    public static NoticeContent SignInExpired(string? detail = null) => new(
        Text("NoticeSignInExpiredTitle", "Sign-in has expired"),
        detail ?? Text("NoticeSignInExpiredDetail", "Sign in again to restore live readings and controls."),
        Text("NoticeSignInExpiredFootnote", "Existing data stays on this device."),
        "\uE783",
        Text("NoticeDismiss", "Dismiss"),
        Text("NoticeHelp", "What this means"),
        Text("NoticeSignInExpiredHelp", "The saved session is no longer accepted by the car service."));
}

/// <summary>
/// Reusable dismissible notice. The host owns content and actions: SetContent supplies every
/// string, Dismiss raises <see cref="Dismissed"/> and Help raises <see cref="HelpRequested"/>.
/// Reduce Motion replaces the short reveal with an immediate state change.
/// </summary>
public sealed partial class NoticeBanner : UserControl
{
    private static readonly TimeSpan MotionDuration = TimeSpan.FromMilliseconds(140);
    private bool reducedMotion;
    private bool dismissing;
    private Storyboard? active;

    public NoticeBanner()
    {
        InitializeComponent();
        DismissButton.Content = NoticePresets.RetainedData().DismissActionName ?? string.Empty;
        AutomationProperties.SetName(DismissButton, DismissButton.Content?.ToString() ?? string.Empty);
    }

    /// <summary>Raised after the reader dismisses the notice; the host removes it from its list.</summary>
    public event Action? Dismissed;

    /// <summary>Raised by the help button; the host decides what to show.</summary>
    public event Action? HelpRequested;

    public bool IsVisible => BannerRoot.Visibility == Visibility.Visible;

    /// <summary>Hides the banner without raising <see cref="Dismissed"/>; the host uses this when
    /// the notice's condition has cleared.</summary>
    public void Hide()
    {
        active?.Stop();
        active = null;
        dismissing = false;
        BannerRoot.Visibility = Visibility.Collapsed;
        BannerRoot.Opacity = 1;
        SlideTransform.Y = 0;
    }

    public void SetReducedMotion(bool reduced)
    {
        reducedMotion = reduced;
        if (reduced && dismissing && IsVisible)
        {
            // The dismiss storyboard was stopped mid-flight: finish it instead of leaving a
            // visible banner whose dismissing flag would block every later Dismiss call.
            FinishDismiss();
            return;
        }

        if (reduced && IsVisible)
        {
            active?.Stop();
            active = null;
            BannerRoot.Opacity = 1;
            SlideTransform.Y = 0;
        }
    }

    /// <summary>Convenience overload for hosts with plain strings.</summary>
    public void SetContent(
        string title,
        string? detail = null,
        string? footnote = null,
        string? glyph = null,
        string? dismissActionName = null,
        string? helpActionName = null) =>
        SetContent(new NoticeContent(
            title, detail, footnote,
            glyph ?? "\uE7BA",
            dismissActionName ?? NoticePresets.RetainedData().DismissActionName ?? "Dismiss",
            helpActionName));

    /// <summary>Shows a notice. An absent detail or footnote is collapsed, never filled in.</summary>
    public void SetContent(NoticeContent content)
    {
        ArgumentNullException.ThrowIfNull(content);
        try
        {
            active?.Stop();
            active = null;
            dismissing = false;

            ApplyContent(content);

            BannerRoot.Visibility = Visibility.Visible;
            Reveal();
        }
        catch (Exception exception)
        {
            StartupLog.Write("notice-content", exception);
        }
    }

    /// <summary>
    /// Refreshes the showing notice's text in place: no reveal replay and no dismiss-state
    /// reset. The host calls this when the same notice's live detail (the reading's age)
    /// changes underneath it, so the banner ages on the projection cadence like the page.
    /// </summary>
    public void UpdateContent(NoticeContent content)
    {
        ArgumentNullException.ThrowIfNull(content);
        try
        {
            ApplyContent(content);
        }
        catch (Exception exception)
        {
            StartupLog.Write("notice-content-update", exception);
        }
    }

    private void ApplyContent(NoticeContent content)
    {
        TitleText.Text = content.Title;
        DetailText.Text = content.Detail ?? string.Empty;
        FootnoteText.Text = content.Footnote ?? string.Empty;
        DetailText.Visibility = string.IsNullOrEmpty(content.Detail)
            ? Visibility.Collapsed : Visibility.Visible;
        FootnoteText.Visibility = string.IsNullOrEmpty(content.Footnote)
            ? Visibility.Collapsed : Visibility.Visible;
        IconGlyph.Glyph = string.IsNullOrEmpty(content.Glyph) ? "\uE7BA" : content.Glyph;

        DismissButton.Content = content.DismissActionName ?? string.Empty;
        var name = content.DismissActionName ?? string.Empty;
        AutomationProperties.SetName(DismissButton, name);
        AutomationProperties.SetHelpText(DismissButton, content.HelpText);
        HelpButton.Visibility = string.IsNullOrEmpty(content.HelpActionName)
            ? Visibility.Collapsed : Visibility.Visible;
        if (content.HelpActionName is { Length: > 0 } helpName)
        {
            AutomationProperties.SetName(HelpButton, helpName);
            NowResources.SyncToolTip(HelpButton);
            AutomationProperties.SetHelpText(HelpButton, content.HelpText);
        }

        var accessible = content.Title
            + (string.IsNullOrEmpty(content.Detail) ? string.Empty : ", " + content.Detail)
            + (string.IsNullOrEmpty(content.Footnote) ? string.Empty : ", " + content.Footnote);
        // Named once, on the live-region stack: naming the root too made a reader say the notice twice.
        AutomationProperties.SetName(TextStack, accessible);
    }

    /// <summary>Dismisses with the same transition used to reveal, or immediately under Reduce Motion.</summary>
    public void Dismiss()
    {
        if (!IsVisible || dismissing)
        {
            return;
        }

        if (reducedMotion)
        {
            FinishDismiss();
            return;
        }

        try
        {
            dismissing = true;
            active?.Stop();
            var fade = new DoubleAnimation
            {
                From = BannerRoot.Opacity,
                To = 0d,
                Duration = MotionDuration
            };
            Storyboard.SetTarget(fade, BannerRoot);
            Storyboard.SetTargetProperty(fade, "Opacity");
            var slide = new DoubleAnimation
            {
                From = SlideTransform.Y,
                To = 4d,
                Duration = MotionDuration
            };
            Storyboard.SetTarget(slide, SlideTransform);
            Storyboard.SetTargetProperty(slide, "Y");
            var storyboard = new Storyboard();
            storyboard.Children.Add(fade);
            storyboard.Children.Add(slide);
            storyboard.Completed += OnDismissCompleted;
            active = storyboard;
            storyboard.Begin();
        }
        catch (Exception exception)
        {
            StartupLog.Write("notice-dismiss", exception);
            FinishDismiss();
        }
    }

    private void Reveal()
    {
        if (reducedMotion)
        {
            BannerRoot.Opacity = 1;
            SlideTransform.Y = 0;
            return;
        }

        try
        {
            var fade = new DoubleAnimation
            {
                From = 0d,
                To = 1d,
                Duration = MotionDuration
            };
            Storyboard.SetTarget(fade, BannerRoot);
            Storyboard.SetTargetProperty(fade, "Opacity");
            var slide = new DoubleAnimation
            {
                From = 8d,
                To = 0d,
                Duration = MotionDuration
            };
            Storyboard.SetTarget(slide, SlideTransform);
            Storyboard.SetTargetProperty(slide, "Y");
            var storyboard = new Storyboard();
            storyboard.Children.Add(fade);
            storyboard.Children.Add(slide);
            active = storyboard;
            storyboard.Begin();
        }
        catch (Exception exception)
        {
            StartupLog.Write("notice-motion", exception);
            BannerRoot.Opacity = 1;
            SlideTransform.Y = 0;
        }
    }

    private void OnDismissCompleted(object? sender, object e) => FinishDismiss();

    private void FinishDismiss()
    {
        active?.Stop();
        active = null;
        dismissing = false;
        BannerRoot.Visibility = Visibility.Collapsed;
        BannerRoot.Opacity = 1;
        SlideTransform.Y = 0;
        Dismissed?.Invoke();
    }

    private void DismissClick(object sender, RoutedEventArgs e) => Dismiss();

    private void HelpClick(object sender, RoutedEventArgs e) => HelpRequested?.Invoke();
}
