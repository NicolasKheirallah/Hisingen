using System.Globalization;
using Hisingen.App.Platform;
using Hisingen.App.Views;
using Hisingen.App.Views.Controls;
using Hisingen.App.Views.Settings;
using Hisingen.Domain;
using Hisingen.Persistence.Commands;
using Hisingen.Persistence.Preferences;
using Hisingen.Persistence.Providers;
using Hisingen.Persistence.Refresh;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace Hisingen.App.Views
{

    /// <summary>Which shipped renderer draws a composed card.</summary>
    public enum ComposedCardRendererKind
    {
        Header,
        NowDetail,
        NowCharging,
        ChargingPlanner,
        HomeCharger,
        Receipts,
        PlanControls,
        Unavailable
    }

    /// <summary>
    /// The card-to-renderer map. A reader-built tab may only place standalone cards, but a stored
    /// layout can still name anything; an item with no live renderer gets an explicit unavailable
    /// card instead of a catalogue placeholder.
    /// </summary>
    public static class ComposedCardRenderers
    {
        public static ComposedCardRendererKind For(TabItemId item)
        {
            var canonical = TabCatalog.Canonical(item);
            if (TabCatalog.IsHeader(canonical))
            {
                return ComposedCardRendererKind.Header;
            }

            if (!TabCatalog.PortableCards.Contains(canonical))
            {
                return ComposedCardRendererKind.Unavailable;
            }

            return canonical switch
            {
                TabItemId.ControlsChargingPlanner => ComposedCardRendererKind.ChargingPlanner,
                TabItemId.VehicleHomeCharger => ComposedCardRendererKind.HomeCharger,
                TabItemId.VehicleReceipts => ComposedCardRendererKind.Receipts,
                TabItemId.ControlsClimate or TabItemId.ControlsAccess
                    or TabItemId.ControlsWindowsLocate or TabItemId.ControlsOta
                    => ComposedCardRendererKind.PlanControls,
                TabItemId.VehicleCharging => ComposedCardRendererKind.NowCharging,
                TabItemId.VehicleHero or TabItemId.VehicleOpenings or TabItemId.VehicleTyres
                    or TabItemId.VehicleReadiness or TabItemId.VehicleLocation
                    or TabItemId.VehicleWeather or TabItemId.VehicleAttention
                    or TabItemId.VehicleSwitcher
                    => ComposedCardRendererKind.NowDetail,
                _ => ComposedCardRendererKind.Unavailable
            };
        }
    }

    /// <summary>
    /// A reader-built tab. Every placed card resolves to the renderer the shipped surface uses:
    /// Now's detail and charging views, Plan's control sections, and the shared planner, home-charger
    /// and receipt controls. Cards with no live renderer are named as unavailable, not faked.
    /// </summary>
    internal sealed class ComposedTabPage : UserControl
    {
        private readonly StackPanel cards;
        private readonly DispatcherQueueTimer? refreshTimer;
        private readonly List<LiveCard> liveCards = [];
        private TabRuntimeTab? tab;
        private ShellSnapshot? snapshot;
        private TabComposition composition = TabComposition.Default;

        /// <summary>Cadence of the shell-snapshot poll while the host window is visible.</summary>
        internal static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(4);

        /// <summary>The poll runs only while the hosting window can be seen.</summary>
        internal static bool ShouldPoll(bool hostVisible) => hostVisible;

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

            refreshTimer = DispatcherQueue.CreateTimer();
            refreshTimer.Interval = PollInterval;
            refreshTimer.IsRepeating = true;
            refreshTimer.Tick += (_, _) =>
            {
                // A hidden or minimized host has nothing to repaint; the next Loaded or
                // visible tick catches up from the shell's current snapshot.
                if (ShouldPoll(XamlRoot?.IsHostVisible ?? true))
                {
                    RefreshFromShell(force: false);
                }
            };
            Loaded += (_, _) =>
            {
                RefreshFromShell(force: false);
                refreshTimer.Start();
            };
            Unloaded += (_, _) => refreshTimer.Stop();
        }

        /// <summary>Raised when an unavailable card asks to open the shipped tab that owns it.</summary>
        public event EventHandler<ViewSurface>? OpenSourceRequested;

        public void Apply(TabRuntimeTab value)
        {
            ArgumentNullException.ThrowIfNull(value);
            tab = value;
            composition = ComposedShellData.Composition;
            snapshot = ComposedShellData.Current;
            Rebuild();
        }

        private void RefreshFromShell(bool force = true)
        {
            if (tab is null)
            {
                return;
            }

            var current = ComposedShellData.Current;
            if (!force && ReferenceEquals(current, snapshot) && liveCards.Count > 0)
            {
                return;
            }

            var hadSnapshot = snapshot is not null;
            snapshot = current;
            if (hadSnapshot == (current is not null))
            {
                if (current is not null && liveCards.Count > 0)
                {
                    foreach (var card in liveCards)
                    {
                        card.Update(current);
                    }
                }

                return;
            }

            Rebuild();
        }

        private void Rebuild()
        {
            if (tab is null)
            {
                return;
            }

            cards.Children.Clear();
            liveCards.Clear();
            var cardCount = 0;
            foreach (var item in tab.Items)
            {
                if (TabCatalog.Entry(item) is not { } entry)
                {
                    cards.Children.Add(UnavailableCard(TabCatalog.Id(item), null));
                    continue;
                }

                if (entry.Kind == TabItemKind.Header)
                {
                    cards.Children.Add(item == TabItemId.VehicleSwitcher
                        ? SwitcherHeader(snapshot)
                        : Header(entry.Title));
                    continue;
                }

                AddCard(item, entry);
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

        private void AddCard(TabItemId item, TabEntry entry)
        {
            var renderer = ComposedCardRenderers.For(item);
            if (snapshot is null && renderer is not ComposedCardRendererKind.Unavailable)
            {
                cards.Children.Add(UnavailableCard(entry.Title,
                    AppStrings.Get("TabLayout.CardNoReading",
                        "The car has not reported this card yet. Sign in or refresh to fill it."), entry));
                return;
            }

            var summary = composition.ViewType(item, tab!.Ref) == CardViewType.Summary;
            switch (renderer)
            {
                case ComposedCardRendererKind.ChargingPlanner:
                    cards.Children.Add(PlannerCard(entry));
                    break;
                case ComposedCardRendererKind.HomeCharger:
                    cards.Children.Add(HomeChargerCardView(entry, summary));
                    break;
                case ComposedCardRendererKind.Receipts:
                    cards.Children.Add(ReceiptsCard(entry));
                    break;
                case ComposedCardRendererKind.PlanControls:
                    cards.Children.Add(PlanControlsCard(entry, item));
                    break;
                case ComposedCardRendererKind.NowCharging:
                    cards.Children.Add(ChargingDetailCard(entry, item, summary));
                    break;
                case ComposedCardRendererKind.NowDetail:
                    cards.Children.Add(DetailCard(entry, item, summary));
                    break;
                default:
                    cards.Children.Add(UnavailableCard(entry.Title, UnavailableReason(), entry));
                    break;
            }
        }

        private UIElement DetailCard(TabEntry entry, TabItemId item, bool summary)
        {
            var heading = new TextBlock { Text = entry.Title, TextWrapping = TextWrapping.Wrap };
            ApplyStyle(heading, "HisSectionHeadingTextStyle");
            AutomationProperties.SetHeadingLevel(heading, AutomationHeadingLevel.Level2);
            var body = new TextBlock { TextWrapping = TextWrapping.Wrap };
            ApplyStyle(body, "HisBodyTextStyle");
            var link = new HyperlinkButton
            {
                Content = AppStrings.Get("Car.Info.OpenMaps", "Open in Maps"),
                Visibility = Visibility.Collapsed
            };
            var stack = new StackPanel { Spacing = 8 };
            CarArtwork? artwork = null;
            if (item == TabItemId.VehicleHero)
            {
                artwork = new CarArtwork();
                stack.Children.Add(artwork);
            }

            stack.Children.Add(heading);
            stack.Children.Add(new Rectangle { Style = Resource<Style>("HisHairline") });
            stack.Children.Add(body);
            stack.Children.Add(link);

            void Update(ShellSnapshot current)
            {
                var now = current.Now;
                if (artwork is not null)
                {
                    artwork.ModelName = now.ModelName;
                    artwork.Image = now.VehicleImage;
                    artwork.Visibility = now.VehicleImage is not null
                        || !string.IsNullOrWhiteSpace(now.ModelName)
                            ? Visibility.Visible : Visibility.Collapsed;
                }

                var (title, lines, target) = DetailContent(item, now);
                heading.Text = title ?? entry.Title;
                body.Text = lines.Count == 0
                    ? NotReported()
                    : string.Join(Environment.NewLine, summary ? lines.Take(1) : lines);
                link.NavigateUri = target;
                link.Visibility = target is null ? Visibility.Collapsed : Visibility.Visible;
            }

            Update(snapshot!);
            liveCards.Add(new LiveCard(item, Update));
            return Frame(stack, entry.Title);
        }

        private UIElement ChargingDetailCard(TabEntry entry, TabItemId item, bool summary)
        {
            var fallback = new TextBlock { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
            ApplyStyle(fallback, "HisBodyTextStyle");
            var charging = new NowChargingCard { Visibility = Visibility.Collapsed };
            var stack = new StackPanel { Spacing = 8 };
            stack.Children.Add(charging);
            stack.Children.Add(fallback);

            void Update(ShellSnapshot current)
            {
                var now = current.Now;
                var card = now.DetailCards?.GetValueOrDefault(NowCardKind.Charging);
                if (card?.Charging is { } detail)
                {
                    charging.Visibility = Visibility.Visible;
                    fallback.Visibility = Visibility.Collapsed;
                    var active = now.ChargingState.IsActivelyCharging()
                        && !now.IsCached && !now.IsOffline && !now.IsStale;
                    charging.Apply(
                        card.Heading,
                        detail,
                        summary,
                        active,
                        now.IsCached || now.IsOffline || now.IsStale,
                        now.ReducedMotion,
                        null,
                        AppStrings.Get("NowBatteryLabel.Text", "Battery"),
                        AppStrings.Get("ChargingMiniPanelChargeLine.AutomationProperties.Name", "Charging progress"));
                    return;
                }

                charging.Visibility = Visibility.Collapsed;
                fallback.Text = NotReported();
                fallback.Visibility = Visibility.Visible;
            }

            Update(snapshot!);
            liveCards.Add(new LiveCard(item, Update));
            return Frame(stack, entry.Title);
        }

        private UIElement PlannerCard(TabEntry entry)
        {
            var card = new ChargingPlannerCard
            {
                ViewModel = snapshot!.Planner ?? new ChargingPlannerViewModel(),
                ReducedMotion = !NowMotion.AnimationsEnabled,
                ShowOpenInPlan = true
            };
            card.OpenPlanRequested += (_, _) => ComposedShellBridge.Navigate(ViewSurface.Plan);
            var unavailable = UnavailableCard(entry.Title,
                AppStrings.Get("TabLayout.NoPlanner",
                    "No charging plan is available. Connect a price source and enable the smart charging planner."));
            var stack = new StackPanel { Spacing = 8 };
            stack.Children.Add(unavailable);
            stack.Children.Add(card);

            void Update(ShellSnapshot current)
            {
                var hasPlan = current.Planner is not null;
                card.ViewModel = current.Planner ?? new ChargingPlannerViewModel();
                card.ReducedMotion = !NowMotion.AnimationsEnabled;
                card.Visibility = hasPlan ? Visibility.Visible : Visibility.Collapsed;
                unavailable.Visibility = hasPlan ? Visibility.Collapsed : Visibility.Visible;
            }

            Update(snapshot!);
            liveCards.Add(new LiveCard(entry.Id, Update));
            return Frame(stack, entry.Title);
        }

        private UIElement HomeChargerCardView(TabEntry entry, bool summary)
        {
            var card = new HomeChargerCard
            {
                ViewModel = snapshot!.HomeCharger ?? new HomeChargerViewModel(),
                IsSummary = summary,
                ReducedMotion = !NowMotion.AnimationsEnabled
            };
            card.SignInRequested += (_, _) => ComposedShellBridge.Settings("homeCharging");
            card.ChargeNowRequested += (_, _) => ComposedShellBridge.HomeCharger(NowHomeChargerAction.ChargeNow);
            card.PauseRequested += (_, _) => ComposedShellBridge.HomeCharger(NowHomeChargerAction.Pause);
            card.ResumeRequested += (_, _) => ComposedShellBridge.HomeCharger(NowHomeChargerAction.Resume);
            card.EditPlanRequested += (_, _) => ComposedShellBridge.HomeCharger(NowHomeChargerAction.EditPlan);
            card.OpenPlanRequested += (_, _) => ComposedShellBridge.Navigate(ViewSurface.Plan);
            var unavailable = UnavailableCard(entry.Title,
                AppStrings.Get("TabLayout.NoHomeCharger",
                    "No home charger is paired with this car. Pair one in Settings."));
            var stack = new StackPanel { Spacing = 8 };
            stack.Children.Add(unavailable);
            stack.Children.Add(card);

            void Update(ShellSnapshot current)
            {
                var hasCharger = current.HomeCharger is not null;
                card.ViewModel = current.HomeCharger ?? new HomeChargerViewModel();
                card.IsSummary = summary;
                card.ReducedMotion = !NowMotion.AnimationsEnabled;
                card.Visibility = hasCharger ? Visibility.Visible : Visibility.Collapsed;
                unavailable.Visibility = hasCharger ? Visibility.Collapsed : Visibility.Visible;
            }

            Update(snapshot!);
            liveCards.Add(new LiveCard(entry.Id, Update));
            return Frame(stack, entry.Title);
        }

        private UIElement ReceiptsCard(TabEntry entry)
        {
            var list = new StackPanel { Spacing = 8 };
            var empty = new TextBlock
            {
                Text = AppStrings.Get("TabLayout.NoReceipts", "No command receipts are waiting."),
                TextWrapping = TextWrapping.Wrap,
                Visibility = Visibility.Collapsed
            };
            ApplyStyle(empty, "HisBodyTextStyle");
            var stack = new StackPanel { Spacing = 8 };
            stack.Children.Add(list);
            stack.Children.Add(empty);

            void Update(ShellSnapshot current)
            {
                list.Children.Clear();
                var receipts = current.Now.Receipts
                    ?? (current.Now.Receipt is { } one
                        ? new[] { one }
                        : Array.Empty<CommandReceiptViewModel>());
                foreach (var receipt in receipts)
                {
                    var card = new CommandReceiptCard
                    {
                        ViewModel = receipt,
                        ReducedMotion = !NowMotion.AnimationsEnabled
                    };
                    WireReceipt(card);
                    list.Children.Add(card);
                }

                empty.Visibility = receipts.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            }

            Update(snapshot!);
            liveCards.Add(new LiveCard(entry.Id, Update));
            return Frame(stack, entry.Title);
        }

        private void WireReceipt(CommandReceiptCard card)
        {
            card.VerifyRequested += (_, _) => ComposedShellBridge.Receipt(new NowReceiptActionRequest(
                NowReceiptAction.Verify, card.ViewModel?.ReceiptId));
            card.DismissRequested += (_, _) => ComposedShellBridge.Receipt(new NowReceiptActionRequest(
                NowReceiptAction.Dismiss, card.ViewModel?.ReceiptId));
            card.RetryRequested += (_, _) => ComposedShellBridge.Receipt(new NowReceiptActionRequest(
                NowReceiptAction.Retry, card.ViewModel?.ReceiptId));
            card.AuthorizeRequested += (_, _) => ComposedShellBridge.Receipt(new NowReceiptActionRequest(
                NowReceiptAction.Authorize, card.ViewModel?.ReceiptId));
            card.UndoRequested += (_, _) => ComposedShellBridge.Receipt(new NowReceiptActionRequest(
                NowReceiptAction.Undo, card.ViewModel?.ReceiptId));
            card.DismissFeedbackRequested += (_, _) => ComposedShellBridge.Receipt(new NowReceiptActionRequest(
                NowReceiptAction.DismissFeedback, card.ViewModel?.ReceiptId));
        }

        private UIElement PlanControlsCard(TabEntry entry, TabItemId item)
        {
            var page = new PlanPage();
            var single = new TabComposition(composition);
            single.TabContents[tab!.Ref.StorageKey] = [item];
            page.ApplyComposedLayout(tab.Ref, single);
            page.ApplyComposedSnapshot(snapshot!);
            page.NavigateRequested += (_, surface) => ComposedShellBridge.Navigate(surface);
            page.SettingsRequested += (_, destination) => ComposedShellBridge.Settings(destination);
            page.ChargingCommandRequested += (_, request) => ComposedShellBridge.PlanCommand(page, request);
            page.HomeChargerActionRequested += (_, action) => ComposedShellBridge.HomeCharger(action);
            page.ReceiptActionRequested += (_, request) => ComposedShellBridge.Receipt(request);
            page.PlannerOpenPlanRequested += (_, _) => ComposedShellBridge.Navigate(ViewSurface.Plan);
            FlattenPage(page);
            var unavailable = UnavailableCard(entry.Title,
                AppStrings.Get("TabLayout.FeatureOff", "This card is switched off in Settings."));
            var stack = new StackPanel { Spacing = 8 };
            stack.Children.Add(unavailable);
            stack.Children.Add(page);

            void Update(ShellSnapshot current)
            {
                var enabled = entry.Feature is not { } feature
                    || current.EnabledFeatures.Contains(AppFeatures.Id(feature));
                page.ApplyComposedSnapshot(current);
                page.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
                unavailable.Visibility = enabled ? Visibility.Collapsed : Visibility.Visible;
            }

            Update(snapshot!);
            liveCards.Add(new LiveCard(item, Update));
            return Frame(stack, entry.Title);
        }

        private UIElement SwitcherHeader(ShellSnapshot? current)
        {
            var cars = current?.Now.Cars;
            if (cars is not { Count: > 1 })
            {
                return Header(TabCatalog.Entry(TabItemId.VehicleSwitcher)?.Title ?? AppStrings.Get("Parity.Vehicles", AppStrings.Get("Parity.Vehicles", "Vehicles")));
            }

            var panel = new NowWrapPanel { HorizontalSpacing = 24, VerticalSpacing = 8 };
            foreach (var car in cars)
            {
                var selected = string.Equals(car.Id, current!.Now.SelectedCarId, StringComparison.Ordinal);
                var button = new Button
                {
                    Content = car.Name,
                    Style = Resource<Style>("HisTextButtonStyle"),
                    Padding = new Thickness(0, 6, 0, 6),
                    FontWeight = selected
                        ? Microsoft.UI.Text.FontWeights.SemiBold
                        : Microsoft.UI.Text.FontWeights.Normal,
                    Foreground = selected
                        ? Resource<Brush>("HisingenInkBrush")
                        : Resource<Brush>("HisingenMutedBrush")
                };
                AutomationProperties.SetName(button, car.Name);
                if (selected)
                {
                    AutomationProperties.SetItemStatus(button,
                        AppStrings.Get("NowVehicleSelected", "Selected"));
                }

                var id = car.Id;
                button.Click += (_, _) => ComposedShellBridge.CarSelected(id);
                panel.Children.Add(button);
            }

            return panel;
        }

        private UIElement UnavailableCard(string title, string? reason, TabEntry? entry = null)
        {
            var heading = new TextBlock { Text = title, TextWrapping = TextWrapping.Wrap };
            ApplyStyle(heading, "HisCardTitleTextStyle");
            AutomationProperties.SetHeadingLevel(heading, AutomationHeadingLevel.Level2);
            var detail = new TextBlock
            {
                Text = reason ?? UnavailableReason(),
                TextWrapping = TextWrapping.Wrap
            };
            ApplyStyle(detail, "HisBodyTextStyle");
            var stack = new StackPanel { Spacing = 6 };
            stack.Children.Add(heading);
            stack.Children.Add(detail);
            if (entry is not null)
            {
                var source = ViewSurfaces.FromTab(entry.SourceTab);
                var open = new Button
                {
                    Content = string.Format(
                        CultureInfo.CurrentCulture,
                        AppStrings.Get("TabLayout.OpenIn", "Open in {0}"),
                        BuiltInTabs.Title(entry.SourceTab)),
                    Style = Resource<Style>("HisOutlinedButtonStyle"),
                    HorizontalAlignment = HorizontalAlignment.Left
                };
                AutomationProperties.SetName(open, string.Format(
                    CultureInfo.CurrentCulture,
                    AppStrings.Get("TabLayout.OpenIn.Name", "Open {0} in {1}"),
                    entry.Title,
                    BuiltInTabs.Title(entry.SourceTab)));
                open.Click += (_, _) => OpenSourceRequested?.Invoke(this, source);
                stack.Children.Add(open);
            }

            var border = Frame(stack, title);
            AutomationProperties.SetHelpText(border, detail.Text);
            return border;
        }

        private static string UnavailableReason() =>
            AppStrings.Get("TabLayout.CardUnavailable",
                "This card has no renderer on a custom tab in this build.");

        private static string NotReported() =>
            AppStrings.Get("PlanPortableNotReported", "Not reported by the car.");

        private static (string? Title, IReadOnlyList<string> Lines, Uri? Link) DetailContent(
            TabItemId item, NowVehicleSnapshot now)
        {
            if (DetailKind(item) is { } kind)
            {
                var card = now.DetailCards?.GetValueOrDefault(kind);
                if (card is null)
                {
                    return (null, Array.Empty<string>(), null);
                }

                if (kind == NowCardKind.Location && now.PrivacyRedaction)
                {
                    return (card.Heading,
                        new[]
                        {
                        AppStrings.Get("PlanPortableLocationHidden",
                            "Location is hidden while privacy redaction is on.")
                        }, null);
                }

                return (card.Heading,
                    card.Lines.Where(line => !string.IsNullOrWhiteSpace(line)).ToArray(),
                    kind == NowCardKind.Location ? card.Link : null);
            }

            return item switch
            {
                TabItemId.VehicleHero => (null, HeroLines(now), null),
                TabItemId.VehicleWeather => (null, WeatherLines(now), null),
                TabItemId.VehicleReadiness => (null, ReadinessLines(now), null),
                TabItemId.VehicleAttention => (null, AttentionLines(now), null),
                _ => (null, Array.Empty<string>(), null)
            };
        }

        private static NowCardKind? DetailKind(TabItemId item) => item switch
        {
            TabItemId.VehicleCharging => NowCardKind.Charging,
            TabItemId.VehicleOpenings => NowCardKind.Openings,
            TabItemId.VehicleTyres => NowCardKind.Tyres,
            TabItemId.VehicleLocation => NowCardKind.Location,
            _ => null
        };

        private static IReadOnlyList<string> HeroLines(NowVehicleSnapshot now)
        {
            var lines = new List<string>();
            AddLine(lines, now.ModelTitle);
            AddLine(lines, now.ModelName);
            if (!now.PrivacyRedaction)
            {
                AddLine(lines, now.VehicleIdentityText);
            }

            AddLine(lines, now.BatteryText);
            AddLine(lines, now.RangeText);
            AddLine(lines, now.FreshnessText);
            return lines;
        }

        private static IReadOnlyList<string> WeatherLines(NowVehicleSnapshot now)
        {
            var lines = new List<string>();
            // The condition field carries a packed newline block whose readout already names
            // the outside temperature; split it like NowPage instead of prepending the
            // temperature and drawing it twice.
            if (!string.IsNullOrWhiteSpace(now.WeatherConditionText))
            {
                lines.AddRange(now.WeatherConditionText!
                    .Split('\n', StringSplitOptions.RemoveEmptyEntries)
                    .Select(line => line.Trim())
                    .Where(line => line.Length > 0));
            }

            if (!string.IsNullOrWhiteSpace(now.WeatherTemperatureText)
                && !lines.Any(line => line.Contains(
                    now.WeatherTemperatureText.Trim(), StringComparison.Ordinal)))
            {
                lines.Insert(0, now.WeatherTemperatureText.Trim());
            }

            AddLine(lines, now.WeatherObservedText);
            // Same stale/cached condition as NowPage.RenderWeatherReadout.
            if (now.IsCached || now.IsStale)
            {
                AddLine(lines, AppStrings.Get("NowWeatherLastKnown", "Last known readings"));
            }

            return lines;
        }

        private static IReadOnlyList<string> ReadinessLines(NowVehicleSnapshot now)
        {
            var lines = new List<string>();
            AddLine(lines, now.ReadinessText);
            AddLine(lines, now.DepartureText);
            AddLine(lines, now.RangeForecastText);
            AddLine(lines, now.DepartureAdviceText);
            return lines;
        }

        private static IReadOnlyList<string> AttentionLines(NowVehicleSnapshot now)
        {
            var lines = new List<string>();
            AddLine(lines, now.AttentionText);
            AddLine(lines, now.ErrorText);
            return lines;
        }

        private static void AddLine(List<string> lines, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                lines.Add(value.Trim());
            }
        }

        private static void FlattenPage(Page page)
        {
            page.Background = null;
            page.HorizontalAlignment = HorizontalAlignment.Stretch;
            if (page.Content is ScrollViewer scroll)
            {
                scroll.VerticalScrollMode = ScrollMode.Disabled;
                scroll.VerticalScrollBarVisibility = ScrollBarVisibility.Hidden;
                scroll.HorizontalScrollMode = ScrollMode.Disabled;
                scroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden;
            }
        }

        private UIElement Frame(UIElement content, string automationName)
        {
            var border = new Border
            {
                Child = content,
                Padding = new Thickness(16),
                BorderThickness = new Thickness(1),
                BorderBrush = Resource<Brush>("HisingenHairlineBrush"),
                Background = Resource<Brush>("HisingenStudioBrush")
            };
            AutomationProperties.SetName(border, automationName);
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

        private sealed record LiveCard(TabItemId Item, Action<ShellSnapshot> Update);
    }

    /// <summary>Reads the host projection the composed cards draw from.</summary>
    internal static class ComposedShellData
    {
        public static ShellSnapshot? Current => (Application.Current as App)?.ComposedSnapshot;

        public static TabComposition Composition =>
            (Application.Current as App)?.ComposedComposition ?? TabComposition.Default;
    }

    /// <summary>Routes a composed card's action through the same host path the shipped pages use.</summary>
    internal static class ComposedShellBridge
    {
        public static void Navigate(ViewSurface surface) =>
            (Application.Current as App)?.ComposedWindow?.ForwardComposedNavigate(surface);

        public static void Settings(string stableId) =>
            (Application.Current as App)?.ComposedWindow?.ForwardComposedSettings(stableId);

        public static void CarSelected(string id) =>
            (Application.Current as App)?.ComposedWindow?.ForwardComposedCarSelected(id);

        public static void QuickControl(NowCommandRequest request) =>
            (Application.Current as App)?.ComposedWindow?.ForwardComposedQuickControl(request);

        public static void Receipt(NowReceiptActionRequest request) =>
            (Application.Current as App)?.ComposedWindow?.ForwardComposedReceipt(request);

        public static void PlanCommand(PlanPage page, PlanChargingRequest request) =>
            (Application.Current as App)?.ComposedWindow?.ForwardComposedPlanCommand(page, request);

        public static void HomeCharger(NowHomeChargerAction action) =>
            (Application.Current as App)?.ComposedWindow?.ForwardComposedHomeCharger(action);
    }

}

namespace Hisingen.App
{

    /// <summary>
    /// The shell bridge composed cards need. It lives beside the renderer so a reader-built tab can
    /// reach the same projection, command gate and navigation the shipped pages use without a second
    /// data path or a direct provider dependency.
    /// </summary>
    public sealed partial class App
    {
        internal ShellSnapshot? ComposedSnapshot => lastSnapshot;

        internal MainWindow? ComposedWindow => window;

        internal TabComposition ComposedComposition => TabComposition.FromJson(
            TryGetPreference(TabLayoutSection.CompositionKey, string.Empty));

        internal PreferencesStore? ComposedPreferences => preferences;

        internal void ConfigureComposedPlanClimate(PlanPage page)
        {
            var scope = session?.SelectedScope();
            ConfigurePlanClimateHeat(page, scope);
            if (scope?.Provider == ProviderRegistry.PolestarProviderName
                && preferences is { } store)
            {
                page.ConfigureClimateTemperature(
                    store.Get(PreferenceKeys.RemoteClimateTemperature),
                    degrees =>
                    {
                        if (session?.SelectedScope() != scope)
                        {
                            return;
                        }

                        store.Set(PreferenceKeys.RemoteClimateTemperature, degrees);
                        PresentSettingsChange();
                    });
                return;
            }

            page.ConfigureClimateTemperature(null, null);
        }
    }

    public sealed partial class MainWindow
    {
        internal void ForwardComposedNavigate(ViewSurface surface) => SelectSurface(surface);

        internal void ForwardComposedSettings(string stableId) => OnSettingsRequested(this, stableId);

        internal void ForwardComposedCarSelected(string id) => NowCarSelected?.Invoke(id);

        internal void ForwardComposedQuickControl(NowCommandRequest request) => RequestQuickControl(request);

        internal void ForwardComposedReceipt(NowReceiptActionRequest request) => HandleReceiptAction(request);

        internal void ForwardComposedPlanCommand(PlanPage page, PlanChargingRequest request) =>
            OnPlanChargingCommandRequested(page, request);

        internal void ForwardComposedHomeCharger(NowHomeChargerAction action)
        {
            if (action == NowHomeChargerAction.SignIn)
            {
                OnSettingsRequested(this, "homeCharging");
                return;
            }

            if (action is NowHomeChargerAction.OpenPlan or NowHomeChargerAction.EditPlan)
            {
                SelectSurface(ViewSurface.Plan);
                return;
            }

            if (lastNowSnapshot?.SelectedCarId is { } selected
                && Application.Current is App app)
            {
                AsyncFaults.FireAndForget("request-now-charger-action", () => app.RequestNowChargerActionAsync(selected, action));
            }
        }
    }
}
