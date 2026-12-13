using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Threading;
using Hisingen.Domain;
using Hisingen.Persistence.Notifications;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;

namespace Hisingen.App.Platform;

/// <summary>
/// Thin Windows App SDK adapter for native banners. NotificationPublishPolicy makes every
/// decision; this class only renders an allowed decision into a payload and routes a confirmed
/// activation back to the app. The payload holds no VIN, coordinates or tokens. A button action
/// carries the opaque car reference so a cold-start tap still selects the right car. Deferred
/// quiet-hours banners are re-evaluated on a timer. The optional warning badge follows the same
/// policy and is cleared only when the last warning car goes online again.
/// </summary>
internal sealed class NativeNotificationPublisher : IDisposable
{
    private const string Group = "hisingen.notices";
    private const string ArgumentKey = "hisingen.notice";
    private const int NoApplicationIdentity = unchecked((int)0x80073D57);
    private static readonly string KindKey =
        NotificationIdentifier("hisingen.notice.kind", "notification kind argument");
    private static readonly string DestinationKey =
        NotificationIdentifier("hisingen.notice.destination", "notification destination argument");
    private static readonly string ActionKey =
        NotificationIdentifier("hisingen.notice.action", "notification quick action argument");
    private static readonly string VehicleKey =
        NotificationIdentifier("hisingen.notice.vehicle", "notification vehicle reference argument");

    private static readonly TimeSpan RetryInterval = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan DeferredLifetime = TimeSpan.FromHours(24);
    private const int MaximumDeferred = 20;

    // Confirmed activations use the claim store's 7-day horizon rather than the deferred
    // queue's 24 hours: a posted banner can sit unread in the Action Center long after a
    // queued banner would have expired, and the durable once-per-day claim for that same
    // banner lives for 7 days (NotificationClaimLimits.Retention), so a click inside that
    // window still resolves its confirmed deep link while older clicks fall back to the
    // generic destination arguments the payload already carries. The 128-entry cap bounds
    // memory in a busy process regardless, FIFO-evicting the oldest confirmed activations
    // (the newest banners, which are the ones a reader actually clicks, are always kept).
    internal static readonly TimeSpan ConfirmedActivationLifetime = TimeSpan.FromDays(7);
    internal const int MaximumConfirmedActivations = 128;

    private readonly Func<NotificationPolicy> settings;
    private readonly NotificationPublishPolicy policy;
    private readonly Func<DateTimeOffset> clock;
    private readonly Func<nint> windowHandle;
    private readonly NotificationWarningBadgeService warningBadge = new();

    // Inserts and pruning happen in Post, under `gate` like every other publish path, so the
    // count/order decisions in PruneConfirmedActivations are serialized. The map stays a
    // ConcurrentDictionary because the two removals outside the gate (an SDK invocation
    // racing a post, and Dispose's Clear) are atomic TryRemove/Clear calls that need no lock.
    private readonly ConcurrentDictionary<string, ConfirmedActivation> confirmedActivations = new(StringComparer.Ordinal);

    // Everything below the sequence counter is guarded by `gate`: publishes come from refresh
    // threads, while the retry timer and the SDK's activation callback run on their own threads.
    private readonly object gate = new();
    private readonly List<DeferredBanner> deferred = new();
    private readonly HashSet<string> offlineEpisodes = new(StringComparer.Ordinal);
    private readonly HashSet<string> warningVehicleReferences = new(StringComparer.Ordinal);
    private readonly System.Threading.Timer retryTimer;
    private int sequence;
    private bool listening;
    private bool warningBadgeVisible;
    private bool disposed;

    private static string NotificationIdentifier(string key, string fallback) => key;

    private sealed record DeferredBanner(NotificationDraft Draft, string DeepLink, bool Confirmed, DateTimeOffset QueuedAt);

    /// <summary>
    /// One posted confirmed banner's typed activation, its enqueue time on the injected clock,
    /// and the post sequence that produced its tag (the FIFO ordering key for cap eviction,
    /// independent of clock resolution or skew).
    /// </summary>
    internal sealed record ConfirmedActivation(ActivationRequest Request, DateTimeOffset QueuedAt, long Sequence);

