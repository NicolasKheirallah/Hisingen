using Hisingen.App.Platform;
using Hisingen.Domain;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Hisingen.App.Views;

/// <summary>
/// A reader-built tab. It draws exactly the cards the saved composition lists for the tab, in
/// that order. The cards are catalogue entries with their title and description; a card whose
/// page is not shipped on this platform is still listed honestly instead of disappearing, and
/// its action opens the tab that owns it.
/// </summary>
internal sealed class ComposedTabPage : UserControl
{
    private readonly StackPanel cards;

    public ComposedTabPage()
    {
        cards = new StackPanel { Spacing = 12 };
        var body = new Border
        {
            Padding = new Thickness(32, 24, 32, 32),
            Child = cards
        };
        Content = new ScrollViewer
        {
            Content = body,
            HorizontalScrollMode = ScrollMode.Disabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
    }

    /// <summary>Raised when a composed card asks to open the shipped tab that owns it.</summary>
    public event EventHandler<ViewSurface>? OpenSourceRequested;

    public void Apply(TabRuntimeTab tab)
    {
        ArgumentNullException.ThrowIfNull(tab);
        cards.Children.Clear();
        var cardCount = 0;
        foreach (var item in tab.Items)
        {
            if (TabCatalog.Entry(item) is not { } entry)
            {
                continue;
            }

            if (entry.Kind == TabItemKind.Header)
            {
                cards.Children.Add(Header(entry.Title));
                continue;
            }

            cards.Children.Add(Card(entry));
            cardCount++;
        }

        if (cardCount == 0)
        {
            var empty = new TextBlock
            {
                Text = AppStrings.Get("TabLayout.EmptyTab", "This tab has no cards yet. Add one in Settings → Tabs & Cards."),
                TextWrapping = TextWrapping.Wrap
            };
            ApplyStyle(empty, "HisBodyTextStyle");
            cards.Children.Add(empty);
        }
    }

    private UIElement Card(TabEntry entry)
    {
        var title = new TextBlock
        {
            Text = entry.Title,
            TextWrapping = TextWrapping.Wrap
        };
        ApplyStyle(title, "HisCardTitleTextStyle");
        AutomationProperties.SetHeadingLevel(title, AutomationHeadingLevel.Level2);

        var detail = new TextBlock
        {
            Text = entry.Detail,
            TextWrapping = TextWrapping.Wrap
        };
        ApplyStyle(detail, "HisBodyTextStyle");

        var stack = new StackPanel { Spacing = 6 };
        stack.Children.Add(title);
        if (!string.IsNullOrWhiteSpace(entry.Detail))
        {
            stack.Children.Add(detail);
        }

        var source = ViewSurfaces.FromTab(entry.SourceTab);
        var open = new Button
        {
            Content = string.Format(
                System.Globalization.CultureInfo.CurrentCulture,
                AppStrings.Get("TabLayout.OpenIn", "Open in {0}"),
                BuiltInTabs.Title(entry.SourceTab)),
            Style = Resource<Style>("HisOutlinedButtonStyle")
        };
        var name = string.Format(
            System.Globalization.CultureInfo.CurrentCulture,
            AppStrings.Get("TabLayout.OpenIn.Name", "Open {0} in {1}"),
            entry.Title,
            BuiltInTabs.Title(entry.SourceTab));
        AutomationProperties.SetName(open, name);
        open.Click += (_, _) => OpenSourceRequested?.Invoke(this, source);
        stack.Children.Add(open);

        var border = new Border
        {
            Child = stack,
            Padding = new Thickness(16),
            BorderThickness = new Thickness(1),
            BorderBrush = Resource<Brush>("HisingenHairlineBrush"),
            Background = Resource<Brush>("HisingenStudioBrush")
        };
        AutomationProperties.SetName(border, entry.Title);
        return border;
    }

    private static TextBlock Header(string title)
    {
        var heading = new TextBlock { Text = title, TextWrapping = TextWrapping.Wrap };
        ApplyStyle(heading, "HisSectionHeadingTextStyle");
        AutomationProperties.SetHeadingLevel(heading, AutomationHeadingLevel.Level2);
        return heading;
    }

    private static void ApplyStyle(FrameworkElement element, string key)
    {
        if (Resource<Style>(key) is { } style)
        {
            element.Style = style;
        }
    }

    private static T? Resource<T>(string key) where T : class =>
        Application.Current.Resources.TryGetValue(key, out var value) ? value as T : null;
}
