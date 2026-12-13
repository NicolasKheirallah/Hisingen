using Hisingen.Domain;

namespace Hisingen.Persistence.Commands;

public static class CommandFeature
{
    public static AppFeature? For(CommandCase command) => command switch
    {
        CommandCase.StartClimate or CommandCase.StopClimate or CommandCase.StartEngine or CommandCase.StopEngine => AppFeature.RemoteClimate,
        CommandCase.StartPreCleaning or CommandCase.StopPreCleaning => AppFeature.RemotePreCleaning,
        CommandCase.Lock or CommandCase.LockReducedGuard or CommandCase.Unlock or CommandCase.UnlockTrunk
            or CommandCase.OpenTailgate or CommandCase.CloseTailgate => AppFeature.RemoteLocks,
        CommandCase.OpenWindows or CommandCase.CloseWindows => AppFeature.RemoteWindows,
        CommandCase.FlashLights or CommandCase.HonkAndFlash or CommandCase.HonkHorn => AppFeature.RemoteHonkFlash,
        CommandCase.SetChargeTarget or CommandCase.SetAmpLimit or CommandCase.StartChargingOverride
            or CommandCase.StopChargingOverride or CommandCase.CreateChargeLocationAtCar
            or CommandCase.UpdateChargeLocationAlias or CommandCase.UpdateChargeLocationAmpLimit
            or CommandCase.UpdateChargeLocationMinimumSoc
            or CommandCase.SetChargeLocationOptimisedCharging or CommandCase.DeleteChargeLocation
            => AppFeature.RemoteCharging,
        CommandCase.SetGlobalChargeTimer or CommandCase.SetClimateTimer or CommandCase.DeleteClimateTimer
            => AppFeature.RemoteSchedules,
        CommandCase.ScheduleOta or CommandCase.InstallOtaNow or CommandCase.CancelOta => AppFeature.RemoteOta,
        _ => null
    };
}