    public NativeNotificationPublisher(
        Func<NotificationPolicy> settings,
        NotificationPublishPolicy? policy = null,
        Func<DateTimeOffset>? clock = null,
        Func<string, bool>? vehicleMuted = null,
        Func<nint>? windowHandle = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        this.settings = () =>
        {
            var current = settings();
            current.VehicleMuteProbe ??= vehicleMuted ?? DefaultVehicleMute;
            return current;
        };
        this.policy = policy ?? CreateDefaultPolicy();
        this.clock = clock ?? (static () => DateTimeOffset.Now);
        this.windowHandle = windowHandle ?? DefaultWindowHandle;
        retryTimer = new System.Threading.Timer(
            static state => ((NativeNotificationPublisher)state!).RetryDeferred(),
            this,
            Timeout.Infinite,
            Timeout.Infinite);
    }

    /// <summary>True when the SDK refused registration. The Settings page reports this even in an
    /// unpackaged build; a launch notice is only one of the surfaces.</summary>
    public static bool RegistrationUnavailable { get; private set; }

    /// <summary>Raised only for banners that carried an explicitly confirmed deep link or a
    /// quick action the reader pressed.</summary>
    public event Action<ActivationRequest>? ActivationRequested;

    /// <summary>Subscribes to invocations before the SDK registers the app for them.</summary>
    public bool Register()
    {
        lock (gate)
        {
            if (listening || disposed)
            {
                return listening;
            }

            AppNotificationManager.Default.NotificationInvoked += OnNotificationInvoked;
            listening = true;
        }

        try
        {
            AppNotificationManager.Default.Register();
            RegistrationUnavailable = false;
            return true;
        }
        catch (Exception exception)
        {
            // A portable launch has no package identity to hand the notification COM server.
            // Settings still reports RegistrationFailed; a warning on every launch only adds
            // noise to a limitation the reader cannot fix from the app.
            var expectedUnpackaged = exception is COMException { HResult: NoApplicationIdentity }
                && !OAuthProtocolRegistration.HasPackagedIdentity();
            if (!expectedUnpackaged)
            {
                StartupLog.Write("notification-register", exception);
            }

            lock (gate)
            {
                AppNotificationManager.Default.NotificationInvoked -= OnNotificationInvoked;
                listening = false;
                RegistrationUnavailable = true;
            }

            (Application.Current as Hisingen.App.App)?.ReportNotificationRegistrationFailure();
            return false;
        }
    }

    /// <summary>Reads the Windows permission state without posting anything.</summary>
    public NotificationPermissionState PermissionState()
    {
        if (RegistrationUnavailable)
        {
            return NotificationPermissionState.RegistrationFailed;
        }

        try
        {
            if (!AppNotificationManager.IsSupported())
            {
                return NotificationPermissionState.Unsupported;
            }

            return AppNotificationManager.Default.Setting switch
            {
                AppNotificationSetting.Enabled => NotificationPermissionState.Enabled,
                AppNotificationSetting.DisabledForApplication => NotificationPermissionState.DisabledForApplication,
                AppNotificationSetting.DisabledForUser => NotificationPermissionState.DisabledForUser,
                AppNotificationSetting.DisabledByGroupPolicy => NotificationPermissionState.DisabledByGroupPolicy,
                AppNotificationSetting.DisabledByManifest => NotificationPermissionState.DisabledByManifest,
                _ => NotificationPermissionState.Unsupported
            };
        }
        catch (Exception exception)
        {
            StartupLog.Write("notification-permission", exception);
            return NotificationPermissionState.QueryFailed;
        }
    }

    /// <summary>
    /// Windows has no runtime permission prompt. The request path registers again and reports the
    /// resulting state; the caller opens the system notification page when banners remain blocked.
    /// </summary>
    public bool RequestPermission()
    {
        if (!Register())
        {
            return false;
        }

        return PermissionState() == NotificationPermissionState.Enabled;
    }

    /// <summary>
    /// Posts an allowed banner. Deferred and suppressed decisions are returned untouched and
    /// never reach the native manager; a deferred banner stays the host's job to reschedule.
    /// </summary>
    public PublishDecision Publish(NotificationDraft draft, string deepLink = "", bool confirmed = false)
    {
        lock (gate)
        {
            ThrowIfDisposed();
            var now = clock();
            var currentSettings = settings();
            var decision = Evaluate(draft, deepLink, confirmed, now, currentSettings);
            UpdateWarningState(draft, currentSettings);
            if (decision.Status == ActivationStatus.Deferred)
            {
                Defer(new DeferredBanner(draft, deepLink, confirmed, now));
                return decision;
            }

            return Post(draft, decision, currentSettings);
        }
    }

