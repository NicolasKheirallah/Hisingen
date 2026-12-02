using Hisingen.Persistence.Trips;

namespace Hisingen.Persistence.Preferences;

/// <summary>
/// The single application-level link between a saved location preference and the recorder's
/// admission barrier. Consent is stored in the preferences database, but the recorder keeps
/// its own scope-versioned copy so queued refreshes can be invalidated the moment consent
/// changes. A settings reset cannot widen consent: this bridge only removes it, or grants it
/// when the persisted preference is explicitly on and no erase is pending.
/// </summary>
public static class RecorderPrivacyBridge
{
    public static bool Apply(PreferencesStore preferences, TripHistoryStore recorder, TripHistoryScope scope)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        ArgumentNullException.ThrowIfNull(recorder);
        ArgumentNullException.ThrowIfNull(scope);

        var consented = preferences.Get(PreferenceKeys.PersistLocationHistory);
        var state = recorder.GetPrivacy(scope);
        if (state.ErasePending)
        {
            // A pending cleanup is authoritative until it completes, whatever the preference says.
            return false;
        }

        if (consented && !state.PersistLocation)
        {
            recorder.SetLocationHistory(scope, enabled: true);
            return true;
        }

        if (!consented && state.PersistLocation)
        {
            recorder.SetLocationHistory(scope, enabled: false);
            return true;
        }

        return false;
    }
}
