using System.Globalization;
using Hisingen.Domain;

namespace Hisingen.Persistence.Notifications;

/// <summary>
/// Producers for the planner notices. They are pure so the threshold and once-a-day behaviour can
/// be tested without a clock, a price client or a notification host.
/// </summary>
public static class PlannerNotificationRules
{
    public const int TomorrowPricesDueHour = 14;

    public static NotificationDraft? WindowStartingSoon(
        DateTimeOffset? windowStart,
        int leadMinutes,
        DateTimeOffset now,
        string vehicleId,
        string localStartText,
        NotificationLocalizer? localize = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(vehicleId);
        if (windowStart is not { } start)
        {
            return null;
        }

        var lead = Math.Clamp(leadMinutes, 0, 1_440);
        if (now < start.AddMinutes(-lead) || now >= start)
        {
            return null;
        }

        var copy = NotificationCopy.OrEnglish(localize);
        return new NotificationDraft(
            NotificationKind.PlannerWindowStart,
            copy("Settings.Notifications.PlannerWindow", "Planned cheap window"),
            string.Format(
                CultureInfo.CurrentCulture,
                copy("Notification.PlannerWindowBody",
                    "The cheapest charging window starts at {0}."),
                localStartText),
            NotificationPolicy.IsUrgent(NotificationKind.PlannerWindowStart),
            vehicleId);
    }

    public static NotificationDraft? PriceAboveThreshold(
        double? price,
        double threshold,
        string unit,
        TimeSpan quietPeriod,
        DateTimeOffset? lastNoticeAt,
        DateTimeOffset? lastNoticeSlot,
        DateTimeOffset now,
        string vehicleId,
        NotificationLocalizer? localize = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(vehicleId);
        if (price is not { } current || !double.IsFinite(current)
            || !double.IsFinite(threshold) || threshold <= 0
            || current <= threshold)
        {
            return null;
        }

        var slot = new DateTimeOffset(
            now.Ticks - now.Ticks % TimeSpan.TicksPerHour, now.Offset);
        if (lastNoticeSlot == slot)
        {
            return null;
        }

        var quiet = quietPeriod < TimeSpan.Zero ? TimeSpan.Zero : quietPeriod;
        if (lastNoticeAt is { } last && now - last < quiet)
        {
            return null;
        }

        var copy = NotificationCopy.OrEnglish(localize);
        return new NotificationDraft(
            NotificationKind.PriceAlert,
            copy("Settings.Notifications.PriceThreshold", "Price threshold"),
            string.Format(
                CultureInfo.CurrentCulture,
                copy("Notification.PriceThresholdBody",
                    "The current price is {0} {1} per kWh."),
                current.ToString("0.00", CultureInfo.CurrentCulture),
                unit),
            NotificationPolicy.IsUrgent(NotificationKind.PriceAlert),
            vehicleId);
    }

    public readonly record struct TomorrowPricesInput(
        IReadOnlyList<PlannerPriceSlot> Slots,
        DateOnly Tomorrow,
        TimeZoneInfo HomeTimeZone,
        string Currency,
        DateTimeOffset Now,
        int DueHour = TomorrowPricesDueHour);

    /// <summary>
    /// One banner per local publication day after the due hour, naming the cheapest slot already
    /// published for tomorrow. The caller owns the attempt-day latch and the opt-in; this method
    /// still checks both so a direct caller cannot bypass the master consent.
    /// </summary>
    public static NotificationDraft? TomorrowPricesPublished(
        TomorrowPricesInput input,
        bool masterEnabled,
        bool enabled,
        DateOnly? lastAttemptDay,
        string vehicleId,
        NotificationLocalizer? localize = null,
        Func<DateTimeOffset, string>? formatTime = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(vehicleId);
        ArgumentNullException.ThrowIfNull(input.HomeTimeZone);
        if (!masterEnabled || !enabled || input.Slots.Count == 0)
        {
            return null;
        }

        var localNow = TimeZoneInfo.ConvertTime(input.Now, input.HomeTimeZone);
        var today = DateOnly.FromDateTime(localNow.DateTime);
        if (localNow.Hour < Math.Clamp(input.DueHour, 0, 23) || lastAttemptDay == today)
        {
            return null;
        }

        PlannerPriceSlot? cheapest = null;
        foreach (var slot in input.Slots)
        {
            if (!double.IsFinite(slot.SekPerKwh) || slot.SekPerKwh < 0
                || DateOnly.FromDateTime(
                    TimeZoneInfo.ConvertTime(slot.Start, input.HomeTimeZone).DateTime) != input.Tomorrow)
            {
                continue;
            }

            if (cheapest is null || slot.SekPerKwh < cheapest.Value.SekPerKwh)
            {
                cheapest = slot;
            }
        }

        if (cheapest is not { } chosen)
        {
            return null;
        }

        var copy = NotificationCopy.OrEnglish(localize);
        var localStart = TimeZoneInfo.ConvertTime(chosen.Start, input.HomeTimeZone);
        var start = formatTime?.Invoke(localStart)
            ?? localStart.ToString("HH:mm", CultureInfo.CurrentCulture);
        var body = string.Format(
            CultureInfo.CurrentCulture,
            copy("Notification.TomorrowPricesBody",
                "Tomorrow's cheapest charging hour is {0} at {1} {2}/kWh."),
            start,
            chosen.SekPerKwh.ToString("0.00", CultureInfo.CurrentCulture),
            string.IsNullOrWhiteSpace(input.Currency) ? "SEK" : input.Currency.Trim());
        return new NotificationDraft(
            NotificationKind.PlannerPricesPublished,
            copy("Settings.Notifications.TomorrowPrices", "Tomorrow's prices"),
            body,
            NotificationPolicy.IsUrgent(NotificationKind.PlannerPricesPublished),
            vehicleId);
    }
}
