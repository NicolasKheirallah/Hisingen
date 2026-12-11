using Hisingen.App.Platform;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Hisingen.App;

public sealed partial class MainWindow
{
    /// <summary>
    /// P3-38: one controller for the page-owned scroll viewers. Pages keep owning their layout;
    /// the shell only finds the visible page's scroller and asks it to move.
    /// </summary>
    internal void ScrollCurrentPageToTop() => ScrollCurrentPage(0d);

    internal void ScrollCurrentPageToBottom() => ScrollCurrentPage(double.MaxValue);

    private void ScrollCurrentPage(double offset)
    {
        try
        {
            if (FindScrollViewer(PageHost.Content as DependencyObject) is not { } scroller)
            {
                return;
            }

            scroller.ChangeView(null, offset == double.MaxValue
                ? scroller.ScrollableHeight
                : offset, null, disableAnimation: false);
        }
        catch (Exception exception)
        {
            StartupLog.Write("page-scroll", exception);
        }
    }

    /// <summary>
    /// The page's own scroller is the one that can actually move vertically the most. First-hit
    /// depth-first order is not enough: Settings puts its navigation region (whose controls carry
    /// template-internal scrollers) ahead of the detail scroller in the tree, so first-hit
    /// returned a scroller with a zero scrollable height and Ctrl+Home / scroll-to-notice
    /// silently did nothing there. Horizontal and nested scrollers report a smaller (usually
    /// zero) vertical range, so the largest range wins; ties keep the first found.
    /// </summary>
    private static ScrollViewer? FindScrollViewer(DependencyObject? node)
    {
        if (node is null)
        {
            return null;
        }

        var best = node as ScrollViewer;
        var count = VisualTreeHelper.GetChildrenCount(node);
        for (var index = 0; index < count; index++)
        {
            if (FindScrollViewer(VisualTreeHelper.GetChild(node, index)) is { } found
                && (best is null
                    || (double.IsFinite(found.ScrollableHeight)
                        && found.ScrollableHeight > best.ScrollableHeight)))
            {
                best = found;
            }
        }

        return best;
    }
}
