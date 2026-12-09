using Hisingen.Persistence.Notifications;
using Microsoft.Data.Sqlite;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

// Notification parity coverage: opaque car references, persistent daily claims, muted cars,
// private-detail replacement, quick-action activation after a restart, the warning badge gate,
// and the daily summary latch.
[TestClass]
public sealed class NotificationParityTests
{
    private const string Vin = "YV1TESTVIN0001234";
    private static readonly DateTimeOffset Noon = new(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);

    [TestMethod]
    public void OpaqueReferenceIsStableCaseInsensitiveAndCarriesNoVin()
    {
        var reference = NotificationVehicleReference.ForVin(Vin);

        Assert.AreEqual(reference, NotificationVehicleReference.ForVin("  yv1testvin0001234  "));
        Assert.IsTrue(reference.StartsWith("car-", StringComparison.Ordinal));
        Assert.IsFalse(reference.Contains(Vin, StringComparison.OrdinalIgnoreCase));
        Assert.IsTrue(NotificationVehicleReference.Matches(reference, Vin));
        Assert.IsFalse(NotificationVehicleReference.Matches(reference, "YV1OTHER000000000"));
        Assert.AreEqual(string.Empty, NotificationVehicleReference.ForVin(" "));
    }

    [TestMethod]
    public void MuteSuppressesTheBannerWithoutSpendingTheDailyClaim()
    {
        var policy = new NotificationPolicy
        {
            VehicleMuteProbe = vin => string.Equals(vin, Vin, StringComparison.OrdinalIgnoreCase)
        };
        var publish = new NotificationPublishPolicy();
        var draft = new NotificationDraft(NotificationKind.LowBattery, "Battery at 20%", "Battery is low.", false, Vin);
        var intent = new PublishIntent(draft, string.Empty, Confirmed: false);

        var muted = publish.Evaluate(intent, policy, Noon);
        Assert.AreEqual(ActivationStatus.Suppressed, muted.Status);
        Assert.IsFalse(muted.ShouldPost);
        Assert.IsNull(muted.Activation);

        policy.VehicleMuteProbe = _ => false;
        Assert.AreEqual(ActivationStatus.Allowed, publish.Evaluate(intent, policy, Noon).Status);
        Assert.AreEqual(ActivationStatus.Suppressed, publish.Evaluate(intent, policy, Noon).Status);
    }

    [TestMethod]
    public void PrivateDetailsReplaceTheWholeBodyInsteadOfMaskingParts()
    {
        var draft = new NotificationDraft(
            NotificationKind.ChargingStarted,
            "Charging started",
            "Car " + Vin + " at 57.7089, 11.9746. Address: 12 Vasagatan Street. Token eyJhbGciOiJIUzI1NiJ9abcdefghij.",
            false,
            Vin);

        var decision = new NotificationPublishPolicy().Evaluate(
            new PublishIntent(draft, string.Empty, false), new NotificationPolicy(), Noon);

        Assert.AreEqual(ActivationStatus.Allowed, decision.Status);
        Assert.AreEqual(new NotificationPolicy().PrivateDetailsBody, decision.Body);
        Assert.IsFalse(decision.Body.Contains(Vin, StringComparison.Ordinal));
        Assert.IsFalse(decision.Body.Contains("57.7089", StringComparison.Ordinal));
        Assert.IsFalse(decision.Body.Contains("Vasagatan", StringComparison.Ordinal));
        Assert.IsFalse(decision.Body.Contains("eyJhbGciOiJIUzI1NiJ9abcdefghij", StringComparison.Ordinal));
    }

