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

    private static ScrollViewer? FindScrollViewer(DependencyObject? node)
    {
        if (node is null)
        {
            return null;
        }

        if (node is ScrollViewer scroller)
        {
            return scroller;
        }

        var count = VisualTreeHelper.GetChildrenCount(node);
        for (var index = 0; index < count; index++)
        {
            if (FindScrollViewer(VisualTreeHelper.GetChild(node, index)) is { } found)
            {
                return found;
            }
        }

        return null;
    }
}
