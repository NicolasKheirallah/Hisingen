using System.Globalization;
using Hisingen.Domain;
using Hisingen.Persistence.Commands;

namespace Hisingen.App.Platform;

/// <summary>One parsed link as a request the shared command path already understands.</summary>
public sealed record RemoteCommandLink(
    CommandCase Command,
    NowQuickControl Control,
    IReadOnlyDictionary<string, string> Parameters);

/// <summary>
/// Maps the typed shell link onto a command case and its parameter schema. This is translation
/// only: the authority still checks consent, capability, grant, cooldown and parameters.
/// </summary>
public static class CommandDeepLinkMapping
{
    public static bool TryMap(
        ShellDeepLink link, double defaultClimateTemperature, out RemoteCommandLink mapped)
    {
        ArgumentNullException.ThrowIfNull(link);
        mapped = null!;
        if (link.Command is not { } command)
        {
            return false;
        }

        var parameters = new Dictionary<string, string>(StringComparer.Ordinal);
        CommandCase target;
        NowQuickControl control;
        switch (command)
        {
            case CommandDeepLinkCommand.Lock:
                target = CommandCase.Lock;
                control = NowQuickControl.Locks;
                break;
            case CommandDeepLinkCommand.LockReducedGuard:
                target = CommandCase.LockReducedGuard;
                control = NowQuickControl.Locks;
                break;
            case CommandDeepLinkCommand.Unlock:
                target = CommandCase.Unlock;
                control = NowQuickControl.Locks;
                break;
            case CommandDeepLinkCommand.UnlockTrunk:
                target = CommandCase.UnlockTrunk;
                control = NowQuickControl.Tailgate;
                break;
            case CommandDeepLinkCommand.OpenTailgate:
                target = CommandCase.OpenTailgate;
                control = NowQuickControl.Tailgate;
                break;
            case CommandDeepLinkCommand.CloseTailgate:
                target = CommandCase.CloseTailgate;
                control = NowQuickControl.Tailgate;
                break;
            case CommandDeepLinkCommand.OpenWindows:
                target = CommandCase.OpenWindows;
                control = NowQuickControl.Windows;
                break;
            case CommandDeepLinkCommand.CloseWindows:
                target = CommandCase.CloseWindows;
                control = NowQuickControl.Windows;
                break;
            case CommandDeepLinkCommand.FlashLights:
                target = CommandCase.FlashLights;
                control = NowQuickControl.Locate;
                break;
            case CommandDeepLinkCommand.HonkAndFlash:
                target = CommandCase.HonkAndFlash;
                control = NowQuickControl.Locate;
                break;
            case CommandDeepLinkCommand.HonkHorn:
                target = CommandCase.HonkHorn;
                control = NowQuickControl.Locate;
                break;
            case CommandDeepLinkCommand.StartClimate:
                target = CommandCase.StartClimate;
                control = NowQuickControl.Climate;
                parameters["temperature"] = (link.TemperatureCelsius ?? defaultClimateTemperature)
                    .ToString("0.#", CultureInfo.InvariantCulture);
                break;
            case CommandDeepLinkCommand.StopClimate:
                target = CommandCase.StopClimate;
                control = NowQuickControl.Climate;
                break;
            case CommandDeepLinkCommand.StartPreCleaning:
                target = CommandCase.StartPreCleaning;
                control = NowQuickControl.AirCleaning;
                break;
            case CommandDeepLinkCommand.StopPreCleaning:
                target = CommandCase.StopPreCleaning;
                control = NowQuickControl.AirCleaning;
                break;
            case CommandDeepLinkCommand.StartCharging:
                target = CommandCase.StartChargingOverride;
                control = NowQuickControl.Charging;
                break;
            case CommandDeepLinkCommand.StopCharging:
                target = CommandCase.StopChargingOverride;
                control = NowQuickControl.Charging;
                break;
            case CommandDeepLinkCommand.SetAmpLimit:
                if (link.Amperes is not { } amperes)
                {
                    return false;
                }

                target = CommandCase.SetAmpLimit;
                control = NowQuickControl.CurrentLimit;
                parameters["amps"] = amperes.ToString(CultureInfo.InvariantCulture);
                break;
            case CommandDeepLinkCommand.SetChargeTarget:
                target = CommandCase.SetChargeTarget;
                control = NowQuickControl.ChargeLimit;
                parameters["percent"] = (link.Percent ?? 80).ToString(CultureInfo.InvariantCulture);
                break;
            case CommandDeepLinkCommand.ScheduleOta:
                if (link.DelayMinutes is not { } delay)
                {
                    return false;
                }

                target = CommandCase.ScheduleOta;
                control = NowQuickControl.Charging;
                parameters["minutes"] = delay.ToString(CultureInfo.InvariantCulture);
                break;
            case CommandDeepLinkCommand.InstallOtaNow:
                target = CommandCase.InstallOtaNow;
                control = NowQuickControl.Charging;
                break;
            case CommandDeepLinkCommand.CancelOta:
                target = CommandCase.CancelOta;
                control = NowQuickControl.Charging;
                break;
            case CommandDeepLinkCommand.StartEngine:
                target = CommandCase.StartEngine;
                control = NowQuickControl.Climate;
                parameters["minutes"] = (link.RuntimeMinutes ?? 15).ToString(CultureInfo.InvariantCulture);
                break;
            case CommandDeepLinkCommand.StopEngine:
                target = CommandCase.StopEngine;
                control = NowQuickControl.Climate;
                break;
            case CommandDeepLinkCommand.SetChargeTimer:
                target = CommandCase.SetGlobalChargeTimer;
                control = NowQuickControl.Charging;
                if (!AddTimer(link.Timer, parameters, includeId: false, link.Id))
                {
                    return false;
                }

                break;
            case CommandDeepLinkCommand.SetClimateTimer:
                target = CommandCase.SetClimateTimer;
                control = NowQuickControl.Climate;
                if (!AddTimer(link.Timer, parameters, includeId: true, link.Id))
                {
                    return false;
                }

                break;
            case CommandDeepLinkCommand.DeleteClimateTimer:
                if (string.IsNullOrWhiteSpace(link.Id))
                {
                    return false;
                }

                target = CommandCase.DeleteClimateTimer;
                control = NowQuickControl.Climate;
                parameters["id"] = link.Id!;
                break;
            case CommandDeepLinkCommand.CreateChargeLocation:
                if (string.IsNullOrWhiteSpace(link.Alias))
                {
                    return false;
                }

                target = CommandCase.CreateChargeLocationAtCar;
                control = NowQuickControl.Charging;
                parameters["alias"] = link.Alias!;
                parameters["amps"] = (link.Amperes ?? 6).ToString(CultureInfo.InvariantCulture);
                parameters["soc"] = (link.Percent ?? 40).ToString(CultureInfo.InvariantCulture);
                parameters["optimisedCharging"] = link.Enabled == false ? "false" : "true";
                break;
            case CommandDeepLinkCommand.UpdateChargeLocationAlias:
                if (string.IsNullOrWhiteSpace(link.Id) || string.IsNullOrWhiteSpace(link.Alias))
                {
                    return false;
                }

                target = CommandCase.UpdateChargeLocationAlias;
                control = NowQuickControl.Charging;
                parameters["id"] = link.Id!;
                parameters["alias"] = link.Alias!;
                break;
            case CommandDeepLinkCommand.UpdateChargeLocationAmpLimit:
                if (string.IsNullOrWhiteSpace(link.Id) || link.Amperes is not { } locationAmperes)
                {
                    return false;
                }

                target = CommandCase.UpdateChargeLocationAmpLimit;
                control = NowQuickControl.Charging;
                parameters["id"] = link.Id!;
                parameters["amps"] = locationAmperes.ToString(CultureInfo.InvariantCulture);
                break;
            case CommandDeepLinkCommand.UpdateChargeLocationMinimumSoc:
                if (string.IsNullOrWhiteSpace(link.Id) || link.Percent is not { } locationPercent)
                {
                    return false;
                }

                target = CommandCase.UpdateChargeLocationMinimumSoc;
                control = NowQuickControl.Charging;
                parameters["id"] = link.Id!;
                parameters["percent"] = locationPercent.ToString(CultureInfo.InvariantCulture);
                break;
            case CommandDeepLinkCommand.SetChargeLocationOptimisedCharging:
                if (string.IsNullOrWhiteSpace(link.Id))
                {
                    return false;
                }

                target = CommandCase.SetChargeLocationOptimisedCharging;
                control = NowQuickControl.Charging;
                parameters["id"] = link.Id!;
                parameters["enabled"] = link.Enabled == false ? "false" : "true";
                break;
            case CommandDeepLinkCommand.DeleteChargeLocation:
                if (string.IsNullOrWhiteSpace(link.Id))
                {
                    return false;
                }

                target = CommandCase.DeleteChargeLocation;
                control = NowQuickControl.Charging;
                parameters["id"] = link.Id!;
                break;
            default:
                return false;
        }

        mapped = new RemoteCommandLink(target, control, parameters);
        return true;
    }

    private static bool AddTimer(
        ShellTimer? timer, Dictionary<string, string> parameters, bool includeId, string? id)
    {
        if (timer is null)
        {
            return false;
        }

        parameters["hour"] = timer.StartHour.ToString(CultureInfo.InvariantCulture);
        parameters["minute"] = timer.StartMinute.ToString(CultureInfo.InvariantCulture);
        parameters["start"] = timer.StartText;
        parameters["stop"] = timer.StopText;
        parameters["active"] = timer.Active ? "true" : "false";
        if (timer.Weekdays.Count > 0)
        {
            parameters["weekdays"] = string.Join(",", timer.Weekdays);
        }

        if (includeId && !string.IsNullOrWhiteSpace(id))
        {
            parameters["id"] = id;
        }

        return true;
    }
}
