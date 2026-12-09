namespace Hisingen.Domain;

/// <summary>The vehicle commands a navigation link may name. The set matches controls the shell already gates.</summary>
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
    HonkAndFlash
}

/// <summary>
/// P1-12: parses only the fixed <c>hisingen://command/&lt;verb&gt;</c> shape. A URL carries no
/// VIN, owner confirmation or command value, so it can only select one of the already-offered
/// intents; the shared authority still decides whether anything may be sent.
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
