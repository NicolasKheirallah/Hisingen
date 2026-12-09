using System.Globalization;

namespace Hisingen.Domain;

/// <summary>The vehicle commands a shell deep link may name.</summary>
public enum CommandDeepLinkCommand
{
    Lock,
    Unlock,
    StartClimate,
    StopClimate,
    StartPreCleaning,
    StopPreCleaning,
    StartCharging,
    StopCharging,
    OpenWindows,
    CloseWindows,
    FlashLights,
    HonkAndFlash,
    LockReducedGuard,
    UnlockTrunk,
    OpenTailgate,
    CloseTailgate,
    HonkHorn,
    SetAmpLimit,
    SetChargeTarget,
    ScheduleOta,
    InstallOtaNow,
    CancelOta,
    StartEngine,
    StopEngine,
    SetChargeTimer,
    SetClimateTimer,
    DeleteClimateTimer,
    CreateChargeLocation,
    UpdateChargeLocationAlias,
    UpdateChargeLocationAmpLimit,
    UpdateChargeLocationMinimumSoc,
    SetChargeLocationOptimisedCharging,
    DeleteChargeLocation
}

/// <summary>What a <c>hisingen://</c> link asks the shell to do.</summary>
public enum ShellDeepLinkAction
{
    SelectCar = 1,
    Refresh = 2,
    Settings = 3,
    ToggleSettings = 4,
    Status = 5,
    Command = 6
}

/// <summary>A timer carried by a link. Weekdays are the three-letter source names, or empty for every day.</summary>
public sealed record ShellTimer(
    int StartHour,
    int StartMinute,
    int StopHour,
    int StopMinute,
    IReadOnlyList<string> Weekdays,
    bool Active)
{
    public string StartText => string.Create(CultureInfo.InvariantCulture, $"{StartHour:00}:{StartMinute:00}");

    public string StopText => string.Create(CultureInfo.InvariantCulture, $"{StopHour:00}:{StopMinute:00}");
}

/// <summary>
/// A parsed shell link. Only the fields the verb accepts are set; every other field is null.
/// The URL carries no credentials, and a command still goes through the shared authority.
/// </summary>
public sealed record ShellDeepLink(
    ShellDeepLinkAction Action,
    CommandDeepLinkCommand? Command = null,
    string? Vin = null,
    int? VehicleIndex = null,
    double? TemperatureCelsius = null,
    int? Amperes = null,
    int? Percent = null,
    int? DelayMinutes = null,
    int? RuntimeMinutes = null,
    ShellTimer? Timer = null,
    string? Id = null,
    string? Alias = null,
    bool? Enabled = null)
{
    public bool IsCommand => Action == ShellDeepLinkAction.Command && Command is not null;
}

/// <summary>
/// The original Windows command-link shape, <c>hisingen://command/&lt;verb&gt;</c>. It stays
/// query-free so an older shortcut cannot smuggle a value or a VIN into a command.
/// </summary>
public static class CommandDeepLinkParser
{
    private const int MaximumUriLength = 8192;

    public static bool TryParse(Uri? candidate, out CommandDeepLinkCommand command)
    {
        command = default;
        if (candidate is null || !candidate.IsAbsoluteUri
            || candidate.OriginalString.Length > MaximumUriLength
            || candidate.Scheme != "hisingen"
            || candidate.Port != -1
            || candidate.UserInfo.Length > 0
            || candidate.Query.Length > 0
            || candidate.Fragment.Length > 0)
        {
            return false;
        }

        var host = candidate.Host.ToLowerInvariant();
        var path = candidate.AbsolutePath.Trim('/').ToLowerInvariant();
        return host == "command" && TryMap(path, out command);
    }

