using Hisingen.Domain;
using Hisingen.Persistence.Notifications;
using Hisingen.Persistence.Refresh;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

/// <summary>
/// Toggle-to-producer matrix. Every switch the Settings section renders must map to one
/// NotificationKind that has a deterministic producer, and disabling that switch must make the
/// publish gate suppress the same draft. No native notification manager is involved.
/// </summary>
[TestClass]
public sealed class NotificationProducerMatrixTests
{
    private const string Vin = "YV1TESTVIN0001234";
    private static readonly DateTimeOffset At = new(2026, 11, 29, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Afternoon = new(2026, 11, 29, 15, 0, 0, TimeSpan.Zero);

    [TestMethod]
    public void CatalogCoversEveryNotificationKindExactlyOnce()
    {
        var kinds = Enum.GetValues<NotificationKind>().OrderBy(kind => kind).ToArray();
        var catalog = NotificationToggleCatalog.All
            .Select(toggle => toggle.Kind)
            .OrderBy(kind => kind)
            .ToArray();

        CollectionAssert.AreEqual(kinds, catalog);
        Assert.AreEqual(
            catalog.Length,
            NotificationToggleCatalog.All.Select(toggle => toggle.PreferenceKey).Distinct().Count());
        Assert.AreEqual(
            catalog.Length,
            NotificationToggleCatalog.All.Select(toggle => toggle.PreferenceKey).Count());
    }

    [TestMethod]
    public void EveryVisibleToggleHasAProducer()
    {
        foreach (var toggle in NotificationToggleCatalog.All)
        {
            var draft = Produce(toggle.Kind);

            Assert.IsNotNull(draft, $"{toggle.Kind} has no producer.");
            Assert.AreEqual(toggle.Kind, draft.Value.Kind);
            Assert.AreEqual(Vin, draft.Value.VehicleId);
        }
    }

    [TestMethod]
    public void EveryVisibleToggleSuppressesItsOwnKind()
    {
        foreach (var toggle in NotificationToggleCatalog.All)
        {
            var policy = new NotificationPolicy();
            DisableEveryFamily(policy);
            Set(policy, toggle.Kind, true);
            var draft = Produce(toggle.Kind);
            Assert.IsNotNull(draft, $"{toggle.Kind} has no producer.");
            var intent = new PublishIntent(draft.Value, string.Empty, Confirmed: false);

            var allowed = new NotificationPublishPolicy().Evaluate(intent, policy, At);
            Assert.AreEqual(ActivationStatus.Allowed, allowed.Status, toggle.Kind.ToString());

            Set(policy, toggle.Kind, false);
            var suppressed = new NotificationPublishPolicy().Evaluate(intent, policy, At);
            Assert.AreEqual(ActivationStatus.Suppressed, suppressed.Status, toggle.Kind.ToString());
        }
    }

    [TestMethod]
    public void LowBatteryThresholdChangesTheCrossing()
    {
        var previous = Snapshot(battery: 45, power: 0);
        var current = Snapshot(battery: 25, power: 0);

        Assert.AreEqual(0, Evaluate(previous, current, new VehicleNotificationContext
        {
            LowBatteryThreshold = 20
        }).Count);
        Assert.AreEqual(1, Evaluate(previous, current, new VehicleNotificationContext
        {
            LowBatteryThreshold = 30
        }).Count(draft => draft.Kind == NotificationKind.LowBattery));
    }

    [TestMethod]
    public void PluginThresholdChangesTheReminder()
    {
        var previous = Snapshot(battery: 60, power: 0, extra: ("pluggedIn", 0));
        var current = Snapshot(battery: 45, power: 0, extra: ("pluggedIn", 0));
        var below = new VehicleNotificationContext { PluginThreshold = 40 };
        var above = new VehicleNotificationContext { PluginThreshold = 50 };

        Assert.AreEqual(0, Evaluate(previous, current, below)
            .Count(draft => draft.Kind == NotificationKind.PluginReminder));
        Assert.AreEqual(1, Evaluate(previous, current, above)
            .Count(draft => draft.Kind == NotificationKind.PluginReminder));
    }

    [TestMethod]
    public void OpeningDelayChangesTheAlert()
    {
        var snapshot = Snapshot(battery: 50, power: 0, extra: ("frontLeftWindow", 1));

        Assert.AreEqual(0, Evaluate(snapshot, snapshot, new VehicleNotificationContext
        {
            OpeningsDelayMinutes = 15,
            OpeningsOpenFor = TimeSpan.FromMinutes(10)
        }).Count(draft => draft.Kind == NotificationKind.OpeningsLeftOpen));
        Assert.AreEqual(1, Evaluate(snapshot, snapshot, new VehicleNotificationContext
        {
            OpeningsDelayMinutes = 10,
            OpeningsOpenFor = TimeSpan.FromMinutes(10)
        }).Count(draft => draft.Kind == NotificationKind.OpeningsLeftOpen));
    }

    [TestMethod]
    public void EveningStartHourChangesTheAlert()
    {
        var previous = Snapshot(battery: 50, power: 0, extra: ("isLocked", 1));
        var current = Snapshot(battery: 50, power: 0, extra: ("isLocked", 0));
        var before = new VehicleNotificationContext
        {
            EveningStartHour = 21,
            LocalHour = 19,
            PreviousLocalHour = 17
        };
        var after = before with { EveningStartHour = 19 };

        Assert.AreEqual(0, Evaluate(previous, current, before)
            .Count(draft => draft.Kind == NotificationKind.EveningUnlocked));
        Assert.AreEqual(1, Evaluate(previous, current, after)
            .Count(draft => draft.Kind == NotificationKind.EveningUnlocked));
    }

    [TestMethod]
    public void OpeningsAndSlowChargingDoNotRepeatWithinOneEpisode()
    {
        var opening = Snapshot(50, 0, extra: ("frontLeftWindow", 1));
        Assert.AreEqual(0, Evaluate(opening, opening, new VehicleNotificationContext
        {
            OpeningsDelayMinutes = 15,
            OpeningsOpenFor = TimeSpan.FromMinutes(30),
            OpeningsNotified = true
        }).Count(draft => draft.Kind == NotificationKind.OpeningsLeftOpen));

        var slow = Snapshot(50, 1_500, state: DomainChargingState.Charging);
        Assert.AreEqual(0, Evaluate(slow, slow, new VehicleNotificationContext
        {
            SlowChargingFor = TimeSpan.FromMinutes(30),
            SlowChargingNotified = true
        }).Count(draft => draft.Kind == NotificationKind.SlowCharging));
    }

    [TestMethod]
    public void PlannerLeadAndPriceThresholdChangeTheirOutput()
    {
        Assert.IsNull(PlannerNotificationRules.WindowStartingSoon(
            At.AddMinutes(15), 10, At, Vin, "12:15"));
        Assert.IsNotNull(PlannerNotificationRules.WindowStartingSoon(
            At.AddMinutes(15), 15, At, Vin, "12:15"));

        Assert.IsNull(PlannerNotificationRules.PriceAboveThreshold(
            2.5, 3, "SEK", TimeSpan.FromMinutes(60), null, null, At, Vin));
        Assert.IsNotNull(PlannerNotificationRules.PriceAboveThreshold(
            2.5, 2, "SEK", TimeSpan.FromMinutes(60), null, null, At, Vin));
        Assert.IsNull(PlannerNotificationRules.PriceAboveThreshold(
            2.5, 2, "SEK", TimeSpan.FromMinutes(60), At.AddMinutes(-30), null, At, Vin));
        Assert.IsNotNull(PlannerNotificationRules.PriceAboveThreshold(
            2.5, 2, "SEK", TimeSpan.FromMinutes(15), At.AddMinutes(-30), null, At, Vin));
    }

    [TestMethod]
    public void TomorrowPricesFireOncePerLocalDayAndNeedTheMasterSwitch()
    {
        var input = new PlannerNotificationRules.TomorrowPricesInput(
            [
                new PlannerPriceSlot(
                    new DateTimeOffset(2026, 11, 30, 4, 0, 0, TimeSpan.Zero),
                    new DateTimeOffset(2026, 11, 30, 5, 0, 0, TimeSpan.Zero), 0.20),
                new PlannerPriceSlot(
                    new DateTimeOffset(2026, 11, 30, 2, 0, 0, TimeSpan.Zero),
                    new DateTimeOffset(2026, 11, 30, 3, 0, 0, TimeSpan.Zero), 0.40)
            ],
            new DateOnly(2026, 11, 30),
            TimeZoneInfo.Utc,
            "SEK",
            Afternoon);

        var first = PlannerNotificationRules.TomorrowPricesPublished(
            input, masterEnabled: true, enabled: true, lastAttemptDay: null, Vin);
        Assert.IsNotNull(first);
        Assert.AreEqual(NotificationKind.PlannerPricesPublished, first.Value.Kind);
        StringAssert.Contains(first.Value.Body, "04:00");
        StringAssert.Contains(first.Value.Body, "SEK/kWh");

        Assert.IsNull(PlannerNotificationRules.TomorrowPricesPublished(
            input, masterEnabled: true, enabled: true,
            lastAttemptDay: new DateOnly(2026, 11, 29), Vin));
        Assert.IsNull(PlannerNotificationRules.TomorrowPricesPublished(
            input, masterEnabled: false, enabled: true, lastAttemptDay: null, Vin));
        Assert.IsNull(PlannerNotificationRules.TomorrowPricesPublished(
            input, masterEnabled: true, enabled: false, lastAttemptDay: null, Vin));
        Assert.IsNull(PlannerNotificationRules.TomorrowPricesPublished(
            input with { Now = Afternoon.AddHours(-2) },
            masterEnabled: true, enabled: true, lastAttemptDay: null, Vin));

        Assert.IsNotNull(PlannerNotificationRules.TomorrowPricesPublished(
            input with { Now = Afternoon.AddDays(1) },
            masterEnabled: true, enabled: true,
            lastAttemptDay: new DateOnly(2026, 11, 29), Vin));
    }

    [TestMethod]
    public void ThresholdCatalogNamesEveryConfigurableProducer()
    {
        var expected = new[]
        {
            NotificationKind.LowBattery,
            NotificationKind.PluginReminder,
            NotificationKind.OpeningsLeftOpen,
            NotificationKind.EveningUnlocked,
            NotificationKind.DailySummary,
            NotificationKind.PlannerWindowStart,
            NotificationKind.PriceAlert
        };

        CollectionAssert.AreEquivalent(
            expected,
            NotificationThresholdCatalog.All.Select(threshold => threshold.Kind).Distinct().ToArray());
        Assert.IsFalse(NotificationThresholdCatalog.All
            .Any(threshold => string.IsNullOrWhiteSpace(threshold.PreferenceKey)));
    }

    [TestMethod]
    public void ServiceDueDistanceUsesTheSavedDistanceUnit()
    {
        var drafts = Evaluate(
            Snapshot(50, 0),
            Snapshot(50, 0),
            new VehicleNotificationContext
            {
                Service = new Service(DaysToService: 20, DistanceToServiceKm: 1609),
                DistanceUnit = DistanceUnit.Miles,
                PrivateDetails = false
            });

        var service = drafts.Single(draft => draft.Kind == NotificationKind.ServiceDue);
        StringAssert.Contains(service.Body, "1000 mi");
    }

    private static IReadOnlyList<NotificationDraft> Evaluate(
        ReadingSnapshot previous,
        ReadingSnapshot current,
        VehicleNotificationContext context) =>
        VehicleNotificationRules.Evaluate(previous, current, Vin, context);

    private static NotificationDraft? Produce(NotificationKind kind) => kind switch
    {
        NotificationKind.ChargingStarted => Pick(
            Evaluate(Snapshot(40, 0), Snapshot(41, 7_000), new VehicleNotificationContext()),
            kind),
        NotificationKind.ChargingComplete => Pick(
            Evaluate(Snapshot(79, 7_000, target: 80), Snapshot(80, 0, target: 80),
                new VehicleNotificationContext()),
            kind),
        NotificationKind.ChargingProblem => Pick(
            Evaluate(
                Snapshot(40, 7_000, state: DomainChargingState.Charging),
                Snapshot(40, 0, state: DomainChargingState.Fault),
                new VehicleNotificationContext()),
            kind),
        NotificationKind.LowBattery => Pick(
            Evaluate(Snapshot(21, 0), Snapshot(19, 0), new VehicleNotificationContext()),
            kind),
        NotificationKind.PluginReminder => Pick(
            Evaluate(
                Snapshot(50, 0, extra: ("pluggedIn", 0)),
                Snapshot(30, 0, extra: ("pluggedIn", 0)),
                new VehicleNotificationContext { PluginThreshold = 40 }),
            kind),
        NotificationKind.SoftwareUpdate => Pick(
            Evaluate(
                Snapshot(50, 0), Snapshot(50, 0),
                new VehicleNotificationContext
                {
                    PreviousSoftwareState = "Downloaded",
                    SoftwareState = "Downloading",
                    SoftwareVersion = "3.2.1"
                }),
            kind),
        NotificationKind.VehicleWarning => Pick(
            Evaluate(
                Snapshot(50, 0, extra: ("alarmTriggered", 0)),
                Snapshot(50, 0, extra: ("alarmTriggered", 1)),
                new VehicleNotificationContext()),
            kind),
        NotificationKind.OpeningsLeftOpen => Pick(
            Evaluate(
                Snapshot(50, 0, extra: ("frontLeftWindow", 1)),
                Snapshot(50, 0, extra: ("frontLeftWindow", 1)),
                new VehicleNotificationContext
                {
                    OpeningsDelayMinutes = 15,
                    OpeningsOpenFor = TimeSpan.FromMinutes(20)
                }),
            kind),
        NotificationKind.ServiceDue => Pick(
            Evaluate(
                Snapshot(50, 0), Snapshot(50, 0),
                new VehicleNotificationContext
                {
                    Service = new Service(DaysToService: 20),
                    ServiceWasDue = false
                }),
            kind),
        NotificationKind.StaleTelemetry => VehicleNotificationRules.StaleTelemetry(Vin),
        NotificationKind.SlowCharging => Pick(
            Evaluate(
                Snapshot(50, 1_500, state: DomainChargingState.Charging),
                Snapshot(50, 1_500, state: DomainChargingState.Charging),
                new VehicleNotificationContext
                {
                    SlowChargingFor = TimeSpan.FromMinutes(16)
                }),
            kind),
        NotificationKind.RainWithWindows => Pick(
            Evaluate(
                Snapshot(50, 0, extra: ("frontLeftWindow", 1)),
                Snapshot(50, 0, extra: ("frontLeftWindow", 1)),
                new VehicleNotificationContext
                {
                    WeatherCode = 61,
                    PreviousWeatherCode = 0
                }),
            kind),
        NotificationKind.EveningUnlocked => Pick(
            Evaluate(
                Snapshot(50, 0, extra: ("isLocked", 1)),
                Snapshot(50, 0, extra: ("isLocked", 0)),
                new VehicleNotificationContext
                {
                    EveningStartHour = 21,
                    LocalHour = 22,
                    PreviousLocalHour = 20
                }),
            kind),
        NotificationKind.ChargerConnection => Pick(
            Evaluate(
                Snapshot(50, 0, extra: ("pluggedIn", 0)),
                Snapshot(50, 0, extra: ("pluggedIn", 1)),
                new VehicleNotificationContext()),
            kind),
        NotificationKind.ClimateChange => Pick(
            Evaluate(
                Snapshot(50, 0, extra: ("climateActive", 0)),
                Snapshot(50, 0, extra: ("climateActive", 1)),
                new VehicleNotificationContext()),
            kind),
        NotificationKind.DailySummary => DailySummaryNotice.Evaluate(
            new DailySummaryInputs(Vin, "Volvo EX30", "62% battery", 62, "310 km", "Not charging",
                null, false, false),
            masterEnabled: true,
            dailySummaryEnabled: true,
            dueHour: 8,
            now: At,
            TimeZoneInfo.Utc,
            lastAttemptDay: null),
        NotificationKind.PlannerWindowStart => PlannerNotificationRules.WindowStartingSoon(
            At.AddMinutes(15), 15, At, Vin, "12:15"),
        NotificationKind.PlannerPricesPublished => PlannerNotificationRules.TomorrowPricesPublished(
            new PlannerNotificationRules.TomorrowPricesInput(
                [
                    new PlannerPriceSlot(
                        new DateTimeOffset(2026, 11, 30, 4, 0, 0, TimeSpan.Zero),
                        new DateTimeOffset(2026, 11, 30, 5, 0, 0, TimeSpan.Zero), 0.20)
                ],
                new DateOnly(2026, 11, 30),
                TimeZoneInfo.Utc,
                "SEK",
                Afternoon),
            masterEnabled: true,
            enabled: true,
            lastAttemptDay: null,
            Vin),
        NotificationKind.PriceAlert => PlannerNotificationRules.PriceAboveThreshold(
            2.5, 2, "SEK", TimeSpan.FromMinutes(60), null, null, At, Vin),
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null)
    };