    public PublishDecision PublishTest(bool masterEnabled, string title, string body)
    {
        lock (gate)
        {
            ThrowIfDisposed();
            var currentSettings = settings();
            var decision = TestNotificationDecision.Evaluate(currentSettings, masterEnabled, title, body, clock());
            var draft = new NotificationDraft(NotificationKind.ChargingStarted, title, body, false, "settings-test");
            return Post(draft, decision, currentSettings);
        }
    }

    /// <summary>
    /// The planner's tomorrow-prices notice follows the shared snapshot, which already folds in
    /// the dedicated opt-in, the master switch and the Notifications feature gate. The caller
    /// switches passed here may only narrow that snapshot flag further, never widen it.
    /// </summary>
    public PublishDecision PublishPlannerPrices(
        NotificationDraft draft, bool enabled, bool masterEnabled)
    {
        lock (gate)
        {
            ThrowIfDisposed();
            var now = clock();
            var currentSettings = settings();
            // The snapshot's flag already folds in the dedicated toggle, the raw master switch
            // and the Notifications feature gate, so the caller's switches may only narrow it,
            // never resurrect a family the snapshot turned off (feature or master off).
            currentSettings.PlannerPricesPublished =
                currentSettings.PlannerPricesPublished && enabled && masterEnabled;
            var decision = Evaluate(draft, string.Empty, confirmed: false, now, currentSettings);
            if (decision.Status == ActivationStatus.Deferred)
            {
                Defer(new DeferredBanner(draft, string.Empty, Confirmed: false, now));
                return decision;
            }

            return Post(draft, decision, currentSettings);
        }
    }

    /// <summary>
    /// Starts a new offline episode for a vehicle. Call it after a refresh succeeds, so the next
    /// outage posts its banner once instead of being silenced by the previous one. A successful
    /// refresh also clears that car's contribution to the warning badge; a still-active warning
    /// re-adds it when the same refresh publishes its warning draft.
    /// </summary>
    public void MarkOnline(string vehicleId)
    {
        if (string.IsNullOrEmpty(vehicleId))
        {
            return;
        }

        lock (gate)
        {
            offlineEpisodes.Remove(vehicleId);
            var reference = NotificationVehicleReference.ForVin(vehicleId);
            if (!warningVehicleReferences.Remove(reference))
            {
                return;
            }

            try
            {
                UpdateWarningBadge(settings());
            }
            catch (Exception exception)
            {
                StartupLog.Write("notification-mark-online", exception);
            }
        }
    }

    /// <summary>Drops one car from the warning badge after the reader mutes it.</summary>
    public void ForgetWarning(string vehicleId)
    {
        if (string.IsNullOrEmpty(vehicleId))
        {
            return;
        }

        lock (gate)
        {
            if (!warningVehicleReferences.Remove(NotificationVehicleReference.ForVin(vehicleId)))
            {
                return;
            }

            try
            {
                UpdateWarningBadge(settings());
            }
            catch (Exception exception)
            {
                StartupLog.Write("notification-forget-warning", exception);
            }
        }
    }

    /// <summary>Re-paints the warning badge after a preference change. The policy owns both the
    /// switch and the master gate, so turning either off clears the badge immediately.</summary>
    public void ApplyWarningBadge(NotificationPolicy currentSettings)
    {
        ArgumentNullException.ThrowIfNull(currentSettings);
        lock (gate)
        {
            if (disposed)
            {
                return;
            }

            UpdateWarningBadge(currentSettings);
        }
    }

    private void ThrowIfDisposed()
    {
        if (disposed)
        {
            throw new ObjectDisposedException(nameof(NativeNotificationPublisher));
        }
    }

    private PublishDecision Evaluate(NotificationDraft draft, string deepLink, bool confirmed, DateTimeOffset now,
        NotificationPolicy currentSettings)
    {
        currentSettings.PrivateDetailsBody = Localized(
            "Notification.PrivateDetailsBody", "Open Hisingen for details.");
        return policy.Evaluate(new PublishIntent(draft, deepLink, confirmed), currentSettings, now);
    }