    private static bool TryMap(string name, out CommandDeepLinkCommand command)
    {
        switch (name)
        {
            case "lock":
                command = CommandDeepLinkCommand.Lock;
                return true;
            case "unlock":
                command = CommandDeepLinkCommand.Unlock;
                return true;
            case "climate" or "start-climate":
                command = CommandDeepLinkCommand.StartClimate;
                return true;
            case "stop-climate":
                command = CommandDeepLinkCommand.StopClimate;
                return true;
            case "pre-cleaning" or "start-pre-cleaning":
                command = CommandDeepLinkCommand.StartPreCleaning;
                return true;
            case "stop-pre-cleaning":
                command = CommandDeepLinkCommand.StopPreCleaning;
                return true;
            case "charge" or "start-charging":
                command = CommandDeepLinkCommand.StartCharging;
                return true;
            case "stop-charging":
                command = CommandDeepLinkCommand.StopCharging;
                return true;
            case "open-windows":
                command = CommandDeepLinkCommand.OpenWindows;
                return true;
            case "close-windows":
                command = CommandDeepLinkCommand.CloseWindows;
                return true;
            case "flash":
                command = CommandDeepLinkCommand.FlashLights;
                return true;
            case "honk-and-flash":
                command = CommandDeepLinkCommand.HonkAndFlash;
                return true;
            default:
                command = default;
                return false;
        }
    }
}

/// <summary>
/// Parses the macOS <c>hisingen://</c> verbs and their queries into a typed request. Values are
/// validated or pinned to the range the app itself accepts. An unknown verb, an unexpected query,
/// a duplicate key or a malformed value is refused; nothing is guessed.
/// </summary>
public static class ShellDeepLinkParser
{
    public const int MaximumUriLength = 8192;

    private const int MinimumTemperature = 16;
    private const int MaximumTemperature = 30;
    private const int MinimumAmperes = 6;
    private const int MaximumAmperes = 32;
    private const int MinimumChargeTarget = 40;
    private const int MaximumChargeTarget = 100;

    private static readonly int[] OtaDelays = [120, 480, 720];
    private static readonly int[] EngineRuntimes = [5, 10, 15];
    private static readonly string[] WeekdayNames = ["mon", "tue", "wed", "thu", "fri", "sat", "sun"];

    public static bool TryParse(Uri? candidate, out ShellDeepLink request)
    {
        request = null!;
        if (!TryRoute(candidate, out var name, out var query))
        {
            return false;
        }

        switch (name)
        {
            case "select-car" or "switch-car" or "switch-vehicle":
                return TrySelectCar(query, out request);
            case "refresh":
                return TryAction(ShellDeepLinkAction.Refresh, query, out request);
            case "settings" or "preferences":
                return TryAction(ShellDeepLinkAction.Settings, query, out request);
            case "toggle-settings":
                return TryAction(ShellDeepLinkAction.ToggleSettings, query, out request);
            case "status" or "toggle":
                return TryAction(ShellDeepLinkAction.Status, query, out request);
            case "lock":
                return TrySimple(CommandDeepLinkCommand.Lock, query, out request);
            case "lock-reduced-guard" or "lock-reduced":
                return TrySimple(CommandDeepLinkCommand.LockReducedGuard, query, out request);
            case "unlock":
                return TrySimple(CommandDeepLinkCommand.Unlock, query, out request);
            case "flash" or "flash-lights":
                return TrySimple(CommandDeepLinkCommand.FlashLights, query, out request);
            case "honk-flash" or "honk":
                return TrySimple(CommandDeepLinkCommand.HonkAndFlash, query, out request);
            case "horn":
                return TrySimple(CommandDeepLinkCommand.HonkHorn, query, out request);
            case "precleaning/start":
                return TrySimple(CommandDeepLinkCommand.StartPreCleaning, query, out request);
            case "precleaning/stop":
                return TrySimple(CommandDeepLinkCommand.StopPreCleaning, query, out request);
            case "windows/open":
                return TrySimple(CommandDeepLinkCommand.OpenWindows, query, out request);
            case "windows/close":
                return TrySimple(CommandDeepLinkCommand.CloseWindows, query, out request);
            case "tailgate/open":
                return TrySimple(CommandDeepLinkCommand.OpenTailgate, query, out request);
            case "tailgate/close":
                return TrySimple(CommandDeepLinkCommand.CloseTailgate, query, out request);
            case "trunk/unlock":
                return TrySimple(CommandDeepLinkCommand.UnlockTrunk, query, out request);
            case "charging/override-start":
                return TrySimple(CommandDeepLinkCommand.StartCharging, query, out request);
            case "charging/override-stop":
                return TrySimple(CommandDeepLinkCommand.StopCharging, query, out request);
            case "ota/install":
                return TrySimple(CommandDeepLinkCommand.InstallOtaNow, query, out request);
            case "ota/cancel":
                return TrySimple(CommandDeepLinkCommand.CancelOta, query, out request);
            case "engine/stop":
                return TrySimple(CommandDeepLinkCommand.StopEngine, query, out request);
            case "climate/start" or "climatization/start":
                return TryStartClimate(query, out request);
            case "climate/stop" or "climatization/stop":
                return TrySimple(CommandDeepLinkCommand.StopClimate, query, out request);
            case "charge-limit":
                return TryAmpLimit(query, out request);
            case "charge-target":
                return TryChargeTarget(query, out request);
            case "ota/schedule":
                return TryScheduleOta(query, out request);
            case "engine/start":
                return TryStartEngine(query, out request);
            case "charge-timer/set" or "charging/timer-set":
                return TryChargeTimer(query, out request);
            case "climate-timer/set" or "climatization/timer-set":
                return TryClimateTimer(query, out request);
            case "climate-timer/delete" or "climatization/timer-delete":
                return TryDeleteClimateTimer(query, out request);
            case "charge-location/add":
                return TryAddChargeLocation(query, out request);
            case "charge-location/alias" or "charge-location/rename":
                return TryRenameChargeLocation(query, out request);
            case "charge-location/amps":
                return TryChargeLocationAmps(query, out request);
            case "charge-location/soc":
                return TryChargeLocationSoc(query, out request);
            case "charge-location/optimised":
                return TryChargeLocationOptimised(query, out request);
            case "charge-location/delete":
                return TryDeleteChargeLocation(query, out request);
            default:
                return false;
        }
    }

