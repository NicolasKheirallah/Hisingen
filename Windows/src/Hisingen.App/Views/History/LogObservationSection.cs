using Hisingen.App.Platform;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace Hisingen.App.Views.History;

/// <summary>
/// One Log section. It holds either real spec rows or one explicit absence line, so a missing
/// vehicle reading never becomes a placeholder number.
/// </summary>
public sealed class LogObservationSection : StackPanel
{
    private readonly TextBlock heading = new();
    private readonly Rectangle hairline;
    private readonly StackPanel rows = new() { Spacing = 0 };
    private readonly TextBlock empty = new();

    public string Title { get; private set; } = string.Empty;

    public LogObservationSection()
    {
        Spacing = 6;
        heading.FontSize = 20;
        heading.FontWeight = Microsoft.UI.Text.FontWeights.Normal;
        heading.TextWrapping = TextWrapping.Wrap;
        AutomationProperties.SetHeadingLevel(heading, AutomationHeadingLevel.Level3);
        hairline = new Rectangle { Height = 1, Fill = ResolveBrush("HisingenHairlineBrush") };
        empty.FontSize = 13;
        empty.TextWrapping = TextWrapping.Wrap;
        empty.Foreground = ResolveBrush("HisingenMutedBrush");
        Children.Add(heading);
        Children.Add(hairline);
        Children.Add(empty);
        Children.Add(rows);
    }

    public void SetContent(string title, IReadOnlyList<LogValueRow> values, string absentText)
    {
        heading.Text = title;
        Title = title;
        AutomationProperties.SetName(this, title);
        rows.Children.Clear();
        foreach (var value in values)
        {
            rows.Children.Add(Row(value));
        }

        rows.Visibility = values.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        empty.Text = absentText;
        empty.Visibility = values.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        Visibility = Visibility.Visible;
    }

    private static UIElement Row(LogValueRow value)
    {
        var grid = new Grid { ColumnSpacing = 16, Padding = new Thickness(0, 8, 0, 8) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var label = new TextBlock
        {
            Text = value.Label,
            FontSize = 13,
            Foreground = ResolveBrush("HisingenMutedBrush"),
            MaxWidth = 180,
            TextWrapping = TextWrapping.Wrap
        };
        var figure = new TextBlock
        {
            Text = value.Figure.Length > 0 ? value.Figure : NotReported(),
            FontSize = 14,
            TextWrapping = TextWrapping.Wrap
        };
        var trailing = new TextBlock
        {
            Text = value.Trailing,
            FontSize = 12,
            TextAlignment = TextAlignment.Right,
            TextWrapping = TextWrapping.Wrap
        };
        grid.Children.Add(label);
        Grid.SetColumn(figure, 1);
        grid.Children.Add(figure);
        Grid.SetColumn(trailing, 2);
        grid.Children.Add(trailing);
        var rule = new Rectangle
        {
            Height = 1,
            Fill = ResolveBrush("HisingenHairlineBrush"),
            VerticalAlignment = VerticalAlignment.Bottom
        };
        grid.Children.Add(rule);
        Grid.SetColumnSpan(rule, 3);
        AutomationProperties.SetName(
            grid, value.Label + ": " + (value.Figure.Length > 0 ? value.Figure : NotReported()));
        return grid;
    }

    private static string NotReported() =>
        AppStrings.Get("LogNotReported", "Not reported by this vehicle");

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
            // The theme service may not have applied brushes yet.
        }

        return new SolidColorBrush(Windows.UI.Color.FromArgb(255, 102, 102, 102));
    }
}
