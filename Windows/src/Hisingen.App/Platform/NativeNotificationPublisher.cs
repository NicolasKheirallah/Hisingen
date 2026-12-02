using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Threading;
using Hisingen.Domain;
using Hisingen.Persistence.Notifications;
using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;

namespace Hisingen.App.Platform;

/// <summary>
/// Thin Windows App SDK adapter for native banners. NotificationPublishPolicy makes every
/// decision; this class only renders an allowed decision into a payload and routes a confirmed
/// activation back to the app. The payload holds no VIN, coordinates or tokens. A validated,
/// allow-listed destination is serialized for cold-start taps; its opaque tag binds to the in-memory
/// activation when this process is still alive.
/// </summary>
internal sealed class NativeNotificationPublisher : IDisposable
{
    private const string Group = "hisingen.notices";
    private const string ArgumentKey = "hisingen.notice";
    private static readonly string KindKey =
        NotificationIdentifier("hisingen.notice.kind", "notification kind argument");
    private static readonly string DestinationKey =
        NotificationIdentifier("hisingen.notice.destination", "notification destination argument");

    private static readonly TimeSpan RetryInterval = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan DeferredLifetime = TimeSpan.FromHours(24);
    private const int MaximumDeferred = 20;

    private readonly Func<NotificationPolicy> settings;
    private readonly NotificationPublishPolicy policy;
    private readonly Func<DateTimeOffset> clock;
    private readonly ConcurrentDictionary<string, ActivationRequest> confirmedActivations = new(StringComparer.Ordinal);

    // Everything below the sequence counter is guarded by `gate`: publishes come from refresh
    // threads, while the retry timer and the SDK's activation callback run on their own threads.
    private readonly object gate = new();
    private readonly List<DeferredBanner> deferred = new();
    private readonly HashSet<string> offlineEpisodes = new(StringComparer.Ordinal);
    private readonly System.Threading.Timer retryTimer;
    private int sequence;
    private bool listening;
    private bool disposed;

    private static string NotificationIdentifier(string key, string fallback) => key;

    private sealed record DeferredBanner(NotificationDraft Draft, string DeepLink, bool Confirmed, DateTimeOffset QueuedAt);

    public NativeNotificationPublisher(
        Func<NotificationPolicy> settings,
        NotificationPublishPolicy? policy = null,
        Func<DateTimeOffset>? clock = null)
    {
        this.settings = settings ?? throw new ArgumentNullException(nameof(settings));
        this.policy = policy ?? new NotificationPublishPolicy();
        this.clock = clock ?? (static () => DateTimeOffset.Now);
        retryTimer = new System.Threading.Timer(
            static state => ((NativeNotificationPublisher)state!).RetryDeferred(),
            this,
            Timeout.Infinite,
            Timeout.Infinite);
    }

    /// <summary>Raised only for banners that carried an explicitly confirmed deep link.</summary>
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
            return true;
        }
        catch (Exception)
        {
            lock (gate)
            {
                AppNotificationManager.Default.NotificationInvoked -= OnNotificationInvoked;
                listening = false;
            }

            return false;
        }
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
    /// Starts a new offline episode for a vehicle. Call it after a refresh succeeds, so the next
    /// outage posts its banner once instead of being silenced by the previous one.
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
        NotificationPolicy currentSettings) =>
        policy.Evaluate(new PublishIntent(draft, deepLink, confirmed), currentSettings, now);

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

        var tag = "hisingen.notice." + decision.Kind + "."
            + Interlocked.Increment(ref sequence).ToString(CultureInfo.InvariantCulture);
        var activation = decision.Activation;
        if (activation is not null)
        {
            confirmedActivations[tag] = activation.Value;
        }

        var destination = ValidDestination(activation?.DeepLink)
            ?? DestinationFor(decision.Kind);
        var builder = new AppNotificationBuilder()
            .AddText(decision.Title)
            .AddText(decision.Body)
            .AddArgument(ArgumentKey, tag)
            .AddArgument(KindKey, decision.Kind.ToString())
            .AddArgument(DestinationKey, destination)
            .SetTag(tag)
            .SetGroup(Group);
        if (!currentSettings.Sounds || !NotificationPolicy.IsUrgent(decision.Kind))
        {
            builder.MuteAudio();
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
        catch (COMException)
        {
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
            catch (Exception)
            {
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
        var inMemory = tag is not null
            && confirmedActivations.TryRemove(tag, out var activation)
                ? activation
                : (ActivationRequest?)null;
        _ = arguments.TryGetValue(KindKey, out var kindValue);
        _ = arguments.TryGetValue(DestinationKey, out var destinationValue);
        var kind = ParseKind(kindValue?.ToString()) ?? inMemory?.Kind;
        var destination = ValidDestination(destinationValue?.ToString())
            ?? (inMemory is { Confirmed: true }
                ? ValidDestination(inMemory.Value.DeepLink)
                : null);
        if (destination is null)
        {
            ActivationRequested?.Invoke(new ActivationRequest(
                kind ?? NotificationKind.StaleTelemetry, string.Empty, string.Empty,
                DateTimeOffset.UtcNow, Confirmed: true));
            return;
        }

        ActivationRequested?.Invoke(inMemory is { } known
            ? known with { DeepLink = destination, Confirmed = true }
            : new ActivationRequest(
                kind ?? NotificationKind.StaleTelemetry, string.Empty, destination,
                DateTimeOffset.UtcNow, Confirmed: true));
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
            or NotificationKind.ChargerConnection => "hisingen://plan",
        NotificationKind.SoftwareUpdate or NotificationKind.VehicleWarning
            or NotificationKind.OpeningsLeftOpen or NotificationKind.RainWithWindows
            or NotificationKind.EveningUnlocked or NotificationKind.ServiceDue => "hisingen://car",
        _ => "hisingen://now"
    };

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
        }

        retryTimer.Dispose();
        confirmedActivations.Clear();
    }
}
