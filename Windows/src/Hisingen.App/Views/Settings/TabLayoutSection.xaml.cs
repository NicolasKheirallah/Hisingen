using Hisingen.App.Platform;
using System.Globalization;
using Hisingen.Domain;
using Hisingen.Persistence.Preferences;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;

namespace Hisingen.App.Views.Settings;

/// <summary>A tab in the tab picker.</summary>
public sealed record TabOption(TabRef Tab, string Title);

/// <summary>A card that can be placed on the selected tab.</summary>
public sealed record TabItemOption(TabItemId Item, string Title);

/// <summary>One card or header on the selected tab, worded for the reader.</summary>
public sealed record TabCardRow(
    TabItemId Item,
    string Title,
    string StatusText,
    bool IsShown,
    bool CanMoveUp,
    bool CanMoveDown,
    string ShowName,
    string MoveUpName,
    string MoveDownName,
    string RemoveName,
    string OptionsName);

/// <summary>
/// Settings → Tabs &amp; Cards. Lists the tabs and the cards on each, and edits them through
/// <see cref="TabEditor"/>. Every change is saved at once to the tab composition preference.
/// </summary>
public sealed partial class TabLayoutSection : UserControl
{
    /// <summary>
    /// The preference that stores the tab composition. The key name is the one the Settings
    /// catalogue lists as transferable. PreferenceKeys has no descriptor for it, so the section
    /// declares its own here.
    /// </summary>
    internal static readonly PreferenceDescriptor<string> CompositionKey = new(
        "tab_composition_v1", string.Empty, static value => value, transferable: true);

    private PreferencesStore? store;
    private TabEditor? editor;
    private TabRef selectedTab = TabRef.Vehicle;
    private bool refreshing;
    private bool loadFailed;
    private List<TabCardRow> cardRows = [];
    private (TabItemId Item, string AutomationId)? pendingCardFocus;
    public event Action? Saved;

    public TabLayoutSection()
    {
        InitializeComponent();
    }

    /// <summary>Loads the saved layout from the preferences store and shows it.</summary>
    public void Attach(PreferencesStore store)
    {
        ArgumentNullException.ThrowIfNull(store);
        this.store = store;
        selectedTab = TabRef.Vehicle;
        loadFailed = false;

        TabComposition composition;
        try
        {
            composition = TabComposition.FromJson(store.Get(CompositionKey));
        }
        catch (Exception)
        {
            // Editing a layout that could not be read would overwrite it, so the section stays read-only.
            composition = TabComposition.Default;
            loadFailed = true;
            ShowStatus(Localized("TabLayout.LoadFailed", "Hisingen could not read the saved tab layout, so it cannot be changed here."));
        }

        editor = new TabEditor(composition);
        RootPanel.Visibility = loadFailed ? Visibility.Collapsed : Visibility.Visible;
        Rebuild();
    }

    // MARK: - Rebuilding the view