    private static bool TryRoute(
        Uri? candidate, out string name, out IReadOnlyDictionary<string, string> query)
    {
        name = string.Empty;
        query = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (candidate is null || !candidate.IsAbsoluteUri
            || candidate.OriginalString.Length > MaximumUriLength
            || !string.Equals(candidate.Scheme, "hisingen", StringComparison.OrdinalIgnoreCase)
            || candidate.Port != -1
            || candidate.UserInfo.Length > 0
            || candidate.Fragment.Length > 0)
        {
            return false;
        }

        var host = candidate.Host.ToLowerInvariant();
        var path = candidate.AbsolutePath.Trim('/').ToLowerInvariant();
        if (host.Length == 0 && path.Length == 0)
        {
            return false;
        }

        name = host.Length == 0 ? path : path.Length == 0 ? host : $"{host}/{path}";
        return TryQuery(candidate.Query, out query);
    }

    private static bool TryQuery(string raw, out IReadOnlyDictionary<string, string> query)
    {
        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        query = fields;
        if (raw.Length == 0)
        {
            return true;
        }

        if (raw[0] == '?')
        {
            raw = raw[1..];
        }

        if (raw.Length == 0)
        {
            return true;
        }

        foreach (var pair in raw.Split('&'))
        {
            if (pair.Length == 0)
            {
                continue;
            }

            var split = pair.Split('=', 2);
            var encodedKey = split[0].Replace("+", " ", StringComparison.Ordinal);
            var encodedValue = split.Length == 2
                ? split[1].Replace("+", " ", StringComparison.Ordinal)
                : string.Empty;
            if (!HasValidEscapes(encodedKey) || !HasValidEscapes(encodedValue))
            {
                return false;
            }

            string key;
            string value;
            try
            {
                key = Uri.UnescapeDataString(encodedKey).Trim();
                value = Uri.UnescapeDataString(encodedValue).Trim();
            }
            catch (UriFormatException)
            {
                return false;
            }

            if (key.Length == 0 || !fields.TryAdd(key, value))
            {
                return false;
            }
        }

        return true;
    }

