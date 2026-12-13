namespace Hisingen.Persistence.Notifications;

/// <summary>
/// Resolves one notification string through the host's resource table. Missing keys fall back to
/// the English source text, so a persistence-only test or a locale without the key still renders
/// a complete banner.
/// </summary>
public delegate string NotificationLocalizer(string key, string fallback);

public static class NotificationCopy
{
    public static NotificationLocalizer English { get; } = static (_, fallback) => fallback;

    public static NotificationLocalizer OrEnglish(NotificationLocalizer? localize) =>
        localize ?? English;
}