    private void UpdateWarningState(NotificationDraft draft, NotificationPolicy currentSettings)
    {
        if (!NotificationPolicy.IsWarningBadgeKind(draft.Kind))
        {
            return;
        }

        var reference = NotificationVehicleReference.ForVin(draft.VehicleId);
        if (reference.Length == 0)
        {
            return;
        }

        if (currentSettings.IsVehicleMuted(draft.VehicleId))
        {
            warningVehicleReferences.Remove(reference);
        }
        else
        {
            warningVehicleReferences.Add(reference);
        }

        UpdateWarningBadge(currentSettings);
    }

    private void UpdateWarningBadge(NotificationPolicy currentSettings)
    {
        var show = NotificationWarningBadgeGate.ShouldShow(warningVehicleReferences.Count, currentSettings);
        if (show == warningBadgeVisible)
        {
            return;
        }

        warningBadgeVisible = show;
        warningBadge.Apply(windowHandle(), show, warningVehicleReferences.Count);
    }

    /// <summary>
    /// Posts an allowed decision. One offline banner per vehicle per episode: a second offline
    /// decision for the same vehicle is suppressed until MarkOnline clears the episode.
    /// </summary>
    private PublishDecision Post(NotificationDraft draft, PublishDecision decision, NotificationPolicy currentSettings)
    {
        if (!decision.ShouldPost)
        {
            return decision;
        }

        if (!listening)
        {
            return decision with { Status = ActivationStatus.Suppressed };
        }

        var offline = decision.Kind == NotificationKind.StaleTelemetry;
        if (offline && !offlineEpisodes.Add(draft.VehicleId))
        {
            return decision with { Status = ActivationStatus.Suppressed };
        }

        var postedSequence = Interlocked.Increment(ref sequence);
        var tag = "hisingen.notice." + decision.Kind + "."
            + postedSequence.ToString(CultureInfo.InvariantCulture);
        var activation = decision.Activation;
        var queuedAt = clock();
        if (activation is not null)
        {
            confirmedActivations[tag] = new ConfirmedActivation(activation.Value, queuedAt, postedSequence);
        }

        // Every Post caller holds `gate`, which serializes this prune against other posts.
        // Dismissed or expired banners otherwise had no removal path and leaked for the
        // lifetime of this singleton; pruning here keeps the map horizon- and cap-bounded.
        PruneConfirmedActivations(confirmedActivations, queuedAt);

        var destination = ValidDestination(activation?.DeepLink)
            ?? DestinationFor(decision.Kind);
        var vehicleReference = NotificationVehicleReference.ForVin(draft.VehicleId);
        var builder = new AppNotificationBuilder()
            .AddText(decision.Title)
            .AddText(decision.Body)
            .AddArgument(ArgumentKey, tag)
            .AddArgument(KindKey, decision.Kind.ToString())
            .AddArgument(DestinationKey, destination)
            .SetTag(tag)
            .SetGroup(Group);
        if (vehicleReference.Length > 0)
        {
            builder.AddArgument(VehicleKey, vehicleReference);
        }

        if (!currentSettings.Sounds || !NotificationPolicy.IsAudible(decision.Kind))
        {
            builder.MuteAudio();
        }

        // Quick actions are the explicit primary actions for the banner. Their arguments carry the
        // opaque car reference, so a cold-start press still selects the same car; Dismiss never
        // opens the app. Body taps remain hints because the action argument is button-only.
        var buttons = new List<AppNotificationButton>();
        foreach (var action in NotificationActionCatalog.For(decision.Kind))
        {
            var button = new AppNotificationButton(
                    Localized(action.LabelKey, action.FallbackLabel))
                .AddArgument(ArgumentKey, tag)
                .AddArgument(ActionKey, action.Action)
                .AddArgument(DestinationKey, destination)
                .AddArgument(KindKey, decision.Kind.ToString());
            if (vehicleReference.Length > 0)
            {
                button.AddArgument(VehicleKey, vehicleReference);
            }

            buttons.Add(button);
        }

        var open = new AppNotificationButton(PrimaryActionLabel(decision.Kind))
            .AddArgument(ArgumentKey, tag)
            .AddArgument(ActionKey, NotificationActivationRouter.OpenAction)
            .AddArgument(DestinationKey, destination)
            .AddArgument(KindKey, decision.Kind.ToString());
        if (vehicleReference.Length > 0)
        {
            open.AddArgument(VehicleKey, vehicleReference);
        }

        buttons.Add(open);
        if (buttons.Count < 5)
        {
            buttons.Add(new AppNotificationButton(
                    Localized("Notification.Action.Dismiss", "Dismiss"))
                .AddArgument(ArgumentKey, tag)
                .AddArgument(ActionKey, NotificationActivationRouter.DismissAction));
        }

        foreach (var button in buttons)
        {
            builder.AddButton(button);
        }

        var notification = builder.BuildNotification();
        notification.ExpiresOnReboot = false;
        if (NotificationPolicy.IsUrgent(decision.Kind))
        {
            notification.Priority = AppNotificationPriority.High;
        }

        try
        {
            AppNotificationManager.Default.Show(notification);
        }
        catch (COMException exception)
        {
            StartupLog.Write("notification-show", exception);
            // No identity, revoked permission or a full Action Center: drop the in-memory
            // activation too, so a stale banner cannot hand off to a command later. The offline
            // episode stays open, so a later attempt can still deliver its banner.
            confirmedActivations.TryRemove(tag, out _);
            if (offline)
            {
                offlineEpisodes.Remove(draft.VehicleId);
            }

            return decision with { Status = ActivationStatus.Suppressed };
        }

        return decision;
    }

