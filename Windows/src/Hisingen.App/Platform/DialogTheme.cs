using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Hisingen.App.Platform;

/// <summary>
/// ContentDialog is hosted beside the page tree, so without an explicit theme it follows the
/// system rather than the window and draws the stock accent. Every dialog applies the window's
/// current theme and the app's button styles here, once, when it is created.
/// </summary>
internal static class DialogTheme
{
    public static void Apply(ContentDialog dialog)
    {
        ArgumentNullException.ThrowIfNull(dialog);
        if (dialog.XamlRoot?.Content is FrameworkElement root
            && root.ActualTheme != ElementTheme.Default)
        {
            dialog.RequestedTheme = root.ActualTheme;
        }

        if (Application.Current.Resources.TryGetValue("HisPrimaryButtonStyle", out var primary)
            && primary is Style primaryStyle)
        {
            dialog.PrimaryButtonStyle = primaryStyle;
        }

        if (Application.Current.Resources.TryGetValue("HisOutlinedButtonStyle", out var secondary)
            && secondary is Style secondaryStyle)
        {
            dialog.CloseButtonStyle = secondaryStyle;
        }
    }
}
