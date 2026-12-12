using Hisingen.App.Platform;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace Hisingen.App.Views.History;

/// <summary>
/// A labelled chart with its caption and a text alternative. The card owns no animation; every
/// chart is drawn once per data change so Reduce Motion has nothing to stop.
/// </summary>
public sealed class LogChartCard : StackPanel
{
    private readonly TextBlock heading = new();
    private readonly Rectangle hairline;
    private readonly HistoryChart chart = new();
    private readonly TextBlock caption = new();
    private readonly TextBlock table = new();
    private readonly ScrollViewer tableScroller = new();
    private readonly Button tableButton = new();
    private bool hasChartData;

    public LogChartCard()
    {
        Spacing = 4;
        heading.FontSize = 20;
        heading.FontWeight = Microsoft.UI.Text.FontWeights.Normal;
        heading.TextWrapping = TextWrapping.Wrap;
        AutomationProperties.SetHeadingLevel(heading, AutomationHeadingLevel.Level3);
        hairline = new Rectangle
        {
            Height = 1,
            Fill = ResolveBrush("HisingenHairlineBrush")
        };

        caption.FontSize = 12;
        caption.TextWrapping = TextWrapping.Wrap;
        caption.Foreground = ResolveBrush("HisingenMutedBrush");

        table.TextWrapping = TextWrapping.Wrap;
        table.FontSize = 12;
        table.IsTextSelectionEnabled = true;
        tableScroller.Content = table;
        tableScroller.MaxHeight = 220;
        tableScroller.HorizontalScrollMode = ScrollMode.Disabled;
        tableScroller.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        tableScroller.VerticalScrollMode = ScrollMode.Enabled;
        tableScroller.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        tableScroller.Visibility = Visibility.Collapsed;
        tableButton.Style = ResolveStyle("HisTextButtonStyle");
        tableButton.HorizontalAlignment = HorizontalAlignment.Left;
        tableButton.Padding = new Thickness(0, 4, 0, 4);
        SetTableMode(false);
        tableButton.Click += (_, _) => SetTableMode(tableScroller.Visibility == Visibility.Collapsed);

        Children.Add(heading);
        Children.Add(hairline);
        Children.Add(caption);
        Children.Add(tableButton);
        Children.Add(chart);
        Children.Add(tableScroller);
    }

    /// <summary>Draws one chart, or keeps only the localized explanation when data is unavailable.</summary>
    public void SetContent(string title, string explanation, HistoryChartSpec? spec, string tableText)
    {
        heading.Text = title;
        caption.Text = string.IsNullOrWhiteSpace(explanation) ? spec?.Description ?? string.Empty : explanation;
        caption.Visibility = string.IsNullOrWhiteSpace(caption.Text) ? Visibility.Collapsed : Visibility.Visible;
        table.Text = string.IsNullOrWhiteSpace(tableText)
            ? Text("LogChartNoText", "No readings to list.")
            : tableText;
        chart.Render(spec);
        hasChartData = spec is not null && spec.Series.Count > 0 && spec.Series.Any(series => series.Points.Count > 0);
        tableButton.Visibility = hasChartData ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetName(this, title);
        AutomationProperties.SetHelpText(this, caption.Text);
        SetTableMode(false);
    }

    private void SetTableMode(bool show)
    {
        var showText = show && hasChartData;
        tableScroller.Visibility = showText ? Visibility.Visible : Visibility.Collapsed;
        tableScroller.IsTabStop = showText;
        chart.Visibility = hasChartData && !showText ? Visibility.Visible : Visibility.Collapsed;
        var label = Text(showText ? "LogChartViewChart" : "LogChartViewText",
            showText ? "View as chart" : "View as text");
        tableButton.Content = label;
        AutomationProperties.SetName(tableButton, label);
        AutomationProperties.SetHelpText(tableButton, caption.Text);
        AutomationProperties.SetName(tableScroller, heading.Text);
    }

    private static string Text(string key, string fallback) =>
        AppStrings.Get(key, fallback);

    private static Brush ResolveBrush(string key)
    {
        try
        {
            if (Application.Current.Resources.TryGetValue(key, out var value) && value is Brush brush)
            {
                return brush;
            }
        }
        catch (Exception)
        {
            // A page can be constructed before the theme service applies its brushes.
        }

        return ThemeFallbackColors.Brush(key);
    }

    private static Style? ResolveStyle(string key)
    {
        try
        {
            return Application.Current.Resources.TryGetValue(key, out var value) ? value as Style : null;
        }
        catch (Exception)
        {
            return null;
        }
    }
}
