using Hisingen.App.Platform;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using Hisingen.App.Views.Car;
using Hisingen.App.Views.Controls;
using Hisingen.Domain;
using Hisingen.Persistence.Commands;
using Hisingen.Persistence.Providers;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.Windows.ApplicationModel.Resources;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.Storage;
using Windows.Storage.Streams;
using Windows.System;

namespace Hisingen.App.Views;

/// <summary>
/// Read-only Car surface. The model and year are the title; each Info section is a group of
/// figure-over-label rows with its source and age beneath. A field the car did not report is an
/// explicit absence with a reason, never a zero or a guessed date. The provenance notice, reading
/// status expander and jump menu stay available in every filter.
/// </summary>
public sealed partial class CarPage : Page
{
    private enum TyreLayoutTag
    {
        Wide,
        Stacked
    }

    private static readonly HttpClient HeroImageClient = new() { Timeout = TimeSpan.FromSeconds(30) };

    private readonly ObservableCollection<CarSpecificationRow> rows = [];
    private readonly ObservableCollection<CarInfoSection> sectionItems = [];
    private readonly CarHeroImageCache heroImageFiles = new(DownloadHeroImageAsync);
    private readonly ObservableCollection<CarCommandCard> commandCards = [];
    private readonly ObservableCollection<object> cardItems = [];
    private TabComposition composition = TabComposition.Default;
    private readonly ObservableCollection<CarSpecFigure> specFigures = [];
    private readonly ObservableCollection<CarHeroAngle> heroAngles = [];
    private IReadOnlyList<CarRender> galleryRenders = [];
    private IReadOnlyList<CarInfoSection> allSections = [];
    private IReadOnlyList<CarJumpEntry> jumpEntries = [];
    private CarInfoDetails? details;
    private bool commandHostAvailable;
    private string commandFeedbackText = string.Empty;
    private CarInfoSegment segment = CarInfoSegment.All;
    private string heroView = "exterior";
    private int? heroAngleCode;
    private bool isLoading;
    private bool reduceMotion;
    private bool rebuildQueued;
    private string? lastBuiltSignature;
    private DateTimeOffset? nowOverride;
    private FormatPolicy format = CreateFormat();
    private string reportNoticeText = string.Empty;
    private string sectionResultAnchor = string.Empty;
    private string sectionResultText = string.Empty;
    private Func<Uri, Task<bool>>? uriLauncher;
    private string? displayModel;

    public CarPage()
    {
        InitializeComponent();
        // The selector is also bound in XAML, but assigning its templates here is the reliable
        // path: a null selector template makes the presenter fall back to ToString().
        if (Resources["CarCardSelector"] is CarCardTemplateSelector cardSelector)
        {
            cardSelector.SectionTemplate = (DataTemplate)Resources["CarSectionCardTemplate"];
            cardSelector.CommandTemplate = (DataTemplate)Resources["CarCommandCardTemplate"];
        }
        try
        {
            reduceMotion = !new Windows.UI.ViewManagement.UISettings().AnimationsEnabled;
        }
        catch (Exception)
        {
            reduceMotion = false;
        }

        SectionJump.Content = Text("Car.Info.JumpTo", "Jump to");
        AutomationProperties.SetName(SectionJump, Text("CarSectionJump.AutomationProperties.Name", "Jump to a specification section"));
        AutomationProperties.SetHelpText(SectionJump, JumpHelpText);
        ReportMenu.Content = Text("Car.Info.Report", "Report");

        AutomationProperties.SetName(HeroPanel, Text("Car.Info.Hero.Name", "Vehicle presentation"));
        AutomationProperties.SetName(HeroColourPill, Text("Car.Info.ColourTrimPill", "Exterior colour and trim"));
        AutomationProperties.SetName(CopyVinButton, Text("Car.Info.CopyVinButton", "Copy VIN"));
        CopyVinButton.Content = Text("Car.Info.CopyVinButton", "Copy VIN");
        AutomationProperties.SetHelpText(CopyVinButton,
            Text("Car.Info.CopyVinHelp", "Copies the VIN unless privacy redaction withholds it"));
        VinLabel.Text = Text("Car.Info.VinLabel", "VIN");
        AutomationProperties.SetName(CopyReportButton, Text("Car.Info.CopyReport", "Copy vehicle report"));
        AutomationProperties.SetName(ShareReportButton, Text("Car.Info.ShareReport", "Share vehicle report"));
        AutomationProperties.SetName(SaveReportButton, Text("Car.Info.SaveReport", "Save vehicle report as PDF"));
        AutomationProperties.SetName(CopyHandoverButton, Text("Car.Info.HandoverPack", "Copy handover pack"));
        AutomationProperties.SetName(ExportHandoverButton, Text("Car.Info.ExportHandover", "Export handover folder"));
        AutomationProperties.SetName(ExportPassportButton, Text("Car.Info.ExportPassport", "Copy factory passport CSV"));
        AutomationProperties.SetName(SavePassportButton, Text("Car.Info.SavePassport", "Save factory passport CSV"));
        CopyReportButton.Text = Text("Car.Info.CopyReport", "Copy report");
        ShareReportButton.Text = Text("Car.Info.ShareReport", "Share report");
        SaveReportButton.Text = Text("Car.Info.SaveReport", "Save report (PDF)");
        CopyHandoverButton.Text = Text("Car.Info.HandoverPack", "Copy handover pack");
        ExportHandoverButton.Text = Text("Car.Info.ExportHandover", "Export handover folder");
        ExportPassportButton.Text = Text("Car.Info.ExportPassport", "Passport CSV");
        SavePassportButton.Text = Text("Car.Info.SavePassport", "Save passport CSV");
        AllSegmentButton.Content = Text("Car.Filter.All", "All");
        SpecsSegmentButton.Content = Text("Car.Filter.Specs", "Specs");
        AccessSegmentButton.Content = Text("Car.Filter.Access", "Access");
        ServiceSegmentButton.Content = Text("Car.Filter.Service", "Service");
        BatterySegmentButton.Content = Text("Car.Filter.Battery", "Battery");
        AutomationProperties.SetName(AllSegmentButton, Text("Car.Info.Segment.All", "All sections"));
        AutomationProperties.SetName(SpecsSegmentButton, Text("Car.Info.Segment.Specs", "Specifications"));
        AutomationProperties.SetName(AccessSegmentButton, Text("Car.Info.Segment.Access", "Parking and access"));
        AutomationProperties.SetName(ServiceSegmentButton, Text("Car.Info.Segment.Service", "Service and protection"));
        AutomationProperties.SetName(BatterySegmentButton, Text("Car.Info.Segment.Battery", "Battery"));
        AutomationProperties.SetName(HeroExteriorButton, Text("Car.Info.View.Exterior", "Exterior view"));
        AutomationProperties.SetName(HeroInteriorButton, Text("Car.Info.View.Interior", "Interior view"));
        HeroExteriorButton.Content = Text("Car.Info.View.Exterior", "Exterior");
        HeroInteriorButton.Content = Text("Car.Info.View.Interior", "Interior");
        InteriorPlaceholderTitle.Text = Text("Car.Info.View.Interior", "Interior view");
        InteriorPlaceholderDetail.Text = CarInfoText.NoInteriorImage;
        AutomationProperties.SetName(HeroInteriorPlaceholder,
            Text("Car.Info.InteriorPlaceholder.Name", "Interior view placeholder"));
        AutomationProperties.SetHelpText(HeroInteriorPlaceholder, CarInfoText.NoInteriorImage);

        UpdateSegmentVisuals();
        SizeChanged += OnPageSizeChanged;
        Loaded += OnPageLoaded;
        Unloaded += (_, _) => noticeTimer?.Stop();
        Rebuild();
    }

    /// <summary>
    /// Applies the saved Car composition. A section the reader switched off leaves the page and
    /// the jump menu; one switched back on returns on the next presentation.
    /// </summary>
    public void ApplyTabComposition(TabComposition value)
    {
        ArgumentNullException.ThrowIfNull(value);
        composition = value;
        if (!composition.Shows(TabItemId.InfoNavBar, TabRef.Info)
            && segment != CarInfoSegment.All)
        {
            // The filter controls live in the nav bar; hiding it cannot leave the page filtered
            // with no visible way back to All.
            segment = CarInfoSegment.All;
            UpdateSegmentVisuals();
        }

        Rebuild();
    }

    private bool Composed(string anchorId) =>
        CompositionItem(anchorId) is not { } item || composition.Shows(item, TabRef.Info);

    /// <summary>The composition item each page anchor belongs to.</summary>
    internal static TabItemId? CompositionItem(string anchorId) => CarSectionComposition.ItemFor(anchorId);

    /// <summary>
    /// The reader's saved order for a section or command card. Anything the composition does not
    /// name keeps its builder order at the end.
    /// </summary>
    private int CompositionRank(string anchorId)
    {
        if (CompositionItem(anchorId) is not { } item)
        {
            return int.MaxValue;
        }

        var order = composition.Items(TabRef.Info);
        for (var index = 0; index < order.Count; index++)
        {
            if (order[index] == item)
            {
                return index;
            }
        }

        return int.MaxValue;
    }

    private static FormatPolicy CreateFormat() =>
        new(LocaleCatalog.Resolve(CultureInfo.CurrentUICulture.Name));

    /// <summary>Applies the locale and clock preference before any time is formatted.</summary>
    public void ApplyFormatPolicy(FormatPolicy? policy)
    {
        format = policy ?? CreateFormat();
        QueueRebuild();
    }

    /// <summary>Static fallbacks keep the page readable until the resource dictionaries ship.</summary>
    internal static string Text(string key, string? fallback, params object?[] arguments)
    {
        var value = AppStrings.Find(key) ?? fallback ?? string.Empty;
        return arguments.Length == 0
            ? value
            : string.Format(CultureInfo.CurrentCulture, value, arguments);
    }

    internal static string Text(string key) => Text(key, null);

    public static readonly DependencyProperty SignedInProperty = DependencyProperty.Register(
        nameof(SignedIn), typeof(bool), typeof(CarPage), new PropertyMetadata(false, OnContextChanged));

    public static readonly DependencyProperty FeaturesEnabledProperty = DependencyProperty.Register(
        nameof(FeaturesEnabled), typeof(bool), typeof(CarPage), new PropertyMetadata(false, OnContextChanged));

    public static readonly DependencyProperty EnabledFeaturesProperty = DependencyProperty.Register(
        nameof(EnabledFeatures), typeof(IReadOnlySet<AppFeature>), typeof(CarPage),
        new PropertyMetadata(null, OnContextChanged));

    public static readonly DependencyProperty CapabilitySupportedProperty = DependencyProperty.Register(
        nameof(CapabilitySupported), typeof(bool), typeof(CarPage), new PropertyMetadata(false, OnContextChanged));

    public static readonly DependencyProperty SupportedCategoriesProperty = DependencyProperty.Register(
        nameof(SupportedCategories), typeof(IReadOnlySet<SpecificationCategory>), typeof(CarPage),
        new PropertyMetadata(null, OnContextChanged));

    public static readonly DependencyProperty VehicleSleepingProperty = DependencyProperty.Register(
        nameof(VehicleSleeping), typeof(bool), typeof(CarPage), new PropertyMetadata(false, OnContextChanged));

    public static readonly DependencyProperty PrivacyRedactionEnabledProperty = DependencyProperty.Register(
        nameof(PrivacyRedactionEnabled), typeof(bool), typeof(CarPage), new PropertyMetadata(false, OnContextChanged));

    public static readonly DependencyProperty LocationConsentEnabledProperty = DependencyProperty.Register(
        nameof(LocationConsentEnabled), typeof(bool), typeof(CarPage), new PropertyMetadata(false, OnContextChanged));

    /// <summary>Host-supplied account state. No gate flag defaults to permissive.</summary>
    public bool SignedIn
    {
        get => (bool)GetValue(SignedInProperty);
        set => SetValue(SignedInProperty, value);
    }

    public bool FeaturesEnabled
    {
        get => (bool)GetValue(FeaturesEnabledProperty);
        set => SetValue(FeaturesEnabledProperty, value);
    }

    /// <summary>
    /// The per-category data switches. The host supplies the whole set so one switched-off
    /// feature cannot hide another section; a null set keeps the older identity-only fallback.
    /// </summary>
    public IReadOnlySet<AppFeature>? EnabledFeatures
    {
        get => (IReadOnlySet<AppFeature>?)GetValue(EnabledFeaturesProperty);
        set => SetValue(EnabledFeaturesProperty, value);
    }

    /// <summary>Fallback capability answer used when the host supplies no per-category set.</summary>
    public bool CapabilitySupported
    {
        get => (bool)GetValue(CapabilitySupportedProperty);
        set => SetValue(CapabilitySupportedProperty, value);
    }

    public IReadOnlySet<SpecificationCategory>? SupportedCategories
    {
        get => (IReadOnlySet<SpecificationCategory>?)GetValue(SupportedCategoriesProperty);
        set => SetValue(SupportedCategoriesProperty, value);
    }

    /// <summary>Set by the host when the car is asleep, so old readings are labelled, not refreshed.</summary>
    public bool VehicleSleeping
    {
        get => (bool)GetValue(VehicleSleepingProperty);
        set => SetValue(VehicleSleepingProperty, value);
    }

    /// <summary>When on, VIN, registration and precise location never reach text or the clipboard.</summary>
    public bool PrivacyRedactionEnabled
    {
        get => (bool)GetValue(PrivacyRedactionEnabledProperty);
        set => SetValue(PrivacyRedactionEnabledProperty, value);
    }