    private void Rebuild()
    {
        if (editor is not { } current)
        {
            return;
        }

        refreshing = true;
        try
        {
            var composition = current.Composition;
            var tabs = composition.OrderedTabs()
                .Select(tab => new TabOption(tab, composition.Title(tab)))
                .ToList();
            if (!tabs.Any(option => option.Tab == selectedTab))
            {
                selectedTab = tabs.Count > 0 ? tabs[0].Tab : TabRef.Vehicle;
            }

            TabPicker.ItemsSource = tabs;
            TabPicker.SelectedItem = tabs.FirstOrDefault(option => option.Tab == selectedTab);

            var index = tabs.FindIndex(option => option.Tab == selectedTab);
            TabShownBox.IsEnabled = selectedTab.BuiltIn is { } builtIn && BuiltInTabs.IsHideable(builtIn);
            TabShownBox.IsChecked = composition.IsVisible(selectedTab);
            MoveTabLeftButton.IsEnabled = index >= 0 && composition.CanMoveTab(selectedTab, -1);
            MoveTabRightButton.IsEnabled = index >= 0 && composition.CanMoveTab(selectedTab, 1);
            ResetTabButton.IsEnabled = selectedTab.BuiltIn is { } shipped && shipped != BuiltInTab.Settings;
            DeleteTabButton.IsEnabled = selectedTab.CustomId is not null;
            RenameTabButton.IsEnabled = selectedTab.CustomId is not null;
            DuplicateTabButton.IsEnabled = selectedTab.CustomId is not null;
            RestoreOrderButton.IsEnabled = composition.TabOrder.Count > 0;
            RebuildIconChoices(composition);

            cardRows = composition.Items(selectedTab)
                .Select(item => BuildRow(composition, item))
                .ToList();
            CardList.ItemsSource = cardRows;
            EmptyCardsText.Visibility = cardRows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

            var candidates = TabCatalog.Entries
                .Where(entry => current.Describe(entry.Id, selectedTab, TabEditorContext.Available).CanAdd)
                .Select(entry => new TabItemOption(
                    entry.Id,
                    $"{entry.Title} ({BuiltInTabs.Title(entry.SourceTab)})"))
                .ToList();
            AddCardBox.ItemsSource = candidates;
            AddCardBox.SelectedIndex = -1;
            AddCardButton.IsEnabled = candidates.Count > 0;
        }
        finally
        {
            refreshing = false;
        }

        RestorePendingCardFocus();
    }

    private TabCardRow BuildRow(TabComposition composition, TabItemId item)
    {
        var entry = TabCatalog.Entry(item);
        var title = entry?.Title ?? TabCatalog.Id(item);
        var shown = composition.Shows(item, selectedTab);
        var featureOff = entry?.Feature is { } feature && !composition.IsFeatureEnabled(feature);

        var status = TabCatalog.IsHeader(item)
            ? Localized("TabLayout.Status.Header", "Header")
            : !shown
                ? Localized("TabLayout.Status.Hidden", "Off on this tab")
                : featureOff
                    ? Localized("TabLayout.Status.DataOff", "Data off in Features")
                    : Localized("TabLayout.Status.On", "On this tab");

        return new TabCardRow(
            item,
            title,
            status,
            shown,
            composition.CanMove(item, selectedTab, -1),
            composition.CanMove(item, selectedTab, 1),
            Localized("TabLayout.ShowCard.Name", "Show {0}", title),
            Localized("TabLayout.MoveCardUp.Name", "Move {0} up", title),
            Localized("TabLayout.MoveCardDown.Name", "Move {0} down", title),
            Localized("TabLayout.RemoveCard.Name", "Remove {0} from this tab", title),
            Localized("TabLayout.CardOptions.Name", "Options for {0}", title));
    }

    private void RebuildIconChoices(TabComposition composition)
    {
        TabIconBox.SelectionChanged -= OnTabIconChanged;
        TabIconBox.Items.Clear();
        if (selectedTab.CustomId is { } id)
        {
            var current = composition.CustomTab(id)?.Symbol ?? CustomTab.SymbolChoices[0];
            foreach (var symbol in CustomTab.SymbolChoices)
            {
                var item = new ComboBoxItem
                {
                    Content = symbol.Replace('.', ' '),
                    Tag = symbol
                };
                TabIconBox.Items.Add(item);
                if (string.Equals(symbol, current, StringComparison.Ordinal))
                {
                    TabIconBox.SelectedItem = item;
                }
            }

            TabIconBox.IsEnabled = true;
        }
        else
        {
            TabIconBox.IsEnabled = false;
            TabIconBox.SelectedIndex = -1;
        }

        TabIconBox.SelectionChanged += OnTabIconChanged;
    }

    /// <summary>Saves the composition. A failed write is reported and the view still rebuilds.</summary>
    private void Save()
    {
        if (store is null || editor is null || loadFailed)
        {
            return;
        }

        try
        {
            store.Set(CompositionKey, editor.Composition.ToJson());
            StatusBar.IsOpen = false;
            Saved?.Invoke();
        }
        catch (Exception)
        {
            ShowStatus(Localized("TabLayout.SaveFailed", "Hisingen could not save the tab layout. The change applies until the app closes."));
        }
    }