    /// <summary>
    /// Drops confirmed activations past <see cref="ConfirmedActivationLifetime"/> and then
    /// FIFO-evicts the oldest by post sequence until at most
    /// <see cref="MaximumConfirmedActivations"/> remain. Callers serialize posts under
    /// `gate` (Post does); a concurrent invocation removal racing this snapshot only makes
    /// an entry disappear sooner, which TryRemove tolerates.
    /// </summary>
    internal static void PruneConfirmedActivations(
        ConcurrentDictionary<string, ConfirmedActivation> activations,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(activations);
        var cutoff = now - ConfirmedActivationLifetime;
        foreach (var expired in activations
                     .Where(pair => pair.Value.QueuedAt < cutoff)
                     .Select(pair => pair.Key).ToArray())
        {
            activations.TryRemove(expired, out _);
        }

        var excess = activations.Count - MaximumConfirmedActivations;
        if (excess > 0)
        {
            foreach (var oldest in activations
                         .OrderBy(pair => pair.Value.Sequence)
                         .Take(excess)
                         .Select(pair => pair.Key).ToArray())
            {
                activations.TryRemove(oldest, out _);
            }
        }
    }

    /// <summary>
    /// Keeps a quiet-hours banner until its window ends instead of dropping it. The queue is
    /// bounded and each entry expires, so a long offline spell cannot flood the user later.
    /// </summary>
    private void Defer(DeferredBanner banner)
    {
        var duplicate = deferred.Any(item => item.Draft == banner.Draft && item.DeepLink == banner.DeepLink);
        if (!duplicate)
        {
            if (deferred.Count >= MaximumDeferred)
            {
                deferred.RemoveAt(0);
            }

            deferred.Add(banner);
        }

        retryTimer.Change(RetryInterval, Timeout.InfiniteTimeSpan);
    }

    /// <summary>Re-evaluates queued banners on the timer thread and posts the ones whose window has opened.</summary>
    private void RetryDeferred()
    {
        lock (gate)
        {
            if (disposed)
            {
                return;
            }

            try
            {
                var now = clock();
                foreach (var banner in deferred.ToArray())
                {
                    if (now - banner.QueuedAt > DeferredLifetime)
                    {
                        deferred.Remove(banner);
                        continue;
                    }

                    var currentSettings = settings();
                    var decision = Evaluate(banner.Draft, banner.DeepLink, banner.Confirmed, now, currentSettings);
                    if (decision.Status == ActivationStatus.Deferred)
                    {
                        continue;
                    }

                    deferred.Remove(banner);
                    Post(banner.Draft, decision, currentSettings);
                }
            }
            catch (Exception exception)
            {
                StartupLog.Write("notification-retry", exception);
                // A failing policy call must not crash the process from a timer callback.
                deferred.Clear();
            }

            if (deferred.Count > 0)
            {
                retryTimer.Change(RetryInterval, Timeout.InfiniteTimeSpan);
            }
        }
    }