    private static bool TryAction(
        ShellDeepLinkAction action, IReadOnlyDictionary<string, string> query, out ShellDeepLink request)
    {
        request = null!;
        if (!Only(query))
        {
            return false;
        }

        request = new ShellDeepLink(action);
        return true;
    }

    private static bool TrySelectCar(
        IReadOnlyDictionary<string, string> query, out ShellDeepLink request)
    {
        request = null!;
        if (!Only(query, "vin", "index"))
        {
            return false;
        }

        var vin = Value(query, "vin");
        var indexText = Value(query, "index");
        if (vin is not null && indexText is not null)
        {
            return false;
        }

        if (vin is not null)
        {
            if (!TryVinValue(vin, out var accepted))
            {
                return false;
            }

            request = new ShellDeepLink(ShellDeepLinkAction.SelectCar, Vin: accepted);
            return true;
        }

        if (!TryInt(indexText, out var index) || index < 0)
        {
            return false;
        }

        request = new ShellDeepLink(ShellDeepLinkAction.SelectCar, VehicleIndex: index);
        return true;
    }

    private static bool TrySimple(
        CommandDeepLinkCommand command,
        IReadOnlyDictionary<string, string> query,
        out ShellDeepLink request)
    {
        request = null!;
        if (!Only(query, "vin") || !TryVin(query, out var vin))
        {
            return false;
        }

        request = new ShellDeepLink(ShellDeepLinkAction.Command, command, Vin: vin);
        return true;
    }

    private static bool TryStartClimate(
        IReadOnlyDictionary<string, string> query, out ShellDeepLink request)
    {
        request = null!;
        if (!Only(query, "temp", "temperature", "vin") || !TryVin(query, out var vin))
        {
            return false;
        }

        var tempText = Value(query, "temp");
        var temperatureText = Value(query, "temperature");
        if (tempText is not null && temperatureText is not null)
        {
            return false;
        }

        double? temperature = null;
        var text = tempText ?? temperatureText;
        if (text is not null)
        {
            if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
                || !double.IsFinite(parsed))
            {
                return false;
            }

            temperature = Clamp(parsed, MinimumTemperature, MaximumTemperature);
        }

