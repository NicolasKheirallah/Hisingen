using Hisingen.App.Platform;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace Hisingen.App.Views.History;

/// <summary>
/// A compact summary card: a heading, an optional note and label/value rows. It is built in code
/// so the Log's five summaries share one visual and accessible shape without five XAML templates.
/// </summary>
public sealed class LogSummaryCard : StackPanel
{
    private readonly TextBlock heading = new();
    private readonly TextBlock note = new();
    private readonly StackPanel rows = new() { Spacing = 0 };

    public LogSummaryCard(string title, string? caption = null)
    {
        Spacing = 4;
        heading.Text = title;
        heading.FontSize = 20;
        heading.TextWrapping = TextWrapping.Wrap;
        AutomationProperties.SetHeadingLevel(heading, AutomationHeadingLevel.Level3);
        note.Text = caption ?? string.Empty;
        note.TextWrapping = TextWrapping.Wrap;
        note.FontSize = 12;
        note.Visibility = string.IsNullOrWhiteSpace(note.Text) ? Visibility.Collapsed : Visibility.Visible;
        note.Foreground = ResolveBrush("HisingenMutedBrush");
        Children.Add(heading);
        Children.Add(new Rectangle { Height = 1, Fill = ResolveBrush("HisingenHairlineBrush") });
        Children.Add(note);
        Children.Add(rows);
        AutomationProperties.SetName(this, title);
    }

    public void SetNote(string? text)
    {
        note.Text = text ?? string.Empty;
        note.Visibility = string.IsNullOrWhiteSpace(note.Text) ? Visibility.Collapsed : Visibility.Visible;
        AutomationProperties.SetHelpText(this, note.Text);
    }

    public int RowCount { get; private set; }

    public void AddRow(string label, string? value, string? trailing = null)
    {
        if (string.IsNullOrWhiteSpace(value) && string.IsNullOrWhiteSpace(trailing))
        {
            return;
        }

        var grid = new Grid
        {
            ColumnSpacing = 12,
            Padding = new Thickness(0, 6, 0, 6)
        };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(190) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var labelText = new TextBlock
        {
            Text = label,
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Foreground = ResolveBrush("HisingenMutedBrush")
        };
        var valueText = new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(value) ? "–" : value,
            FontSize = 14,
            TextWrapping = TextWrapping.Wrap
        };
        var trailingText = new TextBlock
        {
            Text = trailing ?? string.Empty,
            FontSize = 12,
            TextAlignment = TextAlignment.Right,
            TextWrapping = TextWrapping.Wrap,
            Foreground = ResolveBrush("HisingenMutedBrush")
        };
        grid.Children.Add(labelText);
        Grid.SetColumn(valueText, 1);
        grid.Children.Add(valueText);
        Grid.SetColumn(trailingText, 2);
        grid.Children.Add(trailingText);
        AutomationProperties.SetName(grid, RowAccessibleName(label, value, trailing,
            AppStrings.Get("LogNotReported", "Not reported by this vehicle")));
        rows.Children.Add(grid);
        RowCount++;
        rows.Children.Add(new Rectangle { Height = 1, Fill = ResolveBrush("HisingenHairlineBrush") });
    }

    /// <summary>
    /// The announced form of a row. A row with no value shows a dash, which a screen reader would
    /// read as punctuation, so the name says the reading is not reported.
    /// </summary>
    internal static string RowAccessibleName(string label, string? value, string? trailing, string notReported)
    {
        ArgumentNullException.ThrowIfNull(label);
        ArgumentNullException.ThrowIfNull(notReported);
        var name = label + ": " + (string.IsNullOrWhiteSpace(value) ? notReported : value);
        return string.IsNullOrWhiteSpace(trailing) ? name : name + ", " + trailing;
    }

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
}