    /// <summary>Maps handoffs are only offered when the reader consented to location use.</summary>
    public bool LocationConsentEnabled
    {
        get => (bool)GetValue(LocationConsentEnabledProperty);
        set => SetValue(LocationConsentEnabledProperty, value);
    }

    /// <summary>The instant relative ages count from. It follows the clock unless a host fixes it, as tests do.</summary>
    public DateTimeOffset Now
    {
        get => nowOverride ?? DateTimeOffset.UtcNow;
        set => nowOverride = value;
    }

    private static void OnContextChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        if (sender is CarPage page)
        {
            page.QueueRebuild();
        }
    }

    private bool surfaceWindowShown = true;

    /// <summary>
    /// True while the page is on screen: loaded into a window that is showing. The shell keeps
    /// every built-in page alive and swaps them in PageHost, so a hidden Car page used to be
    /// rebuilt in full on every projection (builder, sections, diagrams, hero) even though
    /// nobody could see it — and then laid out again at the tab switch that showed it. The
    /// window half is host-set (ShowExpanded/HideForPanel, like Now's ambient-motion gate)
    /// because XamlRoot exposes no AppWindow in this SDK.
    /// </summary>
    private bool IsSurfaceActive => IsLoaded && surfaceWindowShown;

    /// <summary>The shell window showed or hid; becoming visible flushes a deferred rebuild.</summary>
    internal void SetWindowShown(bool shown)
    {
        surfaceWindowShown = shown;
        if (shown)
        {
            FlushDeferredRebuild();
        }
    }

    /// <summary>
    /// Several properties usually change together, so the page is rebuilt once, after they have.
    /// Without a dispatcher (no window yet) the rebuild runs at once. While the page is
    /// off-screen the rebuild stays dirty instead of running: <see cref="FlushDeferredRebuild"/>
    /// runs it once when the page returns, at the normal priority the deferred projection
    /// already uses for the visible shell.
    /// </summary>
    private void QueueRebuild()
    {
        var active = IsSurfaceActive;
        if (rebuildQueued && !active)
        {
            return;
        }

        rebuildQueued = true;
        if (DispatcherQueue is { } queue)
        {
            if (!active)
            {
                return;
            }

            if (queue.TryEnqueue(RunQueuedRebuild))
            {
                return;
            }
        }

        RunQueuedRebuild();
    }

    private void RunQueuedRebuild()
    {
        if (!rebuildQueued)
        {
            return;
        }

        rebuildQueued = false;
        Rebuild();
    }

    /// <summary>
    /// Runs a rebuild deferred while the page was off-screen, if one is pending. Called when
    /// the page loads (tab switch) and when the shell window is shown again; enqueued at normal
    /// priority so it lands before low-priority follow-ups such as a Now section jump.
    /// </summary>
    internal void FlushDeferredRebuild()
    {
        if (!rebuildQueued)
        {
            return;
        }

        if (DispatcherQueue is { } queue && queue.TryEnqueue(RunQueuedRebuild))
        {
            return;
        }

        RunQueuedRebuild();
    }

    private void OnPageLoaded(object sender, RoutedEventArgs e) => FlushDeferredRebuild();

    /// <summary>Convenience for a host that has all of the flags at once.</summary>
    public void ApplyContext(
        bool signedIn,
        bool featuresEnabled,
        bool capabilitySupported,
        IReadOnlySet<SpecificationCategory>? supportedCategories = null,
        bool vehicleSleeping = false)
    {
        SignedIn = signedIn;
        FeaturesEnabled = featuresEnabled;
        CapabilitySupported = capabilitySupported;
        SupportedCategories = supportedCategories;
        VehicleSleeping = vehicleSleeping;
        QueueRebuild();
    }

    /// <summary>Applies the per-feature permission set for this car.</summary>
    public void ApplyFeatures(IReadOnlySet<AppFeature>? enabled)
    {
        EnabledFeatures = enabled;
        QueueRebuild();
    }

    /// <summary>
    /// The shell says whether its router, verifier and provider sink are attached. Until they
    /// are, no control card can claim a command can be sent.
    /// </summary>
    public void ApplyCommandHost(bool available)
    {
        if (commandHostAvailable == available)
        {
            return;
        }

        commandHostAvailable = available;
        QueueRebuild();
    }

    /// <summary>The rendered control cards, in the page's order.</summary>
    public ObservableCollection<CarCommandCard> CommandCards => commandCards;

    /// <summary>Command cards and Info sections in one composition order, as on macOS. A card
    /// the reader moved above a section appears above it, not in a separate container.</summary>
    public ObservableCollection<object> CardItems => cardItems;

    public Visibility CardRowsVisibility => VisibleWhen(HasContent && cardItems.Count > 0);

    public Visibility CommandCardsVisibility =>
        VisibleWhen(HasContent && commandCards.Count > 0);

    public string CommandFeedbackText => commandFeedbackText;

    public Visibility CommandFeedbackVisibility =>
        VisibleWhen(commandFeedbackText.Length > 0);

    /// <summary>The shell owns dispatch; a card only raises the command it drew as available.</summary>
    public event EventHandler<CarCommandAction>? CommandRequested;

    /// <summary>Shows the host's outcome under the control cards without claiming a delivery.</summary>
    public void ApplyCommandFeedback(CarCommandAction action, string message)
    {
        commandFeedbackText = string.IsNullOrWhiteSpace(message)
            ? string.Empty
            : $"{action.Label}: {message}";
        Refresh();
    }

    /// <summary>
    /// Re-checks a request against the exact actions the page drew. The shell calls this before
    /// dispatch, so a stale card cannot send a command the authority no longer admits.
    /// </summary>
    internal bool IsCommandAllowed(CarCommandAction action)
    {
        // The drawn cards are this check's input, so a rebuild deferred while the page was
        // off-screen runs synchronously first: a stale card must never be the authority answer.
        if (rebuildQueued)
        {
            rebuildQueued = false;
            Rebuild();
        }

        return commandHostAvailable
        && commandCards
            .SelectMany(card => card.Actions)
            .Any(candidate => candidate.IsEnabled
                && candidate.Command == action.Command
                && candidate.Parameters.Count == action.Parameters.Count
                && action.Parameters.All(pair =>
                    candidate.Parameters.GetValueOrDefault(pair.Key) == pair.Value));
    }

    /// <summary>
    /// Supplies the detail cards, warranty/service/battery records and release notes a host already
    /// holds. A null detail leaves every card in its explicit unavailable state.
    /// </summary>
    public void ApplyDetails(CarInfoDetails? supplied)
    {
        details = supplied;
        if (supplied?.LocationConsent is { } consent)
        {
            LocationConsentEnabled = consent;
        }

        QueueRebuild();
    }

    /// <summary>PreferenceKeys.PrivacyRedactionEnabled reaches the page through this seam.</summary>
    public void ApplyPrivacy(bool redact) => PrivacyRedactionEnabled = redact;

    /// <summary>PreferenceKeys.PersistLocationHistory reaches the page through this seam.</summary>
    public void ApplyLocationConsent(bool consent) => LocationConsentEnabled = consent;

    /// <summary>Optional launcher seam; the default hands maps URIs to the OS browser.</summary>
    public void SetUriLauncher(Func<Uri, Task<bool>>? launcher) => uriLauncher = launcher;

    public ViewNavigation Navigation { get; private set; } = ViewNavigation.Initial;

    public event EventHandler<ViewSurface>? NavigateRequested;

    public event EventHandler<string>? SettingsRequested;

    public VehicleSpecifications? Specifications { get; private set; }

    public FactoryBuild? Build { get; private set; }

    public bool IsLoading
    {
        get => isLoading;
        set
        {
            if (isLoading == value)
            {
                return;
            }

            isLoading = value;
            Rebuild();
        }
    }

    /// <summary>A snapshot or a build is needed before any specification or status row is shown.</summary>
    private bool HasContent => !isLoading && (Specifications is not null || Build is not null);

    public Visibility LoadingVisibility => isLoading ? Visibility.Visible : Visibility.Collapsed;

    // With no snapshot, a supplied build means a selected car with no readings; no build at all
    // means no car selected. The two notices are mutually exclusive.
    public Visibility EmptyVisibility =>
        isLoading || Specifications is not null || Build is null ? Visibility.Collapsed : Visibility.Visible;

    public Visibility NoVehicleVisibility =>
        EmptyKind is CarEmptyKind.None or CarEmptyKind.Loading ? Visibility.Collapsed : Visibility.Visible;

    private bool fetchStateKnown;
    private string? fetchError;

    /// <summary>Raised by the empty state's Try again action; the shell refreshes the readings.</summary>
    public event EventHandler? RetryRequested;

    /// <summary>
    /// The shell's loading and failure state for the readings. Loading only counts while there is
    /// nothing to show, so a refresh behind existing content never blanks the page.
    /// </summary>
    public void ApplyFetchState(bool loading, string? error)
    {
        var normalized = string.IsNullOrWhiteSpace(error) ? null : error.Trim();
        var nextLoading = loading && Specifications is null && Build is null;
        if (fetchStateKnown
            && isLoading == nextLoading
            && string.Equals(fetchError, normalized, StringComparison.Ordinal))
        {
            return;
        }

        fetchStateKnown = true;
        fetchError = normalized;
        isLoading = nextLoading;
        QueueRebuild();
    }

    private CarEmptyKind EmptyKind => CarEmptyStates.Classify(
        Specifications is not null, Build is not null, isLoading, fetchStateKnown, SignedIn, fetchError);

    public string EmptyStateTextValue => EmptyKind switch
    {
        CarEmptyKind.SignedOut => Text("Car.Empty.SignedOut", "Sign in to see this car's specifications"),
        CarEmptyKind.FetchFailed => Text("Car.Empty.FetchFailed", "The car's readings could not be loaded"),
        _ => Text("Car.Empty.NoVehicle", "No vehicle selected")
    };

    public string EmptyStateDetailText =>
        EmptyKind == CarEmptyKind.FetchFailed ? fetchError ?? string.Empty : string.Empty;

    public Visibility EmptyStateDetailVisibility => VisibleWhen(EmptyStateDetailText.Length > 0);

    public string EmptyStateActionLabel => EmptyKind switch
    {
        CarEmptyKind.SignedOut => Text("Car.Empty.SignIn", "Sign in"),
        CarEmptyKind.FetchFailed => Text("Car.Empty.Retry", "Try again"),
        _ => string.Empty
    };

    public Visibility EmptyStateActionVisibility =>
        VisibleWhen(EmptyKind is CarEmptyKind.SignedOut or CarEmptyKind.FetchFailed);

    private void EmptyStateActionClick(object sender, RoutedEventArgs e)
    {
        switch (EmptyKind)
        {
            case CarEmptyKind.SignedOut:
                SettingsRequested?.Invoke(this, "account");
                break;
            case CarEmptyKind.FetchFailed:
                RetryRequested?.Invoke(this, EventArgs.Empty);
                break;
        }
    }

    private bool CanExposeIdentity =>
        FunctionalUxPresentation.CanExposeCarIdentity(
            HasContent, Verdict(SpecificationCategory.Identity));

    private CarIdentityProjection IdentityProjection =>
        FunctionalUxPresentation.ProjectCarIdentity(
            CanExposeIdentity,
            PrivacyRedactionEnabled,
            DisplayModelName,
            Build?.ModelYear,
            Build?.RegistrationNumber,
            Specifications?.Vin ?? Build?.Vin);

    /// <summary>
    /// The vehicle's own model name when the shell supplies one. Discovery can report only the
    /// marque ("Polestar") as the factory model, while the selected vehicle knows its full model
    /// ("Polestar 2"); the page uses the fuller name so Car and Now agree.
    /// </summary>
    private string? DisplayModelName =>
        !string.IsNullOrWhiteSpace(displayModel) ? displayModel : Build?.ModelName;

    // The title, VIN and factory figures belong to the Overview card, so hiding or filtering
    // that card takes them with it. They are not a second, always-present identity surface.
    private bool OverviewVisible =>
        CarChromeRules.ShowsHeader(CanExposeIdentity, Composed("overview"), segment);

    public Visibility HeaderVisibility => VisibleWhen(OverviewVisible);

    /// <summary>The separator only sits between two title spans that are both drawn.</summary>
    public Visibility ModelYearSeparatorVisibility =>
        VisibleWhen(ModelNameText.Length > 0 && ModelYearValue.Length > 0);

    public Visibility SectionRowsVisibility => VisibleWhen(HasContent && sectionItems.Count > 0);

    public Visibility NavBarVisibility =>
        VisibleWhen(HasContent && composition.Shows(TabItemId.InfoNavBar, TabRef.Info));

    public Visibility JumpVisibility => VisibleWhen(HasContent && jumpEntries.Count > 0);

    public Visibility AvailabilityVisibility => VisibleWhen(HasContent);

    public Visibility ProvenanceVisibility =>
        VisibleWhen(ProvenanceTextValue.Length > 0 && !isLoading);

    public Visibility GateNoticeVisibility => VisibleWhen(StatusSummaryText.Length > 0 && !isLoading);

    public Visibility HeroVisibility => VisibleWhen(OverviewVisible);

    public Visibility SegmentVisibility => VisibleWhen(HasContent);

    public Visibility ReportActionsVisibility => VisibleWhen(CanExposeIdentity);

    public Visibility RedactionNoteVisibility =>
        VisibleWhen(PrivacyRedactionEnabled && HasContent);

    public Visibility ConsentNoteVisibility =>
        VisibleWhen(!LocationConsentEnabled && HasContent);

    public Visibility CopyVinVisibility =>
        VisibleWhen(CanExposeIdentity && VinTextValue.Length > 0);

    private static Visibility VisibleWhen(bool visible) =>
        visible ? Visibility.Visible : Visibility.Collapsed;

    public string JumpHelpText => Text("CarSectionJump.HelpText", "Choose a section to jump to");

    public IReadOnlyList<SpecificationSection> Sections => SpecificationCatalog.Sections;

    /// <summary>The drawn sections in the active filter, in catalog order.</summary>
    public ObservableCollection<CarInfoSection> SectionItems => sectionItems;

    /// <summary>
    /// The model, with its reported year when the build supplied one. With no model, a VIN is an
    /// identifier rather than a title, so redaction replaces it with a neutral marker before it
    /// can reach UI, hero or report text.
    /// </summary>
    public string TitleTextValue
    {
        get
        {
            var identity = IdentityProjection;
            if (!CanExposeIdentity || identity.ModelName.Length == 0 && identity.Vin.Length == 0)
            {
                if (CanExposeIdentity && PrivacyRedactionEnabled)
                {
                    return CarInfoText.Redacted;
                }

                return string.Empty;
            }

            if (identity.ModelName.Length > 0)
            {
                return identity.ModelYear.Length == 0
                    ? identity.ModelName
                    : $"{identity.ModelName} {identity.ModelYear}";
            }

            return identity.Vin;
        }
    }

    public string VinTextValue
    {
        get
        {
            if (!CanExposeIdentity)
            {
                return string.Empty;
            }

            return PrivacyRedactionEnabled
                ? CarInfoText.Redacted
                : IdentityProjection.Vin;
        }
    }

    /// <summary>
    /// The VIN as the page draws it. It takes the report's own display rule, so the page and a
    /// copied or saved report never disagree about what a redacted VIN looks like.
    /// </summary>
    public string VinDisplayText
    {
        get
        {
            if (!CanExposeIdentity)
            {
                return string.Empty;
            }

            return CarInfoExporter.DisplayVin(IdentityProjection.Vin, PrivacyRedactionEnabled);
        }
    }

    public string HeroTitle => CanExposeIdentity
        ? TitleTextValue
        : Text("Car.Info.HeroIdle", "Vehicle presentation");

    public string HeroSubtitle
    {
        get
        {
            if (!CanExposeIdentity)
            {
                return string.Empty;
            }

            var parts = new[] { Build?.ModelYear, Build?.Market }.Where(part => !string.IsNullOrWhiteSpace(part));
            return parts.Any() ? string.Join(" · ", parts) : Text("Car.Info.NoBuild", "No factory build reported");
        }
    }

    /// <summary>The colour and trim pill. Empty when the factory build reported neither.</summary>
    public string HeroColourText
    {
        get
        {
            if (!CanExposeIdentity)
            {
                return string.Empty;
            }

            return string.Join(" · ", new[] { Build?.ExteriorColour, Build?.Upholstery }
                .Where(part => !string.IsNullOrWhiteSpace(part))
                .Select(part => part!.Trim()));
        }
    }

    public Visibility HeroColourVisibility => VisibleWhen(HeroColourText.Length > 0);

    /// <summary>
    /// The message shown only when neither a downloaded render nor a model outline exists. A
    /// known model always gets its own outline; an unknown one never gets a blank studio panel.
    /// </summary>
    public string HeroUnavailableText => HasExteriorImage || HasInteriorImage || HasModelOutline
        ? string.Empty
        : CarInfoText.NoImage;

    public Visibility HeroUnavailableVisibility =>
        VisibleWhen(HeroUnavailableText.Length > 0 && CanExposeIdentity);

    public bool HeroSelectorEnabled => CanExposeIdentity;

    public string HeroViewText => HasExteriorImage || HasInteriorImage || HasInteriorPlaceholder
        ? heroView
        : string.Empty;

    /// <summary>Every downloaded exterior render, in the service's code order.</summary>
    public ObservableCollection<CarHeroAngle> HeroAngles => heroAngles;

    public Visibility HeroAngleSelectorVisibility => VisibleWhen(CanExposeIdentity && heroAngles.Count > 1);

    private bool HasStudioImages =>
        CanExposeIdentity && details?.StudioImages is { Count: > 0 };

    private bool HasInteriorImage =>
        HasStudioImages && details!.StudioImages!.ContainsKey("interior");

    private bool HasExteriorImage =>
        CanExposeIdentity && (GalleryRenders().Count > 0
            || details?.StudioImages?.ContainsKey("exterior") == true);

    private bool HasModelOutline => PolestarOutlines.AssetFor(ModelNameText) is not null;

    /// <summary>
    /// Every identifiable car gets an interior view: the provider image when one was downloaded,
    /// otherwise the page's own interior drawing. It is never passed off as a vehicle photograph.
    /// Privacy redaction leaves the car's own appearance visible.
    /// </summary>
    private bool HasInteriorPlaceholder => CanExposeIdentity;

    private bool HasInteriorView => HasInteriorImage || HasInteriorPlaceholder;

    public Visibility HeroInteriorPlaceholderVisibility =>
        VisibleWhen(CanExposeIdentity && HasInteriorPlaceholder
            && heroView == "interior" && !HasInteriorImage);

    public Visibility HeroPictureHostVisibility =>
        VisibleWhen(CanExposeIdentity
            && !(HasInteriorPlaceholder && heroView == "interior" && !HasInteriorImage)
            && (HasExteriorImage || HasInteriorImage || HasModelOutline));

    public bool HasHeroPhoto => CanExposeIdentity && HeroImageUri() is not null;

    /// <summary>
    /// A photograph is named by its angle; the model outline drawn for a render-less car is named
    /// by the model, because calling a drawing a "studio render" tells a screen reader a lie.
    /// </summary>
    public string HeroPictureAutomationName =>
        heroView == "interior"
            ? Text("Car.Info.InteriorView.Name", "Interior view of the vehicle")
            : HasHeroPhoto
                ? Text("Car.Info.RenderAutomation", "{0} studio render", SelectedAngleLabel())
                : ModelNameText;

    public string HeroPictureHelpText =>
        Text("Car.Info.HeroHelp", "Activate to open the full-size image");

    public string InteriorPlaceholderAutomationName =>
        Text("Car.Info.InteriorPlaceholder.Name", "Interior view placeholder");

    public string RedactionNoteText => PrivacyRedactionEnabled
        ? Text("Car.Info.RedactionNote", "Privacy redaction is on. VIN, registration and precise location are withheld.")
        : string.Empty;

    public string ConsentNoteText => LocationConsentEnabled
        ? string.Empty
        : Text("Car.Info.ConsentNote", "Location consent is off. Maps links are withheld.");

    public string ReportNoticeText => reportNoticeText;

    public Visibility ReportNoticeVisibility =>
        VisibleWhen(reportNoticeText.Length > 0 && CanExposeIdentity);

    /// <summary>The model name alone; the year is drawn beside it in muted text.</summary>
    public string ModelNameText
    {
        get
        {
            if (!CanExposeIdentity)
            {
                return string.Empty;
            }

            return HasModelName
                ? IdentityProjection.ModelName
                : TitleTextValue;
        }
    }

    public string ModelYearValue => CanExposeIdentity && HasModelName
        ? IdentityProjection.ModelYear
        : string.Empty;

    private bool HasModelName =>
        CanExposeIdentity && IdentityProjection.ModelName.Length > 0;

    /// <summary>Figures the factory build reports. A figure the car did not report is left out.</summary>
    public ObservableCollection<CarSpecFigure> SpecFigures => specFigures;

    public Visibility SpecFigureVisibility =>
        VisibleWhen(OverviewVisible && specFigures.Count > 0);

    public bool HeroExteriorChecked => heroView == "exterior";

    public bool HeroInteriorChecked => heroView == "interior";

    public string ReadingTimesNoteText => Text("CarReadingTimesNote.Text",
        "Readings come from the car service. A missing reading is shown as not reported, never as zero.");

    /// <summary>One gate explanation, not a guessed reading. The provenance note covers freshness.</summary>
    public string StatusSummaryText
    {
        get
        {
            if (!HasContent)
            {
                return string.Empty;
            }

            if (!SignedIn)
            {
                return Text("Car.Availability.NotSignedIn", "Not signed in");
            }

            if (!FeaturesEnabled)
            {
                return Text("Car.Availability.SwitchedOff", "Switched off");
            }

            if (SupportedCategories is { Count: 0 } || (SupportedCategories is null && !CapabilitySupported))
            {
                return Text("Car.Availability.NotSupported", "Not supported");
            }

            return string.Empty;
        }
    }

    /// <summary>One availability row per catalog category, shown in the Reading status expander.</summary>
    public ObservableCollection<CarSpecificationRow> Rows => rows;

    /// <summary>
    /// A line for the notice under the title when the readings are an offline copy, from a sleeping
    /// car or stale. Empty when they are current, since the footer already covers that. The macOS
    /// windows apply here: one hour for a resting car, fifteen minutes while charging, and a
    /// two-minute poll grace before an old reading is called a stale check.
    /// </summary>
    public string ProvenanceTextValue
    {
        get
        {
            if (Specifications is not { } snapshot)
            {
                return string.Empty;
            }

            var provenance = CarFreshness.Classify(
                snapshot.IsCached,
                snapshot.VehicleReportedAt,
                snapshot.FetchedAt,
                Now,
                details?.IsCharging ?? false,
                VehicleSleeping);
            return provenance switch
            {
                CarReadingProvenance.OfflineCopy => Text(
                    "Car.Provenance.OfflineCopy",
                    "Offline copy. The car has not reported since this copy was saved."),
                CarReadingProvenance.Stale => Text(
                    "Car.Provenance.Stale",
                    "Stale. The last reading is older than the freshness window."),
                CarReadingProvenance.Sleeping => Text(
                    "Car.Provenance.Sleeping",
                    "Vehicle asleep. Showing last known readings."),
                _ => string.Empty
            };
        }
    }

    /// <summary>Applies a snapshot through the same gate the sections use.</summary>
    public void ApplySpecifications(
        VehicleSpecifications? specifications,
        FactoryBuild? build = null,
        string? model = null)
    {
        Specifications = specifications;
        Build = build;
        displayModel = model;
        QueueRebuild();
    }

    /// <summary>Rebuilds the bound rows and sections, then refreshes every page binding once.</summary>
    private void Rebuild()
    {
        // Every drain re-applies Car inputs the projection rebuilt from scratch (fresh
        // specification, details and feature-set instances each present), and a full rebuild
        // re-materializes every section, diagram and the hero. At the 30 s live cadence that
        // churn stepped the working set ~100 MB per minute of dwell. The signature covers
        // everything Rebuild reads below, so an unchanged signature means the cards already
        // drawn are exactly what would be drawn now; reading ages still advance because the
        // signature carries the current minute bucket.
        var signature = BuildSignature();
        if (signature is not null
            && string.Equals(signature, lastBuiltSignature, StringComparison.Ordinal))
        {
            return;
        }

        RebuildRows();
        // OrderBy is stable, so sections keep their builder order inside a presentation rank.
        var features = EffectiveFeatures();
        // The reader's saved composition owns the order: it is applied before the page's active
        // filter, and the builder order only breaks ties between anchors that share an item.
        allSections = CarInfoBuilder.Build(
            Specifications, Build, details,
            SignedIn, features, CapabilitySupported, SupportedCategories,
            VehicleSleeping, LocationConsentEnabled, PrivacyRedactionEnabled,
            Now, format, AgeWithTime, (key, fallback) => Text(key, fallback))
            .OrderBy(section => CompositionRank(section.AnchorId))
            .ToArray();

        foreach (var section in allSections)
        {
            section.TitleOverride = PresentationTitle(section.AnchorId);
            section.InfoText = string.Equals(section.AnchorId, "timestamp-details", StringComparison.Ordinal)
                ? ReadingTimesNoteText
                : string.Empty;
            section.ApplyRedaction(PrivacyRedactionEnabled);
            section.ActionResultText = string.Equals(section.AnchorId, sectionResultAnchor, StringComparison.Ordinal)
                ? sectionResultText
                : string.Empty;
            if (string.Equals(section.AnchorId, "parking", StringComparison.Ordinal))
            {
                var consented = LocationConsentEnabled && !PrivacyRedactionEnabled;
                var card = consented ? details?.Card("parking") : null;
                section.Link = consented ? card?.Link : null;
                section.Latitude = consented ? card?.Latitude : null;
                section.Longitude = consented ? card?.Longitude : null;
                section.LinkLabel = Text("Car.Info.OpenMaps", "Open in Maps");
                section.AlwaysShowLink = !PrivacyRedactionEnabled;
                section.NavigationDestination = ViewSurface.Now;
                section.NavigationLabel = Text("Car.Info.OpenControls", "Open controls in Now");
            }
            else if (string.Equals(section.AnchorId, "capabilities", StringComparison.Ordinal))
            {
                section.SettingsDestination = SettingsCatalog.VehicleCapabilitiesId;
                section.NavigationLabel = Text(
                    "Car.Info.OpenCapabilityMatrix", "Open capability matrix");
            }
            else if (section.AnchorId is "warranty" or "battery-health")
            {
                section.SettingsDestination = "vehicleReferences";
                section.NavigationLabel = Text(
                    "Car.Info.EditVehicleReferences", "Edit vehicle references");
            }

            if (string.Equals(section.AnchorId, "connectivity", StringComparison.Ordinal)
                && details?.ConnectivityHistory is { Count: > 0 } connectivity)
            {
                section.ConnectivitySamples = connectivity
                    .OrderBy(sample => sample.At)
                    .TakeLast(20)
                    .ToArray();
            }

            if (string.Equals(section.AnchorId, "activity-history", StringComparison.Ordinal))
            {
                section.NavigationDestination = ViewSurface.Log;
                section.NavigationLabel = Text("Car.Info.OpenActivityHistory",
                    "Open activity history in Log");
            }

            if (string.Equals(section.AnchorId, "battery-health", StringComparison.Ordinal)
                || string.Equals(section.AnchorId, "air-quality", StringComparison.Ordinal))
            {
                section.SecondaryNavigationDestination = ViewSurface.Log;
                section.SecondaryNavigationLabel = string.Equals(
                    section.AnchorId, "battery-health", StringComparison.Ordinal)
                        ? Text("Car.Info.OpenBatteryHistory", "Open battery health history")
                        : Text("Car.Info.OpenAirHistory", "Open air quality history");
            }

            if (string.Equals(section.AnchorId, "air-quality", StringComparison.Ordinal))
            {
                section.NavigationDestination = ViewSurface.Plan;
                section.NavigationLabel = Text("Car.Info.OpenInPlan", "Open in Plan");
            }

            if (string.Equals(section.AnchorId, "climate", StringComparison.Ordinal)
                && FeatureEnabled(AppFeature.RemoteClimate))
            {
                section.NavigationDestination = ViewSurface.Plan;
                section.NavigationLabel = Text("Car.Info.OpenInPlan", "Open in Plan");
            }

            if (string.Equals(section.AnchorId, "air-quality", StringComparison.Ordinal)
                && details?.Card("air-quality") is { } airCard)
            {
                var filterRow = airCard.Rows.FirstOrDefault(row =>
                    row.Label.Contains("filter", StringComparison.OrdinalIgnoreCase));
                if (filterRow?.Value is { } filterText)
                {
                    var digits = new string(filterText.TakeWhile(character =>
                        char.IsDigit(character) || character is '.' or ',').ToArray());
                    if (double.TryParse(digits, NumberStyles.Float, CultureInfo.CurrentCulture,
                            out var percent))
                    {
                        section.ProgressValue = Math.Clamp(percent, 0, 100);
                        section.ProgressLabel = filterRow.Label;
                    }
                }
            }

            foreach (var row in section.Rows)
            {
                row.Detail = row.DetailText(Now, AgeWithTime);
                row.CornerLabel = row.IsLow
                    ? row.Label + " · " + Text("CarTyreLow.Text", "low")
                    : row.Label;
            }
        }

        RebuildCommandCards();
        RebuildSpecFigures();
        RebuildHeroAngles();
        ApplyFigureWidths();
        RebuildSections();
        RebuildCardItems();
        RebuildMenu();
        ShowHeroImage();
        Refresh();
        lastBuiltSignature = signature;
    }

    /// <summary>
    /// A content fingerprint of everything <see cref="Rebuild"/> reads: the dependency
    /// properties, the specification/build/details records deep-compared by value, the
    /// format policy, composition, segment, hero state and the current minute (so age
    /// texts still advance). Fetch stamps are excluded — a re-fetch of the same reading
    /// must not force a rebuild. Returns null when the fingerprint cannot be built, which
    /// the gate treats as "always rebuild".
    /// </summary>
    private string? BuildSignature()
    {
        try
        {
            var budget = ContentFingerprint.MaximumNodes;
            var builder = new StringBuilder();
            var now = Now;
            builder.Append("minute:").Append(now.UtcTicks - now.UtcTicks % TimeSpan.TicksPerMinute);
            builder.Append('|').Append("segment:").Append(segment);
            builder.Append('|').Append("hero:").Append(heroView).Append('/').Append(heroAngleCode?.ToString() ?? "-");
            builder.Append('|').Append("loading:").Append(isLoading);
            builder.Append('|').Append("fetchState:").Append(fetchStateKnown).Append('/').Append(fetchError ?? "-");
            builder.Append('|').Append("reduceMotion:").Append(reduceMotion);
            builder.Append('|').Append("commandHost:").Append(commandHostAvailable);
            builder.Append('|').Append("displayModel:").Append(displayModel ?? "-");
            builder.Append('|').Append("signedIn:").Append(SignedIn);
            builder.Append('|').Append("featuresEnabled:").Append(FeaturesEnabled);
            builder.Append('|').Append("capabilitySupported:").Append(CapabilitySupported);
            builder.Append('|').Append("vehicleSleeping:").Append(VehicleSleeping);
            builder.Append('|').Append("privacy:").Append(PrivacyRedactionEnabled);
            builder.Append('|').Append("locationConsent:").Append(LocationConsentEnabled);
            AppendNameSet(builder, "enabledFeatures:", EnabledFeatures?.Select(feature => feature.ToString()));
            AppendNameSet(builder, "supportedCategories:", SupportedCategories?.Select(category => category.ToString()));
            if (!AppendFingerprint(builder, "format:", format, ref budget)
                || !AppendFingerprint(builder, "composition:", composition, ref budget)
                || !AppendFingerprint(builder, "specifications:", Specifications, ref budget)
                || !AppendFingerprint(builder, "build:", Build, ref budget)
                || !AppendFingerprint(builder, "details:", details, ref budget)
                || !AppendFingerprint(builder, "gallery:", galleryRenders, ref budget))
            {
                // Over budget: a fingerprint that stopped early could collide for different
                // content, so force the rebuild instead of trusting a partial one.
                return null;
            }

            return builder.ToString();
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static void AppendNameSet(StringBuilder builder, string name, IEnumerable<string>? values)
    {
        builder.Append('|').Append(name);
        if (values is null)
        {
            builder.Append("-");
            return;
        }

        foreach (var value in values.OrderBy(candidate => candidate, StringComparer.Ordinal))
        {
            builder.Append(value).Append(',');
        }
    }

    private static bool AppendFingerprint(StringBuilder builder, string name, object? value, ref int budget)
    {
        builder.Append('|').Append(name);
        return DeepAppend(builder, value, 0, ref budget);
    }

    /// <summary>Forwards to <see cref="ContentFingerprint.Append"/> under the CarPage-local name.</summary>
    internal static bool DeepAppend(StringBuilder builder, object? value, int depth, ref int budget) =>
        ContentFingerprint.Append(builder, value, depth, ref budget);

    /// <summary>
    /// Builds the control cards from the host's command context. The composition decides whether
    /// a card is placed here; the command authority decides whether each action can act.
    /// </summary>
    private void RebuildCommandCards()
    {
        commandCards.Clear();
        foreach (var card in AllComposedCommandCards().Where(card => MatchesSegment(card.Id)))
        {
            commandCards.Add(card);
        }

        if (commandCards.Count == 0)
        {
            commandFeedbackText = string.Empty;
        }
    }

    /// <summary>
    /// Every composed command card, independent of the active filter. The jump menu reaches the
    /// same cards the page can draw after switching back to All.
    /// </summary>
    private IReadOnlyList<CarCommandCard> AllComposedCommandCards()
    {
        var context = details?.Commands;
        if (context is not null)
        {
            context = context with { HostAvailable = commandHostAvailable };
        }

        return CarInfoBuilder.BuildCommands(context, (key, fallback) => Text(key, fallback))
            .Where(card => Composed(card.Id))
            .OrderBy(card => CompositionRank(card.Id))
            .ToArray();
    }

    /// <summary>The spec headings for the sections the car page names. Other sections keep their catalogue title.</summary>
    private string? PresentationTitle(string anchorId) => anchorId switch
    {
        "identity" => Text("CarSectionIdentity.Text", "Factory build & identity"),
        "parking" => Text("CarSectionParking.Text", "Parking and access"),
        "openings" => Text("CarSectionOpenings.Text", "Doors & openings"),
        "tyres" => Text("CarSectionTyres.Text", "Tyres"),
        "fluids" => Text("CarSectionFluids.Text", "Fluids"),
        "lighting" => Text("CarSectionLighting.Text", "Lighting"),
        "powertrain" => Text("CarSectionPowertrain.Text", "Powertrain and specs"),
        "exterior" => Text("CarSectionExterior.Text", "Exterior and styling"),
        "interior" => Text("CarSectionInterior.Text", "Interior and cabin"),
        "connectivity" => Text("CarSectionConnectivity.Text", "Connectivity and wake"),
        "service" => Text("CarSectionService.Text", "Service"),
        "warranty" => Text("CarSectionWarranty.Text", "Warranty and protection"),
        "ota" => Text("CarSectionSoftware.Text", "Software"),
        "capabilities" => Text("CarSectionCapabilities.Text", "Vehicle capabilities"),
        "climate" => Text("CarSectionClimate.Text", "Cabin climate"),
        "weather" => Text("CarSectionWeather.Text", "Ambient conditions"),
        "brakes" => Text("CarSectionBrakes.Text", "Brake pads"),
        "timestamp-details" => Text("CarSectionReadingTimes.Text", "Reading times"),
        _ => null
    };

    /// <summary>
    /// Six figures in a fixed order. A figure resolves from the factory build first, then from
    /// the detail cards and provider equipment rows the sections below draw; a figure no source
    /// reported is left out rather than drawn as "Unavailable" beside sections that do carry
    /// exterior and powertrain data. A withheld registration reads "Withheld", never a zero.
    /// </summary>
    private void RebuildSpecFigures()
    {
        specFigures.Clear();
        if (!CanExposeIdentity || Build is null && Specifications is null)
        {
            return;
        }

        var build = Build;

        string? registration = PrivacyRedactionEnabled
            ? Text("Car.Info.Withheld", "Withheld")
            : NonBlank(IdentityProjection.Registration);
        if (registration is not null)
        {
            specFigures.Add(new CarSpecFigure(registration, Text("CarFigureRegistration.Text", "Registration")));
        }

        if (FeatureEnabled(AppFeature.BatteryDiagnostics))
        {
            var battery = (details?.ConfiguredUsableBatteryCapacityKwh ?? details?.HealthState?.ReportedBatteryCapacityKwh) is { } capacity
                ? string.Format(CultureInfo.CurrentCulture, "{0:0.#} kWh", capacity)
                : details?.RatedBatteryCapacityKwh is { } rated
                    ? string.Format(CultureInfo.CurrentCulture, "{0:0.#} kWh", rated)
                    : null;
            var batteryLabel = (details?.ConfiguredUsableBatteryCapacityKwh ?? details?.HealthState?.ReportedBatteryCapacityKwh) is not null
                ? Text("CarFigureBattery.Text", "Battery, usable")
                : Text("CarFigureRatedBattery", "Battery capacity");
            if (battery is not null)
            {
                specFigures.Add(new CarSpecFigure(battery, batteryLabel));
            }
        }

        // Power: the build's engine power where a provider reports it (Volvo specifications),
        // otherwise a labelled power row from the supplied powertrain/equipment detail. A
        // charging-power or motor-type word is never substituted for engine power.
        var power = build?.EnginePowerKw is { } kilowatts
            ? string.Format(CultureInfo.CurrentCulture, "{0:0} kW", kilowatts)
            : FigureFromCard("powertrain", "power") ?? FigureFromEquipment("power");
        if (power is not null)
        {
            specFigures.Add(new CarSpecFigure(power, Text("CarFigurePower.Text", "Power")));
        }

        var odometer = details?.Warranty?.OdometerKm is { } km
            ? format.FormatDistance(km, decimals: 0)
            : details?.Card("trip-computer")?.Rows
                .FirstOrDefault(row => row.Label.Contains("odometer", StringComparison.OrdinalIgnoreCase))?.Value;
        if (odometer is not null)
        {
            specFigures.Add(new CarSpecFigure(odometer, Text("CarFigureOdometer.Text", "Odometer")));
        }

        // Exterior: the build's colour where reported, otherwise a labelled colour/paint row
        // from the exterior card or provider equipment. Doors and driver side stay in the
        // section; they are not dressed up as the exterior-colour figure.
        var exterior = NonBlank(build?.ExteriorColour)
            ?? FigureFromCard("exterior", "colour", "color", "paint")
            ?? FigureFromEquipment("colour", "color", "paint");
        if (exterior is not null)
        {
            specFigures.Add(new CarSpecFigure(exterior, Text("CarFigureExterior.Text", "Exterior")));
        }

        var drive = NonBlank(build?.DriveType)
            ?? FigureFromCard("powertrain", "drive")
            ?? FigureFromEquipment("drivetrain", "drive type");
        if (drive is not null)
        {
            specFigures.Add(new CarSpecFigure(drive, Text("CarFigureDrive.Text", "Drive")));
        }
    }

    private static string? NonBlank(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    /// <summary>The first supplied card value whose label names the figure, when the card reported one.</summary>
    private string? FigureFromCard(string cardId, params string[] labelFragments)
    {
        var card = details?.Card(cardId);
        if (card is null)
        {
            return null;
        }

        foreach (var row in card.Rows)
        {
            if (row.Value is not null
                && labelFragments.Any(fragment =>
                    row.Label.Contains(fragment, StringComparison.OrdinalIgnoreCase)))
            {
                return row.Value.Trim();
            }
        }

        return null;
    }

    /// <summary>The first provider equipment value whose title names the figure, when reported.</summary>
    private string? FigureFromEquipment(params string[] titleFragments)
    {
        foreach (var field in EquipmentDetails())
        {
            if (!string.IsNullOrWhiteSpace(field.Value)
                && titleFragments.Any(fragment =>
                    field.Title.Contains(fragment, StringComparison.OrdinalIgnoreCase)))
            {
                return field.Value.Trim();
            }
        }

        return null;
    }

    /// <summary>
    /// Three figures a line in the identity column, two when it is narrow, each with a 16 DIP
    /// trailing margin.
    /// </summary>
    private void ApplyFigureWidths()
    {
        if (VinPanel is not { ActualWidth: > 0 } panel)
        {
            return;
        }

        var textScale = Math.Max(1d, NowMotion.TextScaleFactor);
        var columns = panel.ActualWidth >= 380d * textScale
            ? 3
            : panel.ActualWidth >= 220d * textScale ? 2 : 1;
        var figure = Math.Max(0, Math.Floor((panel.ActualWidth - 16 * columns) / columns) - 1);
        foreach (var item in specFigures)
        {
            item.ColumnWidth = figure;
        }
    }

    private void OnVinPanelSizeChanged(object sender, SizeChangedEventArgs e) => ApplyFigureWidths();

    private void OnPageSizeChanged(object sender, SizeChangedEventArgs e) => Refresh();

    /// <summary>
    /// Tyre readouts use the four-corner drawing while each side has room. Narrow sections keep the
    /// drawing, then list the same readings as wrapped specification rows below it.
    /// </summary>
    private void OnTyreLayoutSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (sender is not Grid host || e.NewSize.Width <= 0)
        {
            return;
        }

        var stacked = e.NewSize.Width < 420d * Math.Max(1d, NowMotion.TextScaleFactor);
        foreach (var child in host.Children.OfType<FrameworkElement>())
        {
            var tag = child.Tag?.ToString();
            child.Visibility =
                string.Equals(
                    tag, TyreLayoutTag.Wide.ToString(), StringComparison.OrdinalIgnoreCase)
                    ? VisibleWhen(!stacked)
                    : string.Equals(
                        tag, TyreLayoutTag.Stacked.ToString(), StringComparison.OrdinalIgnoreCase)
                        ? VisibleWhen(stacked)
                        : child.Visibility;
        }
    }

    /// <summary>Moves the filter actions below the section choices before either group is squeezed.</summary>
    private void OnToolbarPanelSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.NewSize.Width <= 0 || ToolbarPanel is null || ToolbarActions is null)
        {
            return;
        }

        var stacked = e.NewSize.Width < 620d * Math.Max(1d, NowMotion.TextScaleFactor);
        ToolbarPanel.RowSpacing = stacked ? 8d : 0d;
        Grid.SetRow(SegmentPanel, 0);
        Grid.SetColumn(SegmentPanel, 0);
        Grid.SetColumnSpan(SegmentPanel, stacked ? 2 : 1);
        Grid.SetRow(ToolbarActions, stacked ? 1 : 0);
        Grid.SetColumn(ToolbarActions, stacked ? 0 : 1);
        Grid.SetColumnSpan(ToolbarActions, stacked ? 2 : 1);
        ToolbarActions.HorizontalAlignment = stacked
            ? HorizontalAlignment.Left
            : HorizontalAlignment.Right;
    }

    private void RebuildRows()
    {
        rows.Clear();
        for (var index = 0; index < SpecificationCatalog.Sections.Count; index++)
        {
            rows.Add(CreateRow(SpecificationCatalog.Sections[index], 4 + index));
        }
    }

    /// <summary>Only sections in the active filter are drawn; group headings open each group.</summary>
    private void RebuildSections()
    {
        sectionItems.Clear();
        var visible = allSections
            .Where(section => Composed(section.AnchorId)
                && (CanExposeIdentity || !FunctionalUxPresentation.IsCarIdentitySection(section.AnchorId)))
            .ToArray();
        var groupCounts = visible
            .GroupBy(section => section.Group, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);
        string? previousGroup = null;
        foreach (var section in visible.Where(MatchesSegment))
        {
            // A heading only earns its space when the reader can see a run of more than one
            // section from that group, as on macOS. A lone section already names itself.
            section.ShowsGroupHeading =
                groupCounts.GetValueOrDefault(section.Group) > 1
                && !string.Equals(section.Group, previousGroup, StringComparison.Ordinal);
            previousGroup = section.Group;
            sectionItems.Add(section);
        }
    }

    private bool MatchesSegment(CarInfoSection section) => MatchesSegment(section.AnchorId);

    /// <summary>
    /// Merges the visible command cards and sections by the reader's composition order. The
    /// builder order only breaks ties between anchors that share a composition item.
    /// </summary>
    private void RebuildCardItems()
    {
        cardItems.Clear();
        foreach (var item in CarCardOrder.Merge(
                     sectionItems.ToArray(), commandCards.ToArray(), CompositionRank))
        {
            cardItems.Add(item);
        }
    }

    private bool MatchesSegment(string anchorId) => CarSectionComposition.Matches(segment, anchorId);

    /// <summary>
    /// The sections the jump menu can reach: everything composed and drawable, independent of
    /// the current filter. Choosing one outside the filter switches to All first, as on macOS.
    /// </summary>
    private IEnumerable<CarInfoSection> JumpSections()
    {
        // Overview is pinned above the card list, but it still takes its saved composition rank
        // in the jump menu. Its entry scrolls to the top of the page.
        if (CarChromeRules.OverviewSection(CanExposeIdentity, Composed(CarChromeRules.OverviewAnchor))
            is { } overview)
        {
            yield return overview;
        }

        foreach (var section in allSections.Where(section =>
                     Composed(section.AnchorId)
                     && (CanExposeIdentity
                         || !FunctionalUxPresentation.IsCarIdentitySection(section.AnchorId))))
        {
            yield return section;
        }
    }

    private void RebuildMenu()
    {
        jumpEntries = CarJumpMenu.Build(
            JumpSections().ToArray(), AllComposedCommandCards(), CompositionRank);
        SectionMenu.Items.Clear();
        foreach (var entry in jumpEntries)
        {
            var item = new MenuFlyoutItem { Text = entry.Title, Tag = entry.Id };
            AutomationProperties.SetName(item, entry.AutomationName);
            if (!string.IsNullOrWhiteSpace(entry.AutomationHelp))
            {
                AutomationProperties.SetHelpText(item, entry.AutomationHelp);
            }

            item.Click += OnJumpItemClick;
            SectionMenu.Items.Add(item);
        }
    }

    private CarSpecificationRow DataRow(SpecificationSection section, string label, string value) =>
        new(section.AnchorId, label, value, Verdict(section.Category).CodeText, string.Empty, 0);

    /// <summary>One availability row per category. The state is the only thing in the value.</summary>
    private CarSpecificationRow CreateRow(SpecificationSection section, int tabIndex)
    {
        var verdict = Verdict(section.Category);
        var value = verdict.Code switch
        {
            SpecificationAvailabilityCode.Cached => Text("Car.Availability.Cached", "Offline copy"),
            SpecificationAvailabilityCode.NotSignedIn => Text("Car.Availability.NotSignedIn", "Not signed in"),
            SpecificationAvailabilityCode.SwitchedOff => Text("Car.Availability.SwitchedOff", "Switched off"),
            SpecificationAvailabilityCode.NotSupported => Text("Car.Availability.NotSupported", "Not supported"),
            SpecificationAvailabilityCode.NotReported => Text("Car.Availability.NotReported", "Not reported"),
            _ => Text("Car.Availability.Available", "Available")
        };
        return new CarSpecificationRow(
            section.AnchorId, section.Title, value, verdict.CodeText, string.Empty, tabIndex);
    }

    private SpecificationAvailabilityVerdict Verdict(SpecificationCategory category)
    {
        var observed = Specifications?.Observation(category) is not null
            || HasSuppliedEvidence(category);
        var cached = Specifications?.IsCached ?? false;
        return FunctionalUxPresentation.EvaluateCarSpecification(
            category,
            FeatureEnabled(category),
            observed,
            cached,
            SignedIn,
            CapabilitySupported,
            SupportedCategories);
    }

    /// <summary>
    /// The category's own switch. A host that supplied the full feature set is authoritative;
    /// the older identity-only bool remains the fallback for callers that still set it.
    /// </summary>
    private bool FeatureEnabled(SpecificationCategory category) =>
        CarInfoBuilder.FeatureFor(category) is { } feature
            ? FeatureEnabled(feature)
            : true;

    private bool FeatureEnabled(AppFeature feature) =>
        EnabledFeatures is { } enabled
            ? enabled.Contains(feature)
            : feature != AppFeature.VehicleIdentity || FeaturesEnabled;

    private IReadOnlySet<AppFeature> EffectiveFeatures()
    {
        if (EnabledFeatures is { } supplied)
        {
            return supplied;
        }

        var fallback = new HashSet<AppFeature>(AppFeatures.All);
        if (!FeaturesEnabled)
        {
            fallback.Remove(AppFeature.VehicleIdentity);
        }

        return fallback;
    }

    private bool HasSuppliedEvidence(SpecificationCategory category) => category switch
    {
        SpecificationCategory.Identity => Build is { HasIdentity: true },
        SpecificationCategory.Powertrain => Build?.DriveType is not null
            || Build?.EnginePowerKw is not null
            || Build?.GrossWeightKg is not null
            || Build?.Gearbox is not null
            || Build?.FuelType is not null
            || details?.Card("powertrain") is { Rows.Count: > 0 },
        SpecificationCategory.Exterior => !string.IsNullOrWhiteSpace(Build?.ExteriorColour)
            || details?.Card("exterior") is { Rows.Count: > 0 },
        SpecificationCategory.Interior => !string.IsNullOrWhiteSpace(Build?.Upholstery)
            || Build?.NumberOfSeats is not null
            || Build?.SteeringOrientation is not null
            || details?.Card("interior") is { Rows.Count: > 0 },
        SpecificationCategory.Parking => details?.Card("parking") is { Rows.Count: > 0 },
        SpecificationCategory.Openings => details?.Card("openings") is { Rows.Count: > 0 },
        SpecificationCategory.Tyres => details?.Card("tyres") is { Rows.Count: > 0 },
        SpecificationCategory.Fluids => details?.Card("fluids") is { Rows.Count: > 0 },
        SpecificationCategory.Lighting => details?.Card("lighting") is { Rows.Count: > 0 },
        SpecificationCategory.Connectivity => details?.Card("connectivity") is { Rows.Count: > 0 },
        SpecificationCategory.Service => details?.Service is not null,
        SpecificationCategory.Warranty => details?.Warranty is not null,
        SpecificationCategory.Ota => !string.IsNullOrWhiteSpace(Build?.SoftwareVersion)
            || details?.Card("software") is { Rows.Count: > 0 }
            || details?.ReleaseNotes is not null,
        _ => false
    };

    private bool IsSupported(SpecificationCategory category) =>
        FunctionalUxPresentation.IsCarSpecificationSupported(
            category, CapabilitySupported, SupportedCategories);

    /// <summary>Time of day in the reader's clock cycle, in the machine's time zone.</summary>
    private string When(DateTimeOffset instant)
    {
        var clock = format.EffectiveClock == ClockCycle.TwelveHour ? "h:mm tt" : "HH:mm";
        return instant.ToLocalTime().ToString(clock, CultureInfo.CurrentCulture);
    }

    /// <summary>A reading's age in the largest whole unit, so a long wait reads "3 h ago", not "187m ago".</summary>
    private static string HumanAge(TimeSpan age)
    {
        var minutes = Math.Max(0, (int)age.TotalMinutes);
        if (minutes < 1)
        {
            return Text("CarAgeNow", "Just now");
        }

        if (minutes < 60)
        {
            return string.Format(CultureInfo.CurrentCulture, Text("CarAgeMinutes", "{0} min ago"), minutes);
        }

        var hours = minutes / 60;
        return hours < 24
            ? string.Format(CultureInfo.CurrentCulture, Text("CarAgeHours", "{0} h ago"), hours)
            : string.Format(CultureInfo.CurrentCulture, Text("CarAgeDays", "{0} d ago"), hours / 24);
    }

    private string AgeWithTime(DateTimeOffset reportedAt, DateTimeOffset now) =>
        HumanAge(now - reportedAt) + " · " + When(reportedAt);

    private void Refresh()
    {
        var headerChanged = HeroPanel.Visibility != HeroVisibility
            || VinPanel.Visibility != HeaderVisibility;
        HeroPanel.Visibility = HeroVisibility;
        VinPanel.Visibility = HeaderVisibility;
        Bindings.Update();
        if (headerChanged && XamlRoot is not null)
        {
            // A jump launch measures the page's empty state first and fills it in while the next
            // layout pass is already under way. A visibility flip made during that pass can leave
            // AdaptiveColumns with stale slots, so ask for one clean pass after it completes.
            HeaderColumns.InvalidateMeasure();
            DispatcherQueue.TryEnqueue(
                Microsoft.UI.Dispatching.DispatcherQueuePriority.Low,
                HeaderColumns.InvalidateMeasure);
        }

        ArmNoticeExpiry();
    }

    /// <summary>How long an action outcome ("VIN copied", "Maps link opened") stays on the page.</summary>
    internal const int NoticeLifetimeSeconds = 12;

    private Microsoft.UI.Dispatching.DispatcherQueueTimer? noticeTimer;
    private string armedNotice = string.Empty;

    /// <summary>
    /// An outcome line is feedback for one action, not page content. Left alone it outlived the
    /// action, the vehicle and the session of reading, so a "Vehicle report saved" line was still
    /// on a different car's page. It clears itself once its lifetime ends, and a new outcome
    /// restarts the clock. A screen reader hears it through the live region meanwhile.
    /// </summary>
    private void ArmNoticeExpiry()
    {
        var outcome = reportNoticeText + "\u001f" + sectionResultAnchor + sectionResultText;
        if (reportNoticeText.Length == 0 && sectionResultText.Length == 0)
        {
            armedNotice = string.Empty;
            noticeTimer?.Stop();
            return;
        }

        if (string.Equals(armedNotice, outcome, StringComparison.Ordinal)
            && noticeTimer is { IsRunning: true })
        {
            return;
        }

        if (DispatcherQueue is not { } queue)
        {
            return;
        }

        armedNotice = outcome;
        if (noticeTimer is null)
        {
            noticeTimer = queue.CreateTimer();
            noticeTimer.IsRepeating = false;
            noticeTimer.Interval = TimeSpan.FromSeconds(NoticeLifetimeSeconds);
            noticeTimer.Tick += (_, _) =>
            {
                noticeTimer?.Stop();
                armedNotice = string.Empty;
                if (reportNoticeText.Length > 0 || sectionResultText.Length > 0)
                {
                    reportNoticeText = string.Empty;
                    ClearSectionResult();
                    Refresh();
                }
            };
        }

        noticeTimer.Stop();
        noticeTimer.Start();
    }

    /// <summary>
    /// The outcome of an action taken on a card, shown on that card. The page-level notice sits
    /// at the top of the page, off-screen when the reader has scrolled to the card, so a card's
    /// own action reports where the reader's attention already is.
    /// </summary>
    private void ShowSectionResult(string? anchorId, string text)
    {
        var target = anchorId is null
            ? null
            : allSections.FirstOrDefault(section =>
                string.Equals(section.AnchorId, anchorId, StringComparison.Ordinal));
        if (target is null)
        {
            reportNoticeText = text;
            Refresh();
            return;
        }

        ClearSectionResult();
        sectionResultAnchor = target.AnchorId;
        sectionResultText = text;
        target.ActionResultText = text;
        Refresh();
    }

    private void ClearSectionResult()
    {
        foreach (var section in allSections)
        {
            section.ActionResultText = string.Empty;
        }

        sectionResultAnchor = string.Empty;
        sectionResultText = string.Empty;
    }

    private void OnCardContentLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not ContentControl content)
        {
            return;
        }

        content.ContentTemplate = content.Content switch
        {
            CarInfoSection => (DataTemplate)Resources["CarSectionCardTemplate"],
            CarCommandCard => (DataTemplate)Resources["CarCommandCardTemplate"],
            _ => null
        };
    }

    private void SegmentClick(object sender, RoutedEventArgs e)
    {
        var key = (sender as FrameworkElement)?.Tag as string;
        segment = key switch
        {
            "specs" => CarInfoSegment.Specs,
            "access" => CarInfoSegment.Access,
            "service" => CarInfoSegment.Service,
            "battery" => CarInfoSegment.Battery,
            _ => CarInfoSegment.All
        };
        UpdateSegmentVisuals();
        RebuildSections();
        RebuildCommandCards();
        RebuildCardItems();
        RebuildMenu();
        if (RootScroll is not null)
        {
            RootScroll.ChangeView(null, 0, null, reduceMotion);
        }

        Refresh();
    }

    private void UpdateSegmentVisuals()
    {
        SelectSegment(AllSegmentButton, CarInfoSegment.All);
        SelectSegment(SpecsSegmentButton, CarInfoSegment.Specs);
        SelectSegment(AccessSegmentButton, CarInfoSegment.Access);
        SelectSegment(ServiceSegmentButton, CarInfoSegment.Service);
        SelectSegment(BatterySegmentButton, CarInfoSegment.Battery);
    }

    private void SelectSegment(RadioButton? button, CarInfoSegment candidate)
    {
        if (button is null)
        {
            return;
        }

        button.IsChecked = segment == candidate;
    }

    private void OnJumpItemClick(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem { Tag: string anchorId })
        {
            JumpTo(anchorId);
        }
    }

    /// <summary>
    /// Scrolls to a drawable section. A target outside the active filter switches the page to
    /// All first, so the jump menu reaches every section from any filter.
    /// </summary>
    private void JumpTo(string anchorId)
    {
        var section = JumpSections().FirstOrDefault(candidate =>
            string.Equals(candidate.AnchorId, anchorId, StringComparison.Ordinal));
        var card = section is null
            ? AllComposedCommandCards().FirstOrDefault(candidate =>
                string.Equals(candidate.Id, anchorId, StringComparison.Ordinal))
            : null;
        if (section is null && card is null)
        {
            return;
        }

        if (!MatchesSegment(anchorId))
        {
            segment = CarInfoSegment.All;
            UpdateSegmentVisuals();
            RebuildSections();
            RebuildCommandCards();
            RebuildCardItems();
            RebuildMenu();
            Refresh();
        }

        ScrollToAnchor(anchorId);
        if (SpecificationRows is not null)
        {
            // A section just readmitted to the filter may not have a realized container yet.
            DispatcherQueue?.TryEnqueue(() => ScrollToAnchor(anchorId));
        }
    }

    private void ScrollToAnchor(string anchorId)
    {
        // Overview is the pinned hero block, not an item in SpecificationRows.
        if (string.Equals(anchorId, CarChromeRules.OverviewAnchor, StringComparison.Ordinal))
        {
            RootScroll?.ChangeView(null, 0, null, reduceMotion);
            return;
        }

        var index = -1;
        for (var position = 0; position < cardItems.Count; position++)
        {
            var candidate = cardItems[position] switch
            {
                CarInfoSection section => section.AnchorId,
                CarCommandCard card => card.Id,
                _ => null
            };
            if (string.Equals(candidate, anchorId, StringComparison.Ordinal))
            {
                index = position;
                break;
            }
        }

        if (index < 0 || RootScroll is null || SpecificationRows?.ContainerFromIndex(index) is not UIElement element)
        {
            return;
        }

        try
        {
            var anchor = element.TransformToVisual(RootScroll).TransformPoint(new Point(0, 0));
            RootScroll.ChangeView(null, RootScroll.VerticalOffset + anchor.Y, null, reduceMotion);
        }
        catch (Exception)
        {
            // A jump is a convenience; a layout that is not realised yet must not fail the page.
        }
    }

    private void HeroViewClick(object sender, RoutedEventArgs e)
    {
        var requested = (sender as FrameworkElement)?.Tag as string ?? "exterior";
        if (requested == "interior" && !HasInteriorView)
        {
            reportNoticeText = CarInfoText.NoImage;
            Refresh();
            return;
        }

        heroView = requested;
        RebuildHeroAngles();
        ShowHeroImage();
        Refresh();
    }

    /// <summary>Selects one exterior angle, keeps it as the reader's last choice and redraws.</summary>
    private void HeroAngleClick(object sender, RoutedEventArgs e)
    {
        var tag = (sender as FrameworkElement)?.Tag;
        var code = tag switch
        {
            int number => number,
            string text when int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
                => parsed,
            _ => -1
        };
        if (code < 0 || !GalleryRenders().Any(render => render.Code == code))
        {
            return;
        }

        var wasExterior = heroView == "exterior";
        heroView = "exterior";
        heroAngleCode = code;
        CarGallery.Choose?.Invoke(code);
        if (!wasExterior)
        {
            // Coming back from the interior view the angle list must redraw its selection.
            RebuildHeroAngles();
        }

        // Within the exterior view the radio group already shows the new choice. Rebuilding the
        // list here replaced the focused button and dropped keyboard focus out of the list.
        ShowHeroImage();
        Refresh();
    }

    private IReadOnlyList<CarRender> GalleryRenders() => galleryRenders;

    private void RefreshGalleryRenders()
    {
        try
        {
            galleryRenders = CarGallery.Source?.Invoke() ?? [];
        }
        catch (Exception exception)
        {
            StartupLog.Write("car-gallery-read", exception);
            galleryRenders = [];
        }
    }

    private Uri? HeroImageUri()
    {
        if (!CanExposeIdentity)
        {
            return null;
        }

        if (heroView == "interior")
        {
            return HasInteriorImage && details?.StudioImages is { } interior
                && interior.TryGetValue("interior", out var picture)
                    ? picture
                    : null;
        }

        var renders = GalleryRenders();
        if (heroAngleCode is { } selected
            && renders.FirstOrDefault(render => render.Code == selected) is { } chosen)
        {
            return chosen.Image;
        }

        if (renders.Count > 0)
        {
            return renders[0].Image;
        }

        return details?.StudioImages is { } images && images.TryGetValue("exterior", out var exterior)
            ? exterior
            : null;
    }

    private string SelectedAngleCodeLabel()
    {
        var code = heroAngleCode
            ?? CarGallery.Selected?.Invoke()
            ?? GalleryRenders().Select(render => (int?)render.Code).FirstOrDefault();
        return code is { } selected ? AngleLabel(selected) : Text("Car.Info.View.Exterior", "Exterior");
    }

    private string SelectedAngleLabel() => SelectedAngleCodeLabel();

    private static string AngleLabel(int code)
    {
        var angle = CarRenderCode.Angle(code);
        var name = angle switch
        {
            0 => Text("Settings.VehicleImage.SideProfile", "Side profile"),
            1 => Text("Settings.VehicleImage.FrontThreeQuarter", "Front three-quarter"),
            2 => Text("Settings.VehicleImage.FrontDirect", "Front direct"),
            3 => Text("Settings.VehicleImage.RearThreeQuarter", "Rear three-quarter"),
            4 => Text("Settings.VehicleImage.RearProfile", "Rear profile"),
            5 => Text("Settings.VehicleImage.Overhead", "Overhead"),
            _ => Text("CarGalleryPlain", "Angle {0}", angle)
        };
        return CarRenderCode.IsOpaque(code)
            ? Text("CarGalleryBackground", "{0}, with background", name)
            : name;
    }

    private void RebuildHeroAngles()
    {
        heroAngles.Clear();
        RefreshGalleryRenders();
        if (!CanExposeIdentity)
        {
            return;
        }

        var renders = GalleryRenders();
        var preferred = heroAngleCode ?? CarGallery.Selected?.Invoke();
        var selected = preferred is { } wanted && renders.Any(render => render.Code == wanted)
            ? wanted
            : renders.Select(render => (int?)render.Code).FirstOrDefault();
        heroAngleCode = selected;
        var exteriorSelected = heroView == "exterior";
        foreach (var render in renders)
        {
            heroAngles.Add(new CarHeroAngle(
                render.Code, AngleLabel(render.Code), exteriorSelected && render.Code == selected));
        }
    }

    /// <summary>
    /// The supplied image for the chosen view, or the model's outline for the exterior. An interior
    /// view without a downloaded picture draws the page-owned placeholder instead of an exterior
    /// outline dressed up as an interior.
    /// </summary>
    private string? shownHeroUriKey;
    private string? shownHeroModel;

    private void ShowHeroImage()
    {
        if (!CanExposeIdentity)
        {
            shownHeroUriKey = string.Empty;
            shownHeroModel = null;
            CarPicture.ModelName = null;
            CarPicture.Image = null;
            return;
        }

        var interiorWithoutImage = HasInteriorPlaceholder && heroView == "interior" && !HasInteriorImage;
        var image = HeroImageUri();
        // Keep the model so a render that fails to decode still falls back to its own outline.
        var model = interiorWithoutImage ? null : ModelNameText;
        var uriKey = image?.AbsoluteUri ?? string.Empty;
        // Every projection supplies a fresh Uri instance for the same file; re-assigning it
        // redrew (and re-decoded) the hero on every rebuild. Compare by value and skip.
        if (string.Equals(uriKey, shownHeroUriKey, StringComparison.Ordinal)
            && string.Equals(model, shownHeroModel, StringComparison.Ordinal)
            && shownHeroUriKey is not null)
        {
            return;
        }

        shownHeroUriKey = uriKey;
        shownHeroModel = model;
        CarPicture.ModelName = model;
        CarPicture.Image = image;
    }

    /// <summary>The view choice appears whenever the car has an exterior angle or an interior view.</summary>
    public Visibility HeroSelectorVisibility =>
        VisibleWhen(HasInteriorView || HasExteriorImage || heroAngles.Count > 1);

    public Visibility HeroExteriorVisibility =>
        VisibleWhen(CanExposeIdentity && (HasExteriorImage || HasInteriorView)
            && heroAngles.Count <= 1);

    public Visibility HeroInteriorVisibility =>
        VisibleWhen(HasInteriorView);

    /// <summary>The VIN may be copied only when it is whole; a withheld VIN is a refusal.</summary>
    internal static string? CopyableVin(bool canExposeIdentity, bool redact, string? vin) =>
        CarIdentityRules.CopyableVin(canExposeIdentity, redact, vin);

    private void CopyVinClick(object sender, RoutedEventArgs e)
    {
        var value = CarIdentityRules.CopyableVin(
            CanExposeIdentity, PrivacyRedactionEnabled, IdentityProjection.Vin);
        if (value is null)
        {
            reportNoticeText = PrivacyRedactionEnabled
                ? Text("Car.Info.CopyVin.NoticeRedacted", "The VIN was withheld because privacy redaction is on")
                : Text("Car.Info.CopyVin.Missing", "No VIN was reported; nothing was copied");
            Refresh();
            return;
        }

        CopyToClipboard(value, Text("Car.Info.CopyVin.Notice", "VIN copied to clipboard"));
    }

    /// <summary>
    /// Click, Enter and Space on the picture button all land here, so the keyboard and the
    /// pointer open the same full-size image. A render-less car has no photo and the button is
    /// disabled, but the guard stays for a click that raced a rebuild.
    /// </summary>
    private void HeroPictureClick(object sender, RoutedEventArgs e)
    {
        if (HasHeroPhoto)
        {
            AsyncFaults.FireAndForget("open-hero-image-full-size", () => OpenHeroImageFullSizeAsync());
        }
    }

    private async void HeroCopyImageClick(object sender, RoutedEventArgs e)
    {
        try
        {
            await CopyHeroImageAsync();
        }
        catch (Exception exception)
        {
            AsyncFaults.Report("car-hero-copy-click", exception,
                () => ShowReportNotice(Text("Car.ActionFailed", "That did not finish. Nothing was changed. Details are in the log.")));
        }
    }

    private async void HeroSaveImageClick(object sender, RoutedEventArgs e)
    {
        try
        {
            await SaveHeroImageAsync();
        }
        catch (Exception exception)
        {
            AsyncFaults.Report("car-hero-save-click", exception,
                () => ShowReportNotice(Text("Car.ActionFailed", "That did not finish. Nothing was changed. Details are in the log.")));
        }
    }

    private async void HeroOpenImageClick(object sender, RoutedEventArgs e)
    {
        try
        {
            await OpenHeroImageFullSizeAsync();
        }
        catch (Exception exception)
        {
            AsyncFaults.Report("car-hero-open-click", exception,
                () => ShowReportNotice(Text("Car.ActionFailed", "That did not finish. Nothing was changed. Details are in the log.")));
        }
    }

    private async Task CopyHeroImageAsync()
    {
        var path = await HeroImageLocalPathAsync();
        if (path is null)
        {
            ReportImageUnavailable();
            return;
        }

        try
        {
            var file = await StorageFile.GetFileFromPathAsync(path);
            var package = new DataPackage();
            package.SetBitmap(RandomAccessStreamReference.CreateFromFile(file));
            Clipboard.SetContent(package);
            reportNoticeText = Text("Car.Info.ImageCopied", "Vehicle image copied to clipboard");
        }
        catch (Exception)
        {
            reportNoticeText = Text("Car.Info.ImageCopyFailed", "The vehicle image could not be copied");
        }

        Refresh();
    }

    private async Task SaveHeroImageAsync()
    {
        var path = await HeroImageLocalPathAsync();
        if (path is null)
        {
            ReportImageUnavailable();
            return;
        }

        try
        {
            var bytes = await File.ReadAllBytesAsync(path);
            var extension = Path.GetExtension(path);
            if (string.IsNullOrEmpty(extension))
            {
                extension = ".png";
            }

            var result = await CarExportService.SaveBytesAsync(
                WindowHandle,
                SuggestedImageName(extension),
                Text("Car.Info.ImageFileType", "Image"),
                extension,
                bytes);
            ShowExportResult(result, Text("Car.Info.ImageSaved", "Vehicle image saved"));
        }
        catch (Exception)
        {
            reportNoticeText = Text("Car.Info.ImageSaveFailed", "The vehicle image could not be saved");
        }

        Refresh();
    }

    private async Task OpenHeroImageFullSizeAsync()
    {
        var path = await HeroImageLocalPathAsync();
        if (path is null)
        {
            ReportImageUnavailable();
            return;
        }

        try
        {
            var file = await StorageFile.GetFileFromPathAsync(path);
            var opened = await Launcher.LaunchFileAsync(file);
            reportNoticeText = opened
                ? Text("Car.Info.ImageOpened", "Vehicle image opened")
                : Text("Car.Info.ImageOpenFailed", "The vehicle image could not be opened");
        }
        catch (Exception)
        {
            reportNoticeText = Text("Car.Info.ImageOpenFailed", "The vehicle image could not be opened");
        }

        Refresh();
    }

    /// <summary>
    /// A file URI stays where it is; a provider HTTPS picture is fetched once into a temp file
    /// so copy, save and open all act on the same local image.
    /// </summary>
    private async Task<string?> HeroImageLocalPathAsync()
    {
        if (HeroImageUri() is not { } uri)
        {
            return null;
        }

        try
        {
            return await heroImageFiles.ResolveAsync(uri);
        }
        catch (Exception exception)
        {
            StartupLog.Write("car-hero-image", exception);
            return null;
        }
    }

    private void ReportImageUnavailable()
    {
        reportNoticeText = CarInfoText.NoImage;
        Refresh();
    }

    /// <summary>Reads a bounded response body; the cache rejects anything above its own limit.</summary>
    private static async Task<byte[]> DownloadHeroImageAsync(Uri uri)
    {
        using var response = await HeroImageClient
            .GetAsync(uri, HttpCompletionOption.ResponseHeadersRead)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength is > CarHeroImageCache.MaxBytes)
        {
            throw new InvalidDataException(AppStrings.Get("Parity.TheVehicleImageIsLargerThanTheSupportedLimit", AppStrings.Get("Parity.TheVehicleImageIsLargerThanTheSupportedLimit", "The vehicle image is larger than the supported limit.")));
        }

        await using var source = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await source.ReadAsync(chunk).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + read > CarHeroImageCache.MaxBytes)
            {
                throw new InvalidDataException(AppStrings.Get("Parity.TheVehicleImageIsLargerThanTheSupportedLimit", AppStrings.Get("Parity.TheVehicleImageIsLargerThanTheSupportedLimit", "The vehicle image is larger than the supported limit.")));
            }

            buffer.Write(chunk, 0, read);
        }

        return buffer.ToArray();
    }

    private string SuggestedImageName(string extension)
    {
        var stem = new string((TitleTextValue.Length > 0 ? TitleTextValue : "vehicle")
            .Select(character => char.IsLetterOrDigit(character) || character is '-' or '_'
                ? character : '_')
            .ToArray()).Trim('_');
        if (stem.Length == 0)
        {
            stem = "vehicle";
        }

        return stem[..Math.Min(stem.Length, 64)] + "-render" + extension;
    }

    /// <summary>
    /// Builds the map menu for the parking row after the page's consent and privacy gate. Each
    /// action re-checks consent through <see cref="ConsentedMapSection"/> before it can act.
    /// </summary>
    private void OpenMapsMenuClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || ConsentedMapSection(sender) is not { } section)
        {
            return;
        }

        var flyout = new MenuFlyout();
        var apple = new MenuFlyoutItem { Text = section.AppleMapsLabel, Tag = section.AnchorId };
        apple.Click += OpenAppleMapsClick;
        flyout.Items.Add(apple);
        var google = new MenuFlyoutItem
        {
            Text = section.GoogleMapsLabel,
            Tag = section.AnchorId,
            IsEnabled = section.HasCoordinates
        };
        google.Click += OpenGoogleMapsClick;
        flyout.Items.Add(google);
        var copy = new MenuFlyoutItem
        {
            Text = section.CopyCoordinatesLabel,
            Tag = section.AnchorId,
            IsEnabled = section.HasCoordinates
        };
        copy.Click += CopyCoordinatesClick;
        flyout.Items.Add(copy);
        flyout.ShowAt(button);
    }

    private void OpenAppleMapsClick(object sender, RoutedEventArgs e)
    {
        if (ConsentedMapSection(sender) is not { } section)
        {
            return;
        }

        var uri = section.HasCoordinates
            ? AppleMapsUri(section.Latitude!.Value, section.Longitude!.Value)
            : section.Link;
        if (uri is not null)
        {
            _ = Launch(uri, section.AnchorId);
        }
    }

    private void OpenGoogleMapsClick(object sender, RoutedEventArgs e)
    {
        if (ConsentedMapSection(sender) is not { } section || !section.HasCoordinates)
        {
            return;
        }

        _ = Launch(GoogleMapsUri(section.Latitude!.Value, section.Longitude!.Value), section.AnchorId);
    }

    private void CopyCoordinatesClick(object sender, RoutedEventArgs e)
    {
        if (ConsentedMapSection(sender) is not { } section || !section.HasCoordinates)
        {
            return;
        }

        CopyToClipboard(section.CoordinatesText,
            Text("Car.Info.CoordinatesCopied", "Coordinates copied to clipboard"), section.AnchorId);
    }

    /// <summary>Every map action re-checks consent, so a stale flyout cannot bypass the setting.</summary>
    private CarInfoSection? ConsentedMapSection(object sender)
    {
        var anchor = (sender as FrameworkElement)?.Tag as string;
        if (PrivacyRedactionEnabled || !LocationConsentEnabled)
        {
            ShowSectionResult(anchor, LocationConsentEnabled ? RedactionNoteText : ConsentNoteText);
            return null;
        }

        return allSections.FirstOrDefault(candidate =>
            string.Equals(candidate.AnchorId, anchor, StringComparison.Ordinal));
    }

    private static Uri AppleMapsUri(double latitude, double longitude) => new(FormattableString.Invariant(
        $"https://maps.apple.com/?ll={latitude:0.00000},{longitude:0.00000}&q={latitude:0.00000},{longitude:0.00000}"));

    private static Uri GoogleMapsUri(double latitude, double longitude) => new(FormattableString.Invariant(
        $"https://www.google.com/maps/search/?api=1&query={latitude:0.00000},{longitude:0.00000}"));

    private void CopyReportClick(object sender, RoutedEventArgs e)
    {
        if (!CanExposeIdentity)
        {
            ShowReportNotice(Text("Car.Info.Identity.Unavailable",
                "The report needs identity access; turn off privacy redaction or enable vehicle identity."));
            return;
        }

        CopyToClipboard(ReportText(), Text("Car.Info.ReportCopied", "Vehicle report copied to clipboard"));
    }

    private void ShareReportClick(object sender, RoutedEventArgs e)
    {
        if (!CanExposeIdentity)
        {
            ShowReportNotice(Text("Car.Info.Identity.Unavailable",
                "The report needs identity access; turn off privacy redaction or enable vehicle identity."));
            return;
        }

        var (done, error) = CarExportService.Share(
            Text("Car.Info.ReportTitle", "Hisingen vehicle report"), ReportText(), WindowHandle);
        reportNoticeText = error ?? (done
            ? Text("Car.Info.ReportShared", "Vehicle report sent to the share sheet")
            : Text("Car.Info.Share.Cancelled", "The share sheet was closed; nothing was sent"));
        Refresh();
    }

    private async void SaveReportClick(object sender, RoutedEventArgs e)
    {
        try
        {
            await SaveReportClickCoreAsync(sender, e);
        }
        catch (Exception exception)
        {
            AsyncFaults.Report("save-report-click", exception,
                () => ShowReportNotice(Text("Car.ActionFailed", "That did not finish. Nothing was changed. Details are in the log.")));
        }
    }

    private async Task SaveReportClickCoreAsync(object sender, RoutedEventArgs e)
    {
        if (!CanExposeIdentity)
        {
            ShowReportNotice(Text("Car.Info.Identity.Unavailable",
                "The report needs identity access; turn off privacy redaction or enable vehicle identity."));
            return;
        }

        var title = TitleTextValue;
        var pdf = CarReportPdf.FromText(title, ReportText(), Now);
        var result = await CarExportService.SaveBytesAsync(
            WindowHandle,
            CarReportPdf.SuggestedFileName(title, Now),
            Text("Car.Info.PdfLabel", "PDF document"),
            ".pdf",
            pdf);
        ShowExportResult(result,
            Text("Car.Info.ReportSaved", "Vehicle report saved as PDF"));
    }

    private string ReportText() => CarInfoExporter.VehicleReport(
        TitleTextValue, VinTextValue,
        allSections, Now, AgeWithTime, PrivacyRedactionEnabled,
        ReportContext());

    /// <summary>The macOS summary rows: source age, powertrain, energy, service, SoH and parking.</summary>
    private CarReportContext ReportContext()
    {
        var state = details?.HealthState;
        var architecture = state?.Powertrain switch
        {
            VehiclePowertrain.BatteryElectric => Text("Car.Info.PowertrainBev", "Battery electric"),
            VehiclePowertrain.PlugInHybrid => Text("Car.Info.PowertrainPhev", "Plug-in hybrid"),
            VehiclePowertrain.MildHybrid => Text("Car.Info.PowertrainMhev", "Mild hybrid"),
            VehiclePowertrain.Combustion => Text("Car.Info.PowertrainIce", "Combustion"),
            _ => null
        };
        var parking = details?.Card("parking");
        return new CarReportContext(
            Build?.ModelName ?? (ModelNameText.Length == 0 ? null : ModelNameText),
            Build?.ModelYear ?? (ModelYearValue.Length == 0 ? null : ModelYearValue),
            Build?.RegistrationNumber,
            Build?.InternalVehicleIdentifier,
            architecture,
            format,
            details?.LastReadingAt ?? Now,
            Source: details?.Provenance.Source,
            DataAge: details?.LastReadingAt is { } at ? AgeWithTime(at, Now) : null,
            ChargingStateName: details?.ChargingStateName,
            ChargeTargetPercent: details?.ChargeTargetPercent,
            OdometerKm: details?.OdometerKm ?? details?.Warranty?.OdometerKm,
            BatteryPercent: state?.BatteryPercentage ?? details?.BatteryPercent,
            RangeKm: state?.RangeKm ?? details?.RangeKm,
            ExteriorPaint: Build?.ExteriorColour,
            Upholstery: Build?.Upholstery,
            BuildWeek: Build?.BuildWeekLabel,
            FactorySpecificationCode: Build?.FactorySpecificationCode,
            Market: Build?.Market,
            SoftwareVersion: Build?.SoftwareVersion,
            ServiceDueDays: details?.Service?.DaysToService,
            InServiceDate: details?.Warranty?.InServiceDate,
            FactoryWarrantyUntil: details?.Warranty?.FactoryValidUntil,
            BatteryHealth: details?.BatteryHealth,
            ParkingAddress: details?.ParkingAddress,
            Latitude: parking?.Latitude ?? allSections
                .FirstOrDefault(section => string.Equals(section.AnchorId, "parking", StringComparison.Ordinal))
                ?.Latitude,
            Longitude: parking?.Longitude ?? allSections
                .FirstOrDefault(section => string.Equals(section.AnchorId, "parking", StringComparison.Ordinal))
                ?.Longitude);
    }

    private nint WindowHandle => (Application.Current as App)?.CarWindowHandle ?? 0;

    private string? Nickname => (Application.Current as App)?.CarNickname;

    private void CopyHandoverClick(object sender, RoutedEventArgs e)
    {
        if (!CanExposeIdentity)
        {
            ShowReportNotice(Text("Car.Info.Identity.Unavailable",
                "The report needs identity access; turn off privacy redaction or enable vehicle identity."));
            return;
        }

        var text = CarInfoExporter.HandoverPack(
            TitleTextValue, VinTextValue,
            allSections, Now, AgeWithTime, PrivacyRedactionEnabled);
        CopyToClipboard(text, Text("Car.Info.Handover.Copied", "Handover pack copied to clipboard"));
    }

    private async void ExportHandoverClick(object sender, RoutedEventArgs e)
    {
        try
        {
            await ExportHandoverClickCoreAsync(sender, e);
        }
        catch (Exception exception)
        {
            AsyncFaults.Report("export-handover-click", exception,
                () => ShowReportNotice(Text("Car.ActionFailed", "That did not finish. Nothing was changed. Details are in the log.")));
        }
    }

    private async Task ExportHandoverClickCoreAsync(object sender, RoutedEventArgs e)
    {
        if (!CanExposeIdentity)
        {
            ShowReportNotice(Text("Car.Info.Identity.Unavailable",
                "The report needs identity access; turn off privacy redaction or enable vehicle identity."));
            return;
        }

        if (details is not { } supplied)
        {
            ShowReportNotice(Text("Car.Info.Handover.NoData",
                "No vehicle details are available yet; refresh the car and try again."));
            return;
        }

        var pack = CarHandoverPackBuilder.Build(new CarHandoverInput(
            ModelNameText.Length == 0 ? null : ModelNameText,
            ModelYearValue.Length == 0 ? null : ModelYearValue,
            VinTextValue,
            IncludesIdentifiers: !PrivacyRedactionEnabled,
            format,
            Now,
            RegistrationNumber: Build?.RegistrationNumber,
            InternalVehicleIdentifier: Build?.InternalVehicleIdentifier,
            FactorySpecificationCode: Build?.FactorySpecificationCode,
            BuildWeek: Build?.BuildWeekLabel,
            Market: Build?.Market,
            ExteriorColour: Build?.ExteriorColour,
            Upholstery: Build?.Upholstery,
            OdometerKm: supplied.OdometerKm ?? supplied.Warranty?.OdometerKm,
            BatteryHealth: supplied.BatteryHealth,
            Service: supplied.Service,
            Warranty: supplied.Warranty,
            Sessions: supplied.HandoverSessions,
            Trips: supplied.HandoverTrips,
            ReportText: ReportText(),
            LastReadingAt: supplied.LastReadingAt,
            Nickname: Nickname,
            BatterySerial: supplied.BatterySerial,
            Equipment: EquipmentDetails(),
            Maintenance: MaintenanceRows(supplied),
            Text: (key, fallback) => Text(key, fallback)));

        var result = await CarExportService.ExportFolderAsync(WindowHandle, pack);
        ShowExportResult(result,
            Text("Car.Info.Handover.Exported", "Handover folder written"));
    }

    /// <summary>The provider's equipment facts shown in the capabilities inspector, if any.</summary>
    private IReadOnlyList<CarHandoverField> EquipmentDetails() =>
        details?.EquipmentDetails is { Count: > 0 } supplied
            ? supplied
            : details?.Card("provider-scope") is { } scope
                ? scope.Rows
                    .Where(row => !row.IsPrivate && !row.IsRaw && row.HasValue)
                    .Select(row => new CarHandoverField(row.Label, row.Value!, row.Source))
                    .ToArray()
                : [];

    private static IReadOnlyList<CarHandoverMaintenance> MaintenanceRows(CarInfoDetails supplied)
    {
        var rows = new List<CarHandoverMaintenance>();
        if (supplied.Service is { } service)
        {
            if (service.DaysToService is { } days)
            {
                rows.Add(new CarHandoverMaintenance(
                    supplied.Service.Trigger ?? Text("Car.Info.ServiceDue", "Service due"),
                    PerformedAt: null,
                    OdometerKm: null,
                    Source: string.Format(CultureInfo.CurrentCulture,
                        Text("Parity.InDays", "in {0} days"), days)));
            }

            if (service.PreferredWorkshopName is { } workshop)
            {
                rows.Add(new CarHandoverMaintenance(
                    Text("Car.Info.Workshop", "Preferred workshop"), Source: workshop));
            }
        }

        if (supplied.Warranty is { } warranty)
        {
            if (warranty.InServiceDate is { } inService)
            {
                rows.Add(new CarHandoverMaintenance(
                    Text("Car.Info.InServiceDate", "In-service date"), inService));
            }

            if (warranty.PlanName is { } plan)
            {
                rows.Add(new CarHandoverMaintenance(AppStrings.Get("Parity.WarrantyPlan", AppStrings.Get("Parity.WarrantyPlan", "Warranty plan")), Source: plan));
            }
        }

        return rows;
    }

    private void ExportPassportClick(object sender, RoutedEventArgs e)
    {
        if (!CanExposeIdentity)
        {
            ShowReportNotice(Text("Car.Info.Identity.Unavailable",
                "The report needs identity access; turn off privacy redaction or enable vehicle identity."));
            return;
        }

        var csv = PassportCsv();
        if (csv is null)
        {
            ShowReportNotice(Text("Car.Info.Passport.None", "No factory passport was reported"));
            return;
        }

        CopyToClipboard(csv, Text("Car.Info.Passport.Copied", "Factory passport CSV copied to clipboard"));
    }

    private async void SavePassportClick(object sender, RoutedEventArgs e)
    {
        try
        {
            await SavePassportClickCoreAsync(sender, e);
        }
        catch (Exception exception)
        {
            AsyncFaults.Report("save-passport-click", exception,
                () => ShowReportNotice(Text("Car.ActionFailed", "That did not finish. Nothing was changed. Details are in the log.")));
        }
    }

    private async Task SavePassportClickCoreAsync(object sender, RoutedEventArgs e)
    {
        if (!CanExposeIdentity)
        {
            ShowReportNotice(Text("Car.Info.Identity.Unavailable",
                "The report needs identity access; turn off privacy redaction or enable vehicle identity."));
            return;
        }

        var csv = PassportCsv();
        if (csv is null)
        {
            ShowReportNotice(Text("Car.Info.Passport.None", "No factory passport was reported"));
            return;
        }

        var result = await CarExportService.SaveTextAsync(
            WindowHandle, "hisingen-factory-passport", Text("Car.Info.CsvLabel", "CSV document"), ".csv", csv);
        ShowExportResult(result, Text("Car.Info.Passport.Saved", "Factory passport CSV saved"));
    }

    /// <summary>The window-sticker CSV built from the factory build and the provider inspector rows.</summary>
    private string? PassportCsv()
    {
        var passport = new CarPassportInput(
            VinTextValue, Now, PrivacyRedactionEnabled,
            ModelName: Build?.ModelName ?? (ModelNameText.Length == 0 ? null : ModelNameText),
            ModelYear: Build?.ModelYear ?? (ModelYearValue.Length == 0 ? null : ModelYearValue),
            Nickname: Nickname,
            RegistrationNumber: Build?.RegistrationNumber,
            InternalVehicleIdentifier: Build?.InternalVehicleIdentifier,
            FactorySpecificationCode: Build?.FactorySpecificationCode,
            BuildWeek: Build?.BuildWeekLabel,
            BuildDate: Build?.BuildDate,
            Market: Build?.Market,
            ExteriorColour: Build?.ExteriorColour,
            Upholstery: Build?.Upholstery,
            DriveType: Build?.DriveType,
            EnginePowerKw: Build?.EnginePowerKw,
            Gearbox: Build?.Gearbox,
            GrossWeightKg: Build?.GrossWeightKg,
            FuelType: Build?.FuelType,
            BatterySerial: details?.BatterySerial,
            SoftwareVersion: Build?.SoftwareVersion,
            ContentCodes: details?.ContentCodes,
            Equipment: EquipmentDetails());
        return passport.ModelName is null
            && passport.FactorySpecificationCode is null
            && passport.RegistrationNumber is null
            && passport.ExteriorColour is null
            && passport.BatterySerial is null
            && (passport.Equipment?.Count ?? 0) == 0
                ? null
                : CarInfoExporter.PassportCsv(passport);
    }

    private void OpenSectionLinkClick(object sender, RoutedEventArgs e)
    {
        var anchor = (sender as Button)?.Tag as string;
        var section = allSections.FirstOrDefault(candidate =>
            string.Equals(candidate.AnchorId, anchor, StringComparison.Ordinal));
        if (section?.Link is not { } uri)
        {
            return;
        }

        if (!LocationConsentEnabled || PrivacyRedactionEnabled)
        {
            ShowSectionResult(anchor, ConsentNoteText.Length > 0
                ? ConsentNoteText
                : RedactionNoteText);
            return;
        }

        _ = Launch(uri, anchor);
    }

    /// <summary>A card raises the action it drew; the shell performs the authority check.</summary>
    private void CommandActionClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not CarCommandAction action || !action.IsEnabled)
        {
            return;
        }

        CommandRequested?.Invoke(this, action);
    }

    private void OpenSectionNavigationClick(object sender, RoutedEventArgs e)
    {
        var anchor = (sender as Button)?.Tag as string;
        var section = allSections.FirstOrDefault(candidate =>
            string.Equals(candidate.AnchorId, anchor, StringComparison.Ordinal));
        if (section?.SettingsDestination is { } settings)
        {
            SettingsRequested?.Invoke(this, settings);
        }
        else if (section?.NavigationDestination is { } destination)
        {
            Request(destination);
        }
    }

    private void OpenSectionSecondaryNavigationClick(object sender, RoutedEventArgs e)
    {
        var anchor = (sender as Button)?.Tag as string;
        var section = allSections.FirstOrDefault(candidate =>
            string.Equals(candidate.AnchorId, anchor, StringComparison.Ordinal));
        if (section?.SecondaryNavigationDestination is { } destination)
        {
            Request(destination);
        }
    }

    private async Task Launch(Uri uri, string? anchorId = null)
    {
        string outcome;
        try
        {
            var accepted = uriLauncher is not null
                ? await uriLauncher(uri)
                : await Launcher.LaunchUriAsync(uri);
            outcome = accepted
                ? Text("Car.Info.Maps.Opened", "Maps link opened")
                : Text("Car.Info.Maps.Rejected", "The operating system did not open the maps link");
        }
        catch (Exception exception)
        {
            StartupLog.Write("car-maps-launch", exception);
            outcome = Text("Car.Info.Maps.Failed", "The maps link could not be opened");
        }

        ShowSectionResult(anchorId, outcome);
    }

    private void CopyToClipboard(string value, string notice, string? anchorId = null)
    {
        string outcome;
        try
        {
            var package = new DataPackage();
            package.SetText(value);
            Clipboard.SetContent(package);
            outcome = notice;
        }
        catch (Exception)
        {
            outcome = Text("Car.Info.Copy.Failed", "Copy failed. Nothing was changed.");
        }

        ShowSectionResult(anchorId, outcome);
    }

    private void ShowReportNotice(string notice)
    {
        reportNoticeText = notice;
        Refresh();
    }

    /// <summary>
    /// A cancel keeps the page quiet, a saved file confirms, and every failure writes the
    /// service's own reason so an export can never fail without a notice.
    /// </summary>
    private void ShowExportResult(CarExportResult result, string success)
    {
        reportNoticeText = result.Outcome switch
        {
            CarExportOutcome.Saved => success,
            CarExportOutcome.Cancelled => string.Empty,
            _ => result.Error ?? Text("Car.Info.Export.Failed",
                "The export failed and nothing was written.")
        };
        Refresh();
    }

    private void OpenNowClick(object sender, RoutedEventArgs e) => Request(ViewSurface.Now);

    private void OpenLogClick(object sender, RoutedEventArgs e) => Request(ViewSurface.Log);

    private void Request(ViewSurface surface)
    {
        Navigation = Navigation.SelectTab(surface);
        NavigateRequested?.Invoke(this, surface);
    }
}