    private void OnNotificationInvoked(AppNotificationManager sender, AppNotificationActivatedEventArgs args)
    {
        var arguments = args.Arguments;
        if (arguments is null)
        {
            return;
        }

        _ = arguments.TryGetValue(ArgumentKey, out var tagValue);
        var tag = tagValue?.ToString();
        ActivationRequest? inMemory = null;
        if (tag is not null && confirmedActivations.TryRemove(tag, out var heldActivation))
        {
            // No Post may have pruned for a long while in an idle process; an activation
            // clicked past its horizon falls back to the payload arguments like a cold start.
            if (clock() - heldActivation.QueuedAt <= ConfirmedActivationLifetime)
            {
                inMemory = heldActivation.Request;
            }
        }
        _ = arguments.TryGetValue(KindKey, out var kindValue);
        _ = arguments.TryGetValue(DestinationKey, out var destinationValue);
        _ = arguments.TryGetValue(ActionKey, out var actionValue);
        _ = arguments.TryGetValue(VehicleKey, out var vehicleValue);
        var kind = ParseKind(kindValue?.ToString()) ?? inMemory?.Kind;
        var resolved = NotificationActivationRouter.Resolve(
            NotificationActivationRouter.ParseAction(actionValue?.ToString()),
            kind,
            vehicleValue?.ToString(),
            destinationValue?.ToString(),
            inMemory,
            DateTimeOffset.UtcNow);
        if (resolved is { } request)
        {
            ActivationRequested?.Invoke(request);
        }
    }

    private static NotificationKind? ParseKind(string? value) =>
        Enum.TryParse<NotificationKind>(value, ignoreCase: false, out var kind)
        && Enum.IsDefined(kind) ? kind : null;

    private static string? ValidDestination(string? value) =>
        value is not null
        && ViewNavigation.TryParseDeepLink(value, out _, out _)
            ? value
            : null;

    private static string DestinationFor(NotificationKind kind) => kind switch
    {
        NotificationKind.PlannerWindowStart or NotificationKind.ChargingStarted
            or NotificationKind.ChargingComplete or NotificationKind.ChargingProblem
            or NotificationKind.SlowCharging or NotificationKind.PriceAlert
            or NotificationKind.ChargerConnection or NotificationKind.PlannerPricesPublished => "hisingen://plan",
        NotificationKind.SoftwareUpdate or NotificationKind.VehicleWarning
            or NotificationKind.OpeningsLeftOpen or NotificationKind.RainWithWindows
            or NotificationKind.EveningUnlocked or NotificationKind.ServiceDue => "hisingen://car",
        _ => "hisingen://now"
    };

    private static string PrimaryActionLabel(NotificationKind kind) => kind switch
    {
        NotificationKind.PlannerWindowStart or NotificationKind.ChargingStarted
            or NotificationKind.ChargingComplete or NotificationKind.ChargingProblem
            or NotificationKind.SlowCharging or NotificationKind.PriceAlert
            or NotificationKind.ChargerConnection or NotificationKind.PlannerPricesPublished =>
                Localized("Notification.Action.OpenPlan", "Open plan"),
        NotificationKind.SoftwareUpdate or NotificationKind.VehicleWarning
            or NotificationKind.OpeningsLeftOpen or NotificationKind.RainWithWindows
            or NotificationKind.EveningUnlocked or NotificationKind.ServiceDue =>
                Localized("Notification.Action.OpenCar", "Open car"),
        _ => Localized("Notification.Action.OpenNow", "Open Now")
    };

    private static string Localized(string key, string fallback) =>
        AppStrings.Get(key, fallback);

    private static NotificationPublishPolicy CreateDefaultPolicy()
    {
        var claims = NotificationClaimStore.TryCreate();
        if (claims is null)
        {
            StartupLog.Write("notification-claims",
                new InvalidOperationException("The durable claim store is unavailable; using process memory."));
        }

        return new NotificationPublishPolicy(claims);
    }

    private static bool DefaultVehicleMute(string vin) =>
        (Application.Current as Hisingen.App.App)?.IsNotificationMuted(vin) == true;

    private static nint DefaultWindowHandle() =>
        (Application.Current as Hisingen.App.App)?.NotificationWindowHandle ?? nint.Zero;

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed)
            {
                return;
            }

            disposed = true;
            if (listening)
            {
                AppNotificationManager.Default.NotificationInvoked -= OnNotificationInvoked;
                listening = false;
            }

            deferred.Clear();
            offlineEpisodes.Clear();
            warningVehicleReferences.Clear();
            warningBadgeVisible = false;
            warningBadge.Apply(windowHandle(), false, 0);
        }

        retryTimer.Dispose();
        confirmedActivations.Clear();
    }
}