    private static NotificationDraft? Pick(
        IReadOnlyList<NotificationDraft> drafts, NotificationKind kind)
    {
        foreach (var draft in drafts)
        {
            if (draft.Kind == kind)
            {
                return draft;
            }
        }

        return null;
    }

    private static ReadingSnapshot Snapshot(
        double? battery,
        double? power,
        double? target = null,
        DomainChargingState? state = null,
        params (string Key, double? Value)[] extra)
    {
        var values = new Dictionary<string, double?>(StringComparer.Ordinal);
        var missing = new List<string>();
        Add(values, missing, VehicleNotificationRules.BatteryKey, battery);
        Add(values, missing, VehicleNotificationRules.ChargingPowerKey, power);
        Add(values, missing, VehicleNotificationRules.TargetSocKey, target);
        Add(values, missing, VehicleReadouts.ChargingStateKey,
            state is { } value ? (int)value : null);
        foreach (var (key, item) in extra)
        {
            Add(values, missing, key, item);
        }

        return new ReadingSnapshot(At, values, missing);
    }

    private static void Add(
        Dictionary<string, double?> values, List<string> missing, string key, double? value)
    {
        values[key] = value;
        if (value is null)
        {
            missing.Add(key);
        }
    }

    private static void DisableEveryFamily(NotificationPolicy policy)
    {
        policy.PlannerWindowStart = false;
        policy.ChargingStarted = false;
        policy.ChargingComplete = false;
        policy.ChargingProblem = false;
        policy.LowBattery = false;
        policy.PluginReminder = false;
        policy.SoftwareUpdate = false;
        policy.VehicleWarning = false;
        policy.OpeningsLeftOpen = false;
        policy.ServiceDue = false;
        policy.StaleTelemetry = false;
        policy.SlowCharging = false;
        policy.RainWithWindowsOpen = false;
        policy.EveningUnlocked = false;
        policy.ChargerConnection = false;
        policy.ClimateChanges = false;
        policy.DailySummary = false;
        policy.UsageConvenience = false;
        policy.PriceThreshold = false;
        policy.PlannerPricesPublished = false;
    }