    private void Commit(Action change, (TabItemId, string)? focus = null)
    {
        if (editor is null || loadFailed)
        {
            return;
        }

        change();
        Save();
        pendingCardFocus = focus;
        Rebuild();
    }

    private void ShowStatus(string message)
    {
        StatusBar.Message = message;
        StatusBar.IsOpen = true;
    }

    // MARK: - Tab handlers

    private void OnTabSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (refreshing || TabPicker.SelectedItem is not TabOption option)
        {
            return;
        }

        selectedTab = option.Tab;
        Rebuild();
    }

    private void OnTabShownClick(object sender, RoutedEventArgs e)
    {
        if (selectedTab.BuiltIn is not { } builtIn)
        {
            return;
        }

        var shown = TabShownBox.IsChecked == true;
        Commit(() => editor!.Composition.SetTab(builtIn, shown));
    }

    private void OnMoveTabLeftClick(object sender, RoutedEventArgs e) =>
        Commit(() => editor!.MoveTab(selectedTab, -1));

    private void OnMoveTabRightClick(object sender, RoutedEventArgs e) =>
        Commit(() => editor!.MoveTab(selectedTab, 1));

    private void OnResetTabClick(object sender, RoutedEventArgs e) =>
        AsyncFaults.FireAndForget("tab-reset", async () =>
        {
            var tab = selectedTab;
            if (editor is not null && await SettingsUi.ConfirmAsync(XamlRoot,
                    Localized("TabLayout.ResetTitle", "Reset this tab?"),
                    Localized("TabLayout.ResetBody",
                        "The cards you added, removed and reordered on this tab return to the default."),
                    Localized("TabLayout.ResetAccept", "Reset")))
            {
                Commit(() => editor!.ResetTab(tab));
            }
        });

    private void OnRestoreOrderClick(object sender, RoutedEventArgs e) =>
        AsyncFaults.FireAndForget("tab-order-reset", async () =>
        {
            if (editor is not null && await SettingsUi.ConfirmAsync(XamlRoot,
                    Localized("TabLayout.RestoreOrderTitle", "Restore the default tab order?"),
                    Localized("TabLayout.RestoreOrderBody", "Your tab order is replaced. Cards are not changed."),
                    Localized("TabLayout.RestoreOrderAccept", "Restore")))
            {
                Commit(() => editor!.Composition.ResetTabOrder());
            }
        });

    private async void OnDeleteTabClick(object sender, RoutedEventArgs e)
    {
        try
        {
            await OnDeleteTabClickCoreAsync(sender, e);
        }
        catch (Exception exception)
        {
            AsyncFaults.Report("on-delete-tab-click", exception,
                () => ShowStatus(Localized("TabLayout.ActionFailed", "That did not finish. Your tabs were not changed. Details are in the log.")));
        }
    }

    private async Task OnDeleteTabClickCoreAsync(object sender, RoutedEventArgs e)
    {
        if (editor is not { } current || loadFailed || selectedTab.CustomId is not { } id)
        {
            return;
        }

        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            RequestedTheme = ActualTheme,
            PrimaryButtonStyle = (Style)Application.Current.Resources["HisPrimaryButtonStyle"],
            CloseButtonStyle = (Style)Application.Current.Resources["HisOutlinedButtonStyle"],
            Title = Localized("TabLayout.DeleteTab.Title", "Delete this tab?"),
            Content = Localized(
                "TabLayout.DeleteTab.Body",
                "“{0}” and its card arrangement will be removed. The cards themselves stay available on the tabs they came from.",
                current.Composition.Title(selectedTab)),
            PrimaryButtonText = Localized("TabLayout.DeleteTab.Confirm", "Delete Tab"),
            CloseButtonText = Localized("TabLayout.Cancel", "Cancel"),
            DefaultButton = ContentDialogButton.Close
        };

        ContentDialogResult result;
        try
        {
            result = await dialog.ShowAsync();
        }
        catch (InvalidOperationException)
        {
            // Another dialog is already open; the reader can try again once it closes.
            return;
        }

        if (result != ContentDialogResult.Primary)
        {
            return;
        }

        var deleted = false;
        Commit(() => deleted = current.DeleteCustomTab(id));
        if (deleted)
        {
            selectedTab = TabRef.Vehicle;
            Rebuild();
        }
    }

    private void OnAddTabClick(object sender, RoutedEventArgs e)
    {
        var name = NewTabNameBox.Text.Trim();
        if (name.Length == 0)
        {
            ShowStatus(Localized("TabLayout.NameRequired", "Enter a name for the tab."));
            return;
        }

        TabRef? created = null;
        Commit(() => created = editor!.AddCustomTab(name));
        if (created is { } tab)
        {
            selectedTab = tab;
            NewTabNameBox.Text = string.Empty;
            Rebuild();
        }
    }

    private async void OnRenameTabClick(object sender, RoutedEventArgs e)
    {
        try
        {
            await OnRenameTabClickCoreAsync(sender, e);
        }
        catch (Exception exception)
        {
            AsyncFaults.Report("on-rename-tab-click", exception,
                () => ShowStatus(Localized("TabLayout.ActionFailed", "That did not finish. Your tabs were not changed. Details are in the log.")));
        }
    }

    private async Task OnRenameTabClickCoreAsync(object sender, RoutedEventArgs e)
    {
        if (editor is not { } current || loadFailed || selectedTab.CustomId is not { } id
            || current.Composition.CustomTab(id) is not { } tab)
        {
            return;
        }

        var name = new TextBox { Text = tab.Name, MinWidth = 240 };
        AutomationProperties.SetName(name, Localized("TabLayout.NewTabName", "Tab name"));
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            RequestedTheme = ActualTheme,
            PrimaryButtonStyle = (Style)Application.Current.Resources["HisPrimaryButtonStyle"],
            CloseButtonStyle = (Style)Application.Current.Resources["HisOutlinedButtonStyle"],
            Title = Localized("TabLayout.RenameTab.Title", "Rename this tab"),
            Content = name,
            PrimaryButtonText = Localized("TabLayout.RenameTab.Confirm", "Rename"),
            CloseButtonText = Localized("TabLayout.Cancel", "Cancel"),
            DefaultButton = ContentDialogButton.Primary,
            IsPrimaryButtonEnabled = name.Text.Trim().Length > 0
        };
        // A blank name keeps Rename off, so the dialog never closes and drops the reader's edit.
        name.TextChanged += (_, _) => dialog.IsPrimaryButtonEnabled = name.Text.Trim().Length > 0;

        ContentDialogResult result;
        try
        {
            result = await dialog.ShowAsync();
        }
        catch (InvalidOperationException)
        {
            return;
        }

        if (result != ContentDialogResult.Primary)
        {
            return;
        }

        var trimmed = name.Text.Trim();
        if (trimmed.Length == 0)
        {
            return;
        }

        Commit(() => current.RenameCustomTab(id, trimmed));
    }

    private void OnDuplicateTabClick(object sender, RoutedEventArgs e)
    {
        if (editor is not { } current || loadFailed || selectedTab.CustomId is not { } id)
        {
            return;
        }

        TabRef? copy = null;
        Commit(() => copy = current.Composition.DuplicateCustomTab(id));
        if (copy is { } created)
        {
            selectedTab = created;
            Rebuild();
        }
    }

    private void OnTabIconChanged(object sender, SelectionChangedEventArgs e)
    {
        if (refreshing || loadFailed || editor is null || selectedTab.CustomId is not { } id)
        {
            return;
        }

        if (TabIconBox.SelectedItem is ComboBoxItem { Tag: string symbol })
        {
            Commit(() => editor.Composition.SetSymbol(id, symbol));
        }
    }

    // MARK: - Card handlers

    private void OnAddCardClick(object sender, RoutedEventArgs e)
    {
        if (AddCardBox.SelectedItem is not TabItemOption option)
        {
            return;
        }

        Commit(() => editor!.SetPlaced(option.Item, selectedTab, true), (option.Item, "ShowCard"));
    }

    private void OnCardShownClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: TabCardRow row } || sender is not CheckBox box)
        {
            return;
        }

        var shown = box.IsChecked == true;
        Commit(() => editor!.SetShown(row.Item, selectedTab, shown), (row.Item, "ShowCard"));
    }

    private async void OnCardOptionsClick(object sender, RoutedEventArgs e)
    {
        try
        {
            await OnCardOptionsClickCoreAsync(sender, e);
        }
        catch (Exception exception)
        {
            AsyncFaults.Report("on-card-options-click", exception,
                () => ShowStatus(Localized("TabLayout.ActionFailed", "That did not finish. Your tabs were not changed. Details are in the log.")));
        }
    }

    private async Task OnCardOptionsClickCoreAsync(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: TabCardRow row }
            || editor is not { } current || loadFailed || store is not { } preferences)
        {
            return;
        }

        var viewChoices = CardViewSupport.Choices(row.Item, selectedTab);
        var viewBox = new ComboBox { MinWidth = 220 };
        AutomationProperties.SetName(viewBox,
            Localized("TabLayout.CardOptions.ViewType", "Card view"));
        var currentView = current.Composition.ViewType(row.Item, selectedTab);
        foreach (var choice in viewChoices)
        {
            var label = choice == CardViewType.Summary
                ? Localized("TabLayout.CardOptions.Summary", "Summary")
                : Localized("TabLayout.CardOptions.Full", "Full");
            var item = new ComboBoxItem { Content = label, Tag = choice };
            viewBox.Items.Add(item);
            if (choice == currentView)
            {
                viewBox.SelectedItem = item;
            }
        }

        var pageSizeAvailable = TabCatalog.DefaultHistoryPageSize(row.Item) > 0;
        var pageSizeBox = new ComboBox { MinWidth = 220 };
        AutomationProperties.SetName(pageSizeBox,
            Localized("TabLayout.CardOptions.PageSize", "Rows per page"));
        if (pageSizeAvailable)
        {
            var savedSize = HistoryPageSizeMap.Size(
                preferences.Get(SettingsPreferences.HistoryPageSizes), row.Item);
            var defaultSize = TabCatalog.DefaultHistoryPageSize(row.Item);
            foreach (var pageSize in new[] { 0 }.Concat(HistoryPageSizeMap.Choices))
            {
                var label = pageSize == 0
                    ? string.Format(
                        System.Globalization.CultureInfo.CurrentCulture,
                        Localized("TabLayout.CardOptions.DefaultPageSize", "Default ({0})"),
                        defaultSize)
                    : string.Format(
                        System.Globalization.CultureInfo.CurrentCulture,
                        Localized("TabLayout.CardOptions.PageSizeValue", "{0} rows"), pageSize);
                var item = new ComboBoxItem { Content = label, Tag = pageSize };
                pageSizeBox.Items.Add(item);
                if (pageSize == (savedSize == defaultSize ? 0 : savedSize))
                {
                    pageSizeBox.SelectedItem = item;
                }
            }
        }

        var panel = new StackPanel { Spacing = 12 };
        panel.Children.Add(SettingsUi.Label(
            Localized("TabLayout.CardOptions.Note",
                "A card with one form keeps its shipped presentation. Page size applies to history lists that paginate."),
            "HisLabelTextStyle", muted: true));
        if (viewChoices.Count > 1)
        {
            panel.Children.Add(SettingsUi.Row(
                Localized("TabLayout.CardOptions.ViewType", "Card view"), viewBox));
        }

        if (pageSizeAvailable)
        {
            panel.Children.Add(SettingsUi.Row(
                Localized("TabLayout.CardOptions.PageSize", "Rows per page"), pageSizeBox));
        }

        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            RequestedTheme = ActualTheme,
            PrimaryButtonStyle = (Style)Application.Current.Resources["HisPrimaryButtonStyle"],
            CloseButtonStyle = (Style)Application.Current.Resources["HisOutlinedButtonStyle"],
            Title = string.Format(
                System.Globalization.CultureInfo.CurrentCulture,
                Localized("TabLayout.CardOptions.Title", "Options for {0}"), row.Title),
            Content = panel,
            PrimaryButtonText = Localized("TabLayout.CardOptions.Save", "Save"),
            CloseButtonText = Localized("TabLayout.Cancel", "Cancel"),
            DefaultButton = ContentDialogButton.Primary
        };

        ContentDialogResult result;
        try
        {
            result = await dialog.ShowAsync();
        }
        catch (InvalidOperationException)
        {
            return;
        }

        if (result != ContentDialogResult.Primary)
        {
            return;
        }

        var selectedView = viewBox.SelectedItem is ComboBoxItem { Tag: CardViewType type }
            ? type : currentView;
        var selectedSize = pageSizeBox.SelectedItem is ComboBoxItem { Tag: int size } ? size : 0;
        Commit(() =>
        {
            if (selectedView != currentView)
            {
                current.SetViewType(selectedView, row.Item, selectedTab);
            }

            if (pageSizeAvailable)
            {
                preferences.Set(
                    SettingsPreferences.HistoryPageSizes,
                    HistoryPageSizeMap.Write(
                        preferences.Get(SettingsPreferences.HistoryPageSizes),
                        row.Item,
                        selectedSize));
            }
        }, (row.Item, "CardOptions"));
    }

    private void OnMoveCardUpClick(object sender, RoutedEventArgs e) => MoveCard(sender, -1, "MoveUp");

    private void OnMoveCardDownClick(object sender, RoutedEventArgs e) => MoveCard(sender, 1, "MoveDown");

    private void MoveCard(object sender, int offset, string automationId)
    {
        if (sender is not FrameworkElement { Tag: TabCardRow row })
        {
            return;
        }

        Commit(() => editor!.MoveCard(row.Item, selectedTab, offset), (row.Item, automationId));
    }

    private void OnRemoveCardClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: TabCardRow row })
        {
            return;
        }

        Commit(() => editor!.SetPlaced(row.Item, selectedTab, false));
    }

    // MARK: - Keyboard focus

    /// <summary>
    /// Rebuilding the list recreates its rows, which drops keyboard focus. The control that was
    /// used is focused again after the rebuild, so Up and Down can be pressed in turn.
    /// </summary>
    private void RestorePendingCardFocus()
    {
        if (pendingCardFocus is not { } pending)
        {
            return;
        }

        pendingCardFocus = null;
        CardList.UpdateLayout();
        if (cardRows.FirstOrDefault(row => row.Item == pending.Item) is not { } target
            || CardList.ContainerFromItem(target) is not DependencyObject container)
        {
            return;
        }

        FindControl(container, pending.AutomationId)?.Focus(FocusState.Keyboard);
    }

    private static ButtonBase? FindControl(DependencyObject root, string automationId)
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is ButtonBase control && AutomationProperties.GetAutomationId(control) == automationId)
            {
                return control;
            }

            if (FindControl(child, automationId) is { } nested)
            {
                return nested;
            }
        }

        return null;
    }

    // MARK: - Text

    /// <summary>Reads a localized string, or the English fallback until the resource ships.</summary>
    private static string Localized(string key, string fallback, params object[] arguments)
    {
        var text = AppStrings.Get(key, fallback);
        return arguments.Length == 0 ? text : string.Format(CultureInfo.CurrentCulture, text, arguments);
    }
}