    [TestMethod]
    public void DurableClaimsSurviveAReopenAndStoreOnlyTheOpaqueReference()
    {
        var path = Path.Combine(
            Path.GetTempPath(), "hisingen-notification-claims-" + Guid.NewGuid().ToString("N") + ".sqlite3");
        try
        {
            var draft = new NotificationDraft(
                NotificationKind.DailySummary, "Daily summary", "Summary.", false, Vin);
            var intent = new PublishIntent(draft, string.Empty, Confirmed: false);
            var enabled = new NotificationPolicy { DailySummary = true };
            var before = new NotificationPublishPolicy(new NotificationClaimStore(path));

            Assert.AreEqual(ActivationStatus.Allowed, before.Evaluate(intent, enabled, Noon).Status);

            var reopened = new NotificationPublishPolicy(new NotificationClaimStore(path));
            Assert.AreEqual(
                ActivationStatus.Suppressed,
                reopened.Evaluate(intent, enabled, Noon).Status);

            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = path,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false
            }.ToString());
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT claim_key FROM notification_claims";
            var key = (string?)command.ExecuteScalar() ?? string.Empty;
            Assert.IsFalse(key.Contains(Vin, StringComparison.OrdinalIgnoreCase));
            Assert.IsFalse(key.Contains("YV1TESTVIN", StringComparison.OrdinalIgnoreCase));
            StringAssert.Contains(key, NotificationVehicleReference.ForVin(Vin));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Delete(path);
            Delete(path + "-wal");
            Delete(path + "-shm");
        }
    }

    [TestMethod]
    public void QuickOpenAfterRestartRebuildsTheCarReferenceWithoutAVin()
    {
        var reference = NotificationVehicleReference.ForVin(Vin);

        var request = NotificationActivationRouter.Resolve(
            NotificationQuickAction.Open,
            NotificationKind.ChargingComplete,
            reference,
            "hisingen://plan",
            inMemory: null,
            Noon);

        Assert.IsNotNull(request);
        Assert.IsTrue(request.Value.Confirmed);
        Assert.AreEqual(NotificationKind.ChargingComplete, request.Value.Kind);
        Assert.AreEqual(string.Empty, request.Value.VehicleId);
        Assert.AreEqual(reference, request.Value.VehicleReference);
        Assert.AreEqual("hisingen://plan", request.Value.DeepLink);
    }

    [TestMethod]
    public void DismissNeverOpensAndABodyTapNeverPromotesTheDestinationArgument()
    {
        var reference = NotificationVehicleReference.ForVin(Vin);

        Assert.IsNull(NotificationActivationRouter.Resolve(
            NotificationQuickAction.Dismiss, NotificationKind.VehicleWarning,
            reference, "hisingen://car", inMemory: null, Noon));

        var hint = NotificationActivationRouter.Resolve(
            NotificationQuickAction.Body, NotificationKind.VehicleWarning,
            reference, "hisingen://car", inMemory: null, Noon);
        Assert.IsNotNull(hint);
        Assert.IsFalse(hint.Value.Confirmed);
        Assert.AreEqual(string.Empty, hint.Value.DeepLink);
        Assert.AreEqual(reference, hint.Value.VehicleReference);

        var held = new ActivationRequest(
            NotificationKind.VehicleWarning, Vin, "hisingen://car", Noon, Confirmed: true);
        var confirmed = NotificationActivationRouter.Resolve(
            NotificationQuickAction.Body, null, reference, null, held, Noon);
        Assert.IsNotNull(confirmed);
        Assert.IsTrue(confirmed.Value.Confirmed);
        Assert.AreEqual("hisingen://car", confirmed.Value.DeepLink);
    }

    [TestMethod]
    public void DailySummaryWaitsForItsHourAndOneAttemptPerDay()
    {
        var inputs = new DailySummaryInputs(
            Vin, "Volvo EX30", "62% battery", 62, "310 km", "Not charging", null, false, false);

        Assert.IsNull(DailySummaryNotice.Evaluate(
            inputs, true, true, 8, At(7, 59), TimeZoneInfo.Utc, lastAttemptDay: null));

        var due = DailySummaryNotice.Evaluate(
            inputs, true, true, 8, At(8, 0), TimeZoneInfo.Utc, lastAttemptDay: null);
        Assert.IsNotNull(due);
        Assert.AreEqual(NotificationKind.DailySummary, due.Value.Kind);
        Assert.IsFalse(due.Value.Body.Contains(Vin, StringComparison.Ordinal));
        StringAssert.Contains(due.Value.Body, "Volvo EX30");

        Assert.IsNull(DailySummaryNotice.Evaluate(
            inputs, true, true, 8, At(10, 0), TimeZoneInfo.Utc, new DateOnly(2026, 12, 9)));

        Assert.IsNotNull(DailySummaryNotice.Evaluate(
            inputs, true, true, 8, At(8, 0).AddDays(1), TimeZoneInfo.Utc, new DateOnly(2026, 12, 9)));
    }

    [TestMethod]
    public void DailySummaryRespectsTheOffSwitchesAndMute()
    {
        var inputs = new DailySummaryInputs(
            Vin, "Volvo EX30", "62% battery", 62, "310 km", "Not charging", null, false, false);

        Assert.IsNull(DailySummaryNotice.Evaluate(
            inputs, masterEnabled: false, dailySummaryEnabled: true, 8, Noon, TimeZoneInfo.Utc, null));
        Assert.IsNull(DailySummaryNotice.Evaluate(
            inputs, masterEnabled: true, dailySummaryEnabled: false, 8, Noon, TimeZoneInfo.Utc, null));

        var summary = DailySummaryNotice.Evaluate(
            inputs, masterEnabled: true, dailySummaryEnabled: true, 8, Noon, TimeZoneInfo.Utc, null);
        Assert.IsNotNull(summary);
        var mutedPolicy = new NotificationPolicy { VehicleMuteProbe = vin => vin == Vin };
        var decision = new NotificationPublishPolicy().Evaluate(
            new PublishIntent(summary.Value, string.Empty, Confirmed: false), mutedPolicy, Noon);
        Assert.AreEqual(ActivationStatus.Suppressed, decision.Status);
    }

    [TestMethod]
    public void SummaryLabelCannotCarryTheVin()
    {
        var inputs = new DailySummaryInputs(
            Vin, "Volvo " + Vin, null, 42, null, null, null, false, false);

        var summary = DailySummaryNotice.Evaluate(
            inputs, true, true, 8, Noon, TimeZoneInfo.Utc, lastAttemptDay: null);

        Assert.IsNotNull(summary);
        Assert.IsFalse(summary.Value.Body.Contains(Vin, StringComparison.Ordinal));
        StringAssert.Contains(summary.Value.Body, "Volvo");
    }

    [TestMethod]
    public void WarningBadgeGateNeedsTheSwitchAWarningAndAnEnabledFamily()
    {
        var policy = new NotificationPolicy { ShowWarningBadge = true };
        Assert.IsTrue(NotificationWarningBadgeGate.ShouldShow(1, policy));
        Assert.IsFalse(NotificationWarningBadgeGate.ShouldShow(0, policy));

        policy.ShowWarningBadge = false;
        Assert.IsFalse(NotificationWarningBadgeGate.ShouldShow(1, policy));

        policy.ShowWarningBadge = true;
        DisableEveryFamily(policy);
        Assert.IsFalse(NotificationWarningBadgeGate.ShouldShow(1, policy));
    }

    [TestMethod]
    public void PermissionTextReportsRegistrationFailure()
    {
        Assert.IsTrue(NotificationPermissionText.AllowsBanners(NotificationPermissionState.Enabled));
        Assert.IsFalse(NotificationPermissionText.AllowsBanners(NotificationPermissionState.RegistrationFailed));
        StringAssert.Contains(
            NotificationPermissionText.Describe(NotificationPermissionState.RegistrationFailed),
            "register");
    }

    private static DateTimeOffset At(int hour, int minute) =>
        new(2026, 12, 9, hour, minute, 0, TimeSpan.Zero);

    private static void Delete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
            // A best-effort test cleanup; the temp folder is disposable.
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
    }
}