    private static void Set(NotificationPolicy policy, NotificationKind kind, bool enabled)
    {
        switch (kind)
        {
            case NotificationKind.PlannerWindowStart: policy.PlannerWindowStart = enabled; break;
            case NotificationKind.ChargingStarted: policy.ChargingStarted = enabled; break;
            case NotificationKind.ChargingComplete: policy.ChargingComplete = enabled; break;
            case NotificationKind.ChargingProblem: policy.ChargingProblem = enabled; break;
            case NotificationKind.LowBattery: policy.LowBattery = enabled; break;
            case NotificationKind.PluginReminder: policy.PluginReminder = enabled; break;
            case NotificationKind.SoftwareUpdate: policy.SoftwareUpdate = enabled; break;
            case NotificationKind.VehicleWarning: policy.VehicleWarning = enabled; break;
            case NotificationKind.OpeningsLeftOpen: policy.OpeningsLeftOpen = enabled; break;
            case NotificationKind.ServiceDue: policy.ServiceDue = enabled; break;
            case NotificationKind.StaleTelemetry: policy.StaleTelemetry = enabled; break;
            case NotificationKind.SlowCharging: policy.SlowCharging = enabled; break;
            case NotificationKind.RainWithWindows: policy.RainWithWindowsOpen = enabled; break;
            case NotificationKind.EveningUnlocked: policy.EveningUnlocked = enabled; break;
            case NotificationKind.ChargerConnection: policy.ChargerConnection = enabled; break;
            case NotificationKind.ClimateChange: policy.ClimateChanges = enabled; break;
            case NotificationKind.DailySummary: policy.DailySummary = enabled; break;
            case NotificationKind.PlannerPricesPublished: policy.PlannerPricesPublished = enabled; break;
            case NotificationKind.PriceAlert: policy.PriceThreshold = enabled; break;
            default: throw new ArgumentOutOfRangeException(nameof(kind), kind, null);
        }
    }
}
