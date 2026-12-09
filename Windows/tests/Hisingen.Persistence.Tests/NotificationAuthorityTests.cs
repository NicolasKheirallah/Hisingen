using Hisingen.Persistence.Notifications;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class NotificationAuthorityTests
{
    private static readonly DateTimeOffset Now = new(2026, 7, 15, 12, 0, 0, TimeSpan.Zero);

    [TestMethod]
    public void DefaultsMatchTheSourceNotificationPreferences()
    {
        var policy = new NotificationPolicy();

        // Swift boolDefaultTrue: the event families, sounds and private details.
        Assert.IsTrue(policy.PlannerWindowStart);
        Assert.IsTrue(policy.ChargingStarted);
        Assert.IsTrue(policy.ChargingComplete);
        Assert.IsTrue(policy.ChargingProblem);
        Assert.IsTrue(policy.LowBattery);
        Assert.IsTrue(policy.PluginReminder);
        Assert.IsTrue(policy.SoftwareUpdate);
        Assert.IsTrue(policy.VehicleWarning);
        Assert.IsTrue(policy.OpeningsLeftOpen);
        Assert.IsTrue(policy.ServiceDue);
        Assert.IsTrue(policy.StaleTelemetry);
        Assert.IsTrue(policy.SlowCharging);
        Assert.IsTrue(policy.RainWithWindowsOpen);
        Assert.IsTrue(policy.EveningUnlocked);
        Assert.IsTrue(policy.ChargerConnection);
        Assert.IsTrue(policy.ClimateChanges);
        Assert.IsTrue(policy.Sounds);
        Assert.IsTrue(policy.PrivateDetails);

        // Swift d.bool: absent means off.
        Assert.IsFalse(policy.DailySummary);
        Assert.IsFalse(policy.PlannerPricesPublished);
        Assert.IsFalse(policy.UsageConvenience);
        Assert.IsFalse(policy.PriceThreshold);
        Assert.IsFalse(policy.QuietHours);
        Assert.IsFalse(policy.ShowWarningBadge);

        Assert.AreEqual(22, policy.QuietHoursStartHour);
        Assert.AreEqual(7, policy.QuietHoursEndHour);
    }

    [TestMethod]
    public void EachKindReadsItsOwnSwitchAndOnlySecurityKindsAreUrgent()
    {
        var policy = new NotificationPolicy();

        foreach (var kind in Enum.GetValues<NotificationKind>())
        {
            var expected = kind is not (
                NotificationKind.PriceAlert
                or NotificationKind.DailySummary
                or NotificationKind.PlannerPricesPublished);
            Assert.AreEqual(expected, policy.IsEnabled(kind), kind.ToString());
        }

        Assert.IsFalse(NotificationPolicy.IsUrgent(NotificationKind.ChargingProblem));
        Assert.IsFalse(NotificationPolicy.IsUrgent(NotificationKind.LowBattery));
        Assert.IsTrue(NotificationPolicy.IsUrgent(NotificationKind.VehicleWarning));
        Assert.IsTrue(NotificationPolicy.IsUrgent(NotificationKind.OpeningsLeftOpen));
        Assert.IsTrue(NotificationPolicy.IsUrgent(NotificationKind.RainWithWindows));
        Assert.IsTrue(NotificationPolicy.IsUrgent(NotificationKind.EveningUnlocked));
        Assert.IsFalse(NotificationPolicy.IsUrgent(NotificationKind.ChargingStarted));
        Assert.IsFalse(NotificationPolicy.IsUrgent(NotificationKind.PriceAlert));
    }

    [TestMethod]
    public void QuietHoursWrapAcrossMidnight()
    {
        var policy = new NotificationPolicy
        {
            QuietHours = true,
            QuietHoursStartHour = 23,
            QuietHoursEndHour = 7
        };

        Assert.IsTrue(policy.IsQuietHour(At(23, 30)));
        Assert.IsTrue(policy.IsQuietHour(At(0, 0)));
        Assert.IsTrue(policy.IsQuietHour(At(6, 59)));
        Assert.IsFalse(policy.IsQuietHour(At(7, 0)));
        Assert.IsFalse(policy.IsQuietHour(At(22, 59)));
    }

    [TestMethod]
    public void AForwardQuietWindowUsesHalfOpenHoursAndEqualHoursDisableIt()
    {
        var policy = new NotificationPolicy
        {
            QuietHours = true,
            QuietHoursStartHour = 1,
            QuietHoursEndHour = 5
        };

        Assert.IsFalse(policy.IsQuietHour(At(0, 59)));
        Assert.IsTrue(policy.IsQuietHour(At(1, 0)));
        Assert.IsTrue(policy.IsQuietHour(At(4, 59)));
        Assert.IsFalse(policy.IsQuietHour(At(5, 0)));

        policy.QuietHoursEndHour = policy.QuietHoursStartHour;
        Assert.IsFalse(policy.IsQuietHour(At(3, 0)));

        policy.QuietHoursEndHour = 7;
        policy.QuietHours = false;
        Assert.IsFalse(policy.IsQuietHour(At(3, 0)));
    }

    [TestMethod]
    public void UrgentAlertsBypassQuietHoursWhileRoutineAlertsAreDeferred()
    {
        var authority = new ActivationAuthority();
        var policy = new NotificationPolicy { QuietHours = true };
        var quiet = At(23, 0);

        Assert.AreEqual(ActivationStatus.Deferred, authority.Handle(
            new ActivationRequest(NotificationKind.ChargingStarted, "VIN-1", string.Empty), policy, quiet));
        Assert.AreEqual(ActivationStatus.Deferred, authority.Handle(
            new ActivationRequest(NotificationKind.ChargingProblem, "VIN-2", string.Empty), policy, quiet));
        Assert.AreEqual(ActivationStatus.Deferred, authority.Handle(
            new ActivationRequest(NotificationKind.LowBattery, "VIN-5", string.Empty), policy, quiet));
        Assert.AreEqual(ActivationStatus.Allowed, authority.Handle(
            new ActivationRequest(NotificationKind.VehicleWarning, "VIN-3", string.Empty), policy, quiet));
        Assert.AreEqual(ActivationStatus.Allowed, authority.Handle(
            new ActivationRequest(NotificationKind.OpeningsLeftOpen, "VIN-6", string.Empty), policy, quiet));
    }

    [TestMethod]
    public void ADeferredKindCanStillClaimItsDayAfterQuietHours()
    {
        var authority = new ActivationAuthority();
        var policy = new NotificationPolicy { QuietHours = true };
        var request = new ActivationRequest(NotificationKind.ChargingStarted, "VIN-1", string.Empty);

        Assert.AreEqual(ActivationStatus.Deferred, authority.Handle(request, policy, At(23, 0)));
        Assert.AreEqual(ActivationStatus.Allowed, authority.Handle(request, policy, At(8, 0)));
        Assert.AreEqual(ActivationStatus.Suppressed, authority.Handle(request, policy, At(9, 0)));
    }

    [TestMethod]
    public void RedactionKeepsTheTitleAndMasksVinCoordinatesAddressAndTokens()
    {
        var draft = new NotificationDraft(
            NotificationKind.ChargingStarted,
            "Charging started near home",
            "Car YV123456789 at 57.7089, 11.9746 (latitude=57.7089 longitude=11.9746). "
                + "Address: 12 Vasagatan Street. Session token eyJhbGciOiJIUzI1NiJ9abcdefghij.",
            IsUrgent: false,
            "YV123456789");

        // A reader who opted out of private details sees the full banner.
        Assert.AreEqual(draft, Redactor.Redact(draft, privateDetailsEnabled: false));

        // The source default (true) hides VIN, coordinates, address and token-like strings.
        var redacted = Redactor.Redact(draft, privateDetailsEnabled: true);
        Assert.AreEqual(draft.Title, redacted.Title);
        Assert.AreEqual(draft.Kind, redacted.Kind);
        Assert.AreEqual(draft.IsUrgent, redacted.IsUrgent);

        var body = redacted.Body;
        Assert.IsFalse(body.Contains("YV123456789", StringComparison.Ordinal));
        Assert.IsFalse(body.Contains("57.7089", StringComparison.Ordinal));
        Assert.IsFalse(body.Contains("11.9746", StringComparison.Ordinal));
        Assert.IsFalse(body.Contains("Vasagatan", StringComparison.Ordinal));
        Assert.IsFalse(body.Contains("eyJhbGciOiJIUzI1NiJ9abcdefghij", StringComparison.Ordinal));
        Assert.IsTrue(body.Contains("****6789", StringComparison.Ordinal));
        Assert.IsTrue(body.Contains("[redacted]", StringComparison.Ordinal));
    }

    [TestMethod]
    public void DeepLinksRequireExplicitConfirmation()
    {
        var authority = new ActivationAuthority();
        var policy = new NotificationPolicy();
        var deepLink = "hisingen://vehicle/VIN-1/charge";

        Assert.AreEqual(ActivationStatus.Suppressed, authority.Handle(
            new ActivationRequest(NotificationKind.ChargingComplete, "VIN-1", deepLink), policy, Now));
        Assert.AreEqual(ActivationStatus.Allowed, authority.Handle(
            new ActivationRequest(NotificationKind.ChargingComplete, "VIN-1", deepLink, Confirmed: true),
            policy, Now));

        // A plain banner needs no confirmation at all.
        Assert.AreEqual(ActivationStatus.Allowed, authority.Handle(
            new ActivationRequest(NotificationKind.ChargingComplete, "VIN-2", string.Empty), policy, Now));
    }

    [TestMethod]
    public void NotificationsOlderThanFifteenMinutesAreSuppressed()
    {
        var authority = new ActivationAuthority();
        var policy = new NotificationPolicy();

        Assert.AreEqual(ActivationStatus.Suppressed, authority.Handle(
            new ActivationRequest(NotificationKind.ServiceDue, "VIN-1", string.Empty,
                Now.AddMinutes(-16)), policy, Now));
        Assert.AreEqual(ActivationStatus.Allowed, authority.Handle(
            new ActivationRequest(NotificationKind.ServiceDue, "VIN-1", string.Empty,
                Now.AddMinutes(-15)), policy, Now));
        Assert.AreEqual(ActivationStatus.Allowed, authority.Handle(
            new ActivationRequest(NotificationKind.ServiceDue, "VIN-2", string.Empty,
                Now.AddMinutes(2)), policy, Now));
    }

    [TestMethod]
    public void DedupAllowsOnePerKindVinAndDay()
    {
        var authority = new ActivationAuthority();
        var policy = new NotificationPolicy();
        var request = new ActivationRequest(NotificationKind.LowBattery, "vin-1", string.Empty);

        Assert.AreEqual(ActivationStatus.Allowed, authority.Handle(request, policy, Now));
        Assert.AreEqual(ActivationStatus.Suppressed, authority.Handle(request, policy, Now));

        // Keying is case-insensitive on the VIN, as in the Swift normalizedVIN keys.
        Assert.AreEqual(ActivationStatus.Suppressed, authority.Handle(
            request with { VehicleId = "VIN-1" }, policy, Now));
        Assert.AreEqual(ActivationStatus.Allowed, authority.Handle(
            request with { VehicleId = "VIN-2" }, policy, Now));
        Assert.AreEqual(ActivationStatus.Allowed, authority.Handle(
            request with { Kind = NotificationKind.SlowCharging }, policy, Now));
        Assert.AreEqual(ActivationStatus.Allowed, authority.Handle(request, policy, Now.AddDays(1)));
    }

    [TestMethod]
    public void DisabledKindIsSuppressedUntilItsSwitchIsTurnedOn()
    {
        var authority = new ActivationAuthority();
        var policy = new NotificationPolicy();
        var request = new ActivationRequest(NotificationKind.DailySummary, "VIN-1", string.Empty);

        Assert.AreEqual(ActivationStatus.Suppressed, authority.Handle(request, policy, Now));
        policy.DailySummary = true;
        Assert.AreEqual(ActivationStatus.Allowed, authority.Handle(request, policy, Now));
    }

    private static DateTimeOffset At(int hour, int minute) =>
        new(2026, 7, 15, hour, minute, 0, TimeSpan.Zero);
}