        request = new ShellDeepLink(
            ShellDeepLinkAction.Command, CommandDeepLinkCommand.StartClimate,
            Vin: vin, TemperatureCelsius: temperature);
        return true;
    }

    private static bool TryAmpLimit(
        IReadOnlyDictionary<string, string> query, out ShellDeepLink request)
    {
        request = null!;
        if (!Only(query, "amps", "vin") || !TryVin(query, out var vin)
            || !TryInt(Value(query, "amps"), out var amperes))
        {
            return false;
        }

        request = new ShellDeepLink(
            ShellDeepLinkAction.Command, CommandDeepLinkCommand.SetAmpLimit,
            Vin: vin, Amperes: Clamp(amperes, MinimumAmperes, MaximumAmperes));
        return true;
    }

    private static bool TryChargeTarget(
        IReadOnlyDictionary<string, string> query, out ShellDeepLink request)
    {
        request = null!;
        if (!Only(query, "percent", "target", "vin") || !TryVin(query, out var vin))
        {
            return false;
        }

        var percentText = Value(query, "percent");
        var targetText = Value(query, "target");
        if (percentText is not null && targetText is not null)
        {
            return false;
        }

        var text = percentText ?? targetText;
        var percent = 80;
        if (text is not null && !TryInt(text, out percent))
        {
            return false;
        }

        request = new ShellDeepLink(
            ShellDeepLinkAction.Command, CommandDeepLinkCommand.SetChargeTarget,
            Vin: vin, Percent: Clamp(percent, MinimumChargeTarget, MaximumChargeTarget));
        return true;
    }

    private static bool TryScheduleOta(
        IReadOnlyDictionary<string, string> query, out ShellDeepLink request)
    {
        request = null!;
        if (!Only(query, "delay", "vin") || !TryVin(query, out var vin)
            || !TryInt(Value(query, "delay"), out var delay)
            || !OtaDelays.Contains(delay))
        {
            return false;
        }

        request = new ShellDeepLink(
            ShellDeepLinkAction.Command, CommandDeepLinkCommand.ScheduleOta,
            Vin: vin, DelayMinutes: delay);
        return true;
    }

    private static bool TryStartEngine(
        IReadOnlyDictionary<string, string> query, out ShellDeepLink request)
    {
        request = null!;
        if (!Only(query, "minutes", "vin") || !TryVin(query, out var vin))
        {
            return false;
        }

        var minutesText = Value(query, "minutes");
        var minutes = 15;
        if (minutesText is not null && !TryInt(minutesText, out minutes))
        {
            return false;
        }

        if (!EngineRuntimes.Contains(minutes))
        {
            return false;
        }

        request = new ShellDeepLink(
            ShellDeepLinkAction.Command, CommandDeepLinkCommand.StartEngine,
            Vin: vin, RuntimeMinutes: minutes);
        return true;
    }

    private static bool TryChargeTimer(
        IReadOnlyDictionary<string, string> query, out ShellDeepLink request)
    {
        request = null!;
        if (!Only(query, "start", "stop", "weekdays", "active", "vin") || !TryVin(query, out var vin)
            || !TryTimer(query, out var timer))
        {
            return false;
        }

        request = new ShellDeepLink(
            ShellDeepLinkAction.Command, CommandDeepLinkCommand.SetChargeTimer,
            Vin: vin, Timer: timer);
        return true;
    }

    private static bool TryClimateTimer(
        IReadOnlyDictionary<string, string> query, out ShellDeepLink request)
    {
        request = null!;
        if (!Only(query, "start", "stop", "weekdays", "active", "id", "vin") || !TryVin(query, out var vin)
            || !TryTimer(query, out var timer)
            || !TryOptionalText(query, "id", 128, out var id))
        {
            return false;
        }

        request = new ShellDeepLink(
            ShellDeepLinkAction.Command, CommandDeepLinkCommand.SetClimateTimer,
            Vin: vin, Timer: timer, Id: id);
        return true;
    }

    private static bool TryDeleteClimateTimer(
        IReadOnlyDictionary<string, string> query, out ShellDeepLink request)
    {
        request = null!;
        if (!Only(query, "id", "vin") || !TryVin(query, out var vin)
            || !TryRequiredText(query, "id", 128, out var id))
        {
            return false;
        }

        request = new ShellDeepLink(
            ShellDeepLinkAction.Command, CommandDeepLinkCommand.DeleteClimateTimer,
            Vin: vin, Id: id);
        return true;
    }

    private static bool TryAddChargeLocation(
        IReadOnlyDictionary<string, string> query, out ShellDeepLink request)
    {
        request = null!;
        if (!Only(query, "alias", "amps", "soc", "optimised", "vin") || !TryVin(query, out var vin)
            || !TryRequiredText(query, "alias", 64, out var alias))
        {
            return false;
        }

        int? amperes = null;
        var ampsText = Value(query, "amps");
        if (ampsText is not null)
        {
            if (!TryInt(ampsText, out var parsed))
            {
                return false;
            }

            amperes = Clamp(parsed, MinimumAmperes, MaximumAmperes);
        }

        int? percent = null;
        var socText = Value(query, "soc");
        if (socText is not null)
        {
            if (!TryInt(socText, out var parsed))
            {
                return false;
            }

            percent = Clamp(parsed, MinimumChargeTarget, MaximumChargeTarget);
        }

        if (!TryFlag(query, "optimised", fallback: true, out var optimised))
        {
            return false;
        }

        request = new ShellDeepLink(
            ShellDeepLinkAction.Command, CommandDeepLinkCommand.CreateChargeLocation,
            Vin: vin, Amperes: amperes, Percent: percent, Alias: alias, Enabled: optimised);
        return true;
    }

    private static bool TryRenameChargeLocation(
        IReadOnlyDictionary<string, string> query, out ShellDeepLink request)
    {
        request = null!;
        if (!Only(query, "id", "alias", "vin") || !TryVin(query, out var vin)
            || !TryRequiredText(query, "id", 128, out var id)
            || !TryRequiredText(query, "alias", 64, out var alias))
        {
            return false;
        }

        request = new ShellDeepLink(
            ShellDeepLinkAction.Command, CommandDeepLinkCommand.UpdateChargeLocationAlias,
            Vin: vin, Id: id, Alias: alias);
        return true;
    }

    private static bool TryChargeLocationAmps(
        IReadOnlyDictionary<string, string> query, out ShellDeepLink request)
    {
        request = null!;
        if (!Only(query, "id", "amps", "vin") || !TryVin(query, out var vin)
            || !TryRequiredText(query, "id", 128, out var id)
            || !TryInt(Value(query, "amps"), out var amperes))
        {
            return false;
        }

        request = new ShellDeepLink(
            ShellDeepLinkAction.Command, CommandDeepLinkCommand.UpdateChargeLocationAmpLimit,
            Vin: vin, Id: id, Amperes: Clamp(amperes, MinimumAmperes, MaximumAmperes));
        return true;
    }

    private static bool TryChargeLocationSoc(
        IReadOnlyDictionary<string, string> query, out ShellDeepLink request)
    {
        request = null!;
        if (!Only(query, "id", "soc", "vin") || !TryVin(query, out var vin)
            || !TryRequiredText(query, "id", 128, out var id)
            || !TryInt(Value(query, "soc"), out var percent))
        {
            return false;
        }

        request = new ShellDeepLink(
            ShellDeepLinkAction.Command, CommandDeepLinkCommand.UpdateChargeLocationMinimumSoc,
            Vin: vin, Id: id, Percent: Clamp(percent, MinimumChargeTarget, MaximumChargeTarget));
        return true;
    }

    private static bool TryChargeLocationOptimised(
        IReadOnlyDictionary<string, string> query, out ShellDeepLink request)
    {
        request = null!;
        if (!Only(query, "id", "enabled", "vin") || !TryVin(query, out var vin)
            || !TryRequiredText(query, "id", 128, out var id)
            || !TryFlag(query, "enabled", fallback: true, out var enabled))
        {
            return false;
        }

        request = new ShellDeepLink(
            ShellDeepLinkAction.Command, CommandDeepLinkCommand.SetChargeLocationOptimisedCharging,
            Vin: vin, Id: id, Enabled: enabled);
        return true;
    }

    private static bool TryDeleteChargeLocation(
        IReadOnlyDictionary<string, string> query, out ShellDeepLink request)
    {
        request = null!;
        if (!Only(query, "id", "vin") || !TryVin(query, out var vin)
            || !TryRequiredText(query, "id", 128, out var id))
        {
            return false;
        }

        request = new ShellDeepLink(
            ShellDeepLinkAction.Command, CommandDeepLinkCommand.DeleteChargeLocation,
            Vin: vin, Id: id);
        return true;
    }

    private static bool TryTimer(
        IReadOnlyDictionary<string, string> query, out ShellTimer timer)
    {
        timer = null!;
        if (!TryTime(Value(query, "start"), out var startHour, out var startMinute)
            || !TryTime(Value(query, "stop"), out var stopHour, out var stopMinute)
            || !TryWeekdays(query, out var weekdays)
            || !TryFlag(query, "active", fallback: true, out var active))
        {
            return false;
        }

        timer = new ShellTimer(startHour, startMinute, stopHour, stopMinute, weekdays, active);
        return true;
    }

    private static bool TryTime(string? text, out int hour, out int minute)
    {
        hour = 0;
        minute = 0;
        if (text is null)
        {
            return false;
        }

        var parts = text.Split(':');
        return parts.Length == 2
            && int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out hour)
            && int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out minute)
            && hour is >= 0 and <= 23
            && minute is >= 0 and <= 59;
    }

    private static bool TryWeekdays(
        IReadOnlyDictionary<string, string> query, out IReadOnlyList<string> weekdays)
    {
        weekdays = Array.Empty<string>();
        if (!query.TryGetValue("weekdays", out var text) || string.IsNullOrWhiteSpace(text))
        {
            return true;
        }

        var days = new SortedSet<int>();
        foreach (var raw in text.Split(','))
        {
            var token = raw.Trim().ToLowerInvariant();
            if (int.TryParse(token, NumberStyles.None, CultureInfo.InvariantCulture, out var number))
            {
                if (number is < 1 or > 7)
                {
                    return false;
                }

                days.Add(number);
                continue;
            }

            var index = Array.IndexOf(WeekdayNames, token);
            if (index >= 0)
            {
                days.Add(index + 1);
                continue;
            }

            // Accept the full names as well as the three-letter source names.
            switch (token)
            {
                case "monday":
                    days.Add(1);
                    break;
                case "tuesday":
                    days.Add(2);
                    break;
                case "wednesday":
                    days.Add(3);
                    break;
                case "thursday":
                    days.Add(4);
                    break;
                case "friday":
                    days.Add(5);
                    break;
                case "saturday":
                    days.Add(6);
                    break;
                case "sunday":
                    days.Add(7);
                    break;
                default:
                    return false;
            }
        }

        weekdays = days.Select(day => WeekdayNames[day - 1]).ToArray();
        return true;
    }

    private static bool TryFlag(
        IReadOnlyDictionary<string, string> query, string name, bool fallback, out bool value)
    {
        value = fallback;
        if (!query.TryGetValue(name, out var raw) || raw.Length == 0)
        {
            return true;
        }

        switch (raw.Trim().ToLowerInvariant())
        {
            case "1" or "true" or "yes" or "on":
                value = true;
                return true;
            case "0" or "false" or "no" or "off":
                value = false;
                return true;
            default:
                return false;
        }
    }

    private static bool TryVin(
        IReadOnlyDictionary<string, string> query, out string? vin)
    {
        vin = null;
        if (!query.TryGetValue("vin", out var raw))
        {
            return true;
        }

        return TryVinValue(raw, out vin);
    }

    private static bool TryVinValue(string raw, out string? vin)
    {
        vin = null;
        var text = raw.Trim();
        if (text.Length is < 1 or > 64 || text.Any(char.IsControl))
        {
            return false;
        }

        vin = text;
        return true;
    }

    private static bool TryRequiredText(
        IReadOnlyDictionary<string, string> query, string name, int maximum,
        out string value)
    {
        value = string.Empty;
        var text = Value(query, name);
        if (text is null || string.IsNullOrWhiteSpace(text) || text.Length > maximum
            || text.Any(char.IsControl))
        {
            return false;
        }

        value = text;
        return true;
    }

    private static bool TryOptionalText(
        IReadOnlyDictionary<string, string> query, string name, int maximum,
        out string? value)
    {
        value = null;
        var text = Value(query, name);
        if (text is null)
        {
            return true;
        }

        if (string.IsNullOrWhiteSpace(text) || text.Length > maximum || text.Any(char.IsControl))
        {
            return false;
        }

        value = text;
        return true;
    }

    private static bool Only(IReadOnlyDictionary<string, string> query, params string[] names)
    {
        foreach (var key in query.Keys)
        {
            if (!names.Any(name => string.Equals(name, key, StringComparison.OrdinalIgnoreCase)))
            {
                return false;
            }
        }

        return true;
    }

    private static bool HasValidEscapes(string text)
    {
        for (var index = 0; index < text.Length; index++)
        {
            if (text[index] != '%')
            {
                continue;
            }

            if (index + 2 >= text.Length
                || !Uri.IsHexDigit(text[index + 1])
                || !Uri.IsHexDigit(text[index + 2]))
            {
                return false;
            }

            index += 2;
        }

        return true;
    }

    private static string? Value(IReadOnlyDictionary<string, string> query, string name) =>
        query.TryGetValue(name, out var value) && value.Length > 0 ? value : null;

    private static bool TryInt(string? text, out int value)
    {
        value = 0;
        return text is not null
            && int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
    }

    private static T Clamp<T>(T value, T minimum, T maximum) where T : IComparable<T> =>
        value.CompareTo(minimum) < 0 ? minimum : value.CompareTo(maximum) > 0 ? maximum : value;
}