/// <summary>One figure-over-label specification row, keyed to its stable section anchor.</summary>
public sealed class CarSpecificationRow
{
    public CarSpecificationRow(
        string anchorId,
        string label,
        string value,
        string stateText,
        string freshnessText,
        int tabIndex)
    {
        AnchorId = anchorId;
        Label = label;
        Value = value;
        StateText = stateText;
        FreshnessText = freshnessText;
        TabIndex = tabIndex;
        AutomationText = $"{label}, {value}";
    }

    public string AnchorId { get; }
    public string Label { get; }
    public string Value { get; }
    public string StateText { get; }
    public string FreshnessText { get; }
    public int TabIndex { get; }
    public string AutomationText { get; }
}

/// <summary>One figure over its muted label, drawn in the three-column figure grid under the VIN.</summary>
public sealed class CarSpecFigure : INotifyPropertyChanged
{
    private double columnWidth = double.NaN;

    public CarSpecFigure(string value, string label)
    {
        Value = value;
        Label = label;
    }

    public string Value { get; }
    public string Label { get; }

    /// <summary>Width the page gives the figure; NaN lets the layout size it.</summary>
    public double ColumnWidth
    {
        get => columnWidth;
        set
        {
            if (columnWidth.Equals(value))
            {
                return;
            }

            columnWidth = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ColumnWidth)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}
