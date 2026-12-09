namespace Hisingen.Persistence.Notifications;

public static class TestNotificationDecision
{
    public static PublishDecision Evaluate(NotificationPolicy settings, bool masterEnabled,
        string title, string body, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var draft = new NotificationDraft(NotificationKind.ChargingStarted, title, body, false, "settings-test");
        if (!masterEnabled)
        {
            return new PublishDecision(ActivationStatus.Suppressed, draft.Kind, title, body, null);
        }

        var chargingEnabled = settings.ChargingStarted;
        var privateDetails = settings.PrivateDetails;
        try
        {
            // A settings test shows the requested words; it carries no vehicle detail.
            settings.ChargingStarted = true;
            settings.PrivateDetails = false;
            var decision = new NotificationPublishPolicy().Evaluate(new PublishIntent(draft, "", false), settings, now);
            return decision with { Activation = null };
        }
        finally
        {
            settings.ChargingStarted = chargingEnabled;
            settings.PrivateDetails = privateDetails;
        }
    }
}
