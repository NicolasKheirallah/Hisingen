using Hisingen.Persistence.Notifications;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

// The native publisher lives in the WinUI App project, which this net10.0 test project cannot
// reference. These tests cover the decision layer it delegates to, using only in-memory fakes:
// no notification manager, no OS permission and no clock other than the injected timestamp.
[TestClass]
public sealed class NativeNotificationPublisherTests
{
    private const string DeepLink = "hisingen://vehicle/YV123456789/charge";
    private const string Body =
        "Car YV123456789 at 57.7089, 11.9746 (latitude=57.7089 longitude=11.9746). "
        + "Address: 12 Vasagatan Street. Session token eyJhbGciOiJIUzI1NiJ9abcdefghij.";

    private static readonly DateTimeOffset Now = new(2026, 7, 15, 12, 0, 0, TimeSpan.Zero);

    private static NotificationDraft Draft() => new(
        NotificationKind.ChargingStarted, "Charging started", Body, IsUrgent: false, "YV123456789");

    [TestMethod]
    public void RedactedBodyIsUsedWhenPrivateDetailsAreEnabled()
    {
        var policy = new NotificationPublishPolicy();
        var settings = new NotificationPolicy();

        var decision = policy.Evaluate(new PublishIntent(Draft(), string.Empty, false), settings, Now);

        Assert.AreEqual(ActivationStatus.Allowed, decision.Status);
        Assert.IsTrue(decision.ShouldPost);
        Assert.AreEqual(Draft().Title, decision.Title);
        Assert.AreEqual(Redactor.Redact(Draft(), privateDetailsEnabled: true).Body, decision.Body);
        Assert.IsFalse(decision.Body.Contains("YV123456789", StringComparison.Ordinal));
        Assert.IsFalse(decision.Body.Contains("57.7089", StringComparison.Ordinal));
        Assert.IsFalse(decision.Body.Contains("eyJhbGciOiJIUzI1NiJ9abcdefghij", StringComparison.Ordinal));
        Assert.IsTrue(decision.Body.Contains("****6789", StringComparison.Ordinal));
    }

    [TestMethod]
    public void TokensAndLocationNeverReachThePayloadEvenWhenDetailedBannersAreEnabled()
    {
        var policy = new NotificationPublishPolicy();
        var settings = new NotificationPolicy { PrivateDetails = false };

        var decision = policy.Evaluate(new PublishIntent(Draft(), string.Empty, false), settings, Now);

        Assert.AreEqual(ActivationStatus.Allowed, decision.Status);
        // Opting into detailed copy keeps the vehicle label, but not a token or a location.
        Assert.IsTrue(decision.Body.Contains("YV123456789", StringComparison.Ordinal));
        Assert.IsFalse(decision.Body.Contains("57.7089", StringComparison.Ordinal));
        Assert.IsFalse(decision.Body.Contains("11.9746", StringComparison.Ordinal));
        Assert.IsFalse(decision.Body.Contains("Vasagatan", StringComparison.Ordinal));
        Assert.IsFalse(decision.Body.Contains("eyJhbGciOiJIUzI1NiJ9abcdefghij", StringComparison.Ordinal));
    }

    [TestMethod]
    public void QuietHoursDeferralIsNotPostedAndDoesNotSpendTheDailyClaim()
    {
        var policy = new NotificationPublishPolicy();
        var settings = new NotificationPolicy { QuietHours = true };
        var quiet = new DateTimeOffset(2026, 7, 15, 23, 0, 0, TimeSpan.Zero);
        var intent = new PublishIntent(Draft(), string.Empty, false);

        var deferred = policy.Evaluate(intent, settings, quiet);

        Assert.AreEqual(ActivationStatus.Deferred, deferred.Status);
        Assert.IsFalse(deferred.ShouldPost);
        Assert.IsNull(deferred.Activation);
        Assert.AreEqual(ActivationStatus.Allowed, policy.Evaluate(intent, settings, Now).Status);
    }

    [TestMethod]
    public void SuppressedKindIsNotPosted()
    {
        var policy = new NotificationPublishPolicy();
        var draft = new NotificationDraft(NotificationKind.DailySummary, "Daily summary", "Body", false, "VIN-1");

        var decision = policy.Evaluate(new PublishIntent(draft, string.Empty, false), new NotificationPolicy(), Now);

        Assert.AreEqual(ActivationStatus.Suppressed, decision.Status);
        Assert.IsFalse(decision.ShouldPost);
        Assert.IsNull(decision.Activation);
    }

    [TestMethod]
    public void UnconfirmedDeepLinkIsNotPosted()
    {
        var policy = new NotificationPublishPolicy();
        var intent = new PublishIntent(Draft(), DeepLink, Confirmed: false);

        var decision = policy.Evaluate(intent, new NotificationPolicy(), Now);

        Assert.AreEqual(ActivationStatus.Suppressed, decision.Status);
        Assert.IsFalse(decision.ShouldPost);
        Assert.IsNull(decision.Activation);
    }

    [TestMethod]
    public void TypedActivationRequestIsBuiltOnlyAfterConfirmation()
    {
        var intent = new PublishIntent(Draft(), DeepLink, Confirmed: false);

        Assert.IsNull(NotificationPublishPolicy.BuildActivationRequest(intent));

        var confirmed = intent with { Confirmed = true };
        var built = NotificationPublishPolicy.BuildActivationRequest(confirmed);
        Assert.IsNotNull(built);
        Assert.AreEqual(NotificationKind.ChargingStarted, built.Value.Kind);
        Assert.AreEqual("YV123456789", built.Value.VehicleId);
        Assert.AreEqual(DeepLink, built.Value.DeepLink);
        Assert.IsTrue(built.Value.Confirmed);

        var decision = new NotificationPublishPolicy().Evaluate(confirmed, new NotificationPolicy(), Now);
        Assert.IsTrue(decision.ShouldPost);
        Assert.IsTrue(decision.Activation.HasValue);
        Assert.AreEqual(built.Value, decision.Activation.Value);
    }
}
