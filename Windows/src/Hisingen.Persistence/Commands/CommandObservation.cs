using System.Globalization;
using Hisingen.Domain;
using Hisingen.Persistence.Providers;
using Hisingen.Persistence.Refresh;

namespace Hisingen.Persistence.Commands;

/// <summary>What the card that sent a command should now say about it.</summary>
public enum CommandSettlement
{
    /// <summary>Still inside the confirmation window with no proof yet.</summary>
    Awaiting,
    Confirmed,
    /// <summary>The window closed without the car showing the requested effect.</summary>
    Unconfirmed
}

/// <summary>
/// Which readings prove which commands. It mirrors the macOS command descriptors: a command with
/// no entry here cannot be confirmed from the car, so it must never be shown as awaiting proof.
/// </summary>
public static class CommandObservation
{
    private const string LocksReportedAt = "locksReportedAtUnixSeconds";
    private const string TailgateLocked = "tailgateLocked";
    public static readonly TimeSpan ConfirmationInitialPollDelay = TimeSpan.FromSeconds(2);
    public static readonly TimeSpan ConfirmationPollInterval = TimeSpan.FromSeconds(3);

    private static readonly string[] SideWindows =
        ["frontLeftWindow", "frontRightWindow", "rearLeftWindow", "rearRightWindow"];

    public static bool CanObserve(CommandCase command) => command is
        CommandCase.Lock or CommandCase.Unlock or CommandCase.StartClimate or CommandCase.StopClimate
        or CommandCase.OpenTailgate or CommandCase.CloseTailgate or CommandCase.OpenWindows
        or CommandCase.CloseWindows or CommandCase.StartPreCleaning or CommandCase.StopPreCleaning
        or CommandCase.SetChargeTarget or CommandCase.SetAmpLimit or CommandCase.StartChargingOverride
        or CommandCase.StopChargingOverride or CommandCase.UnlockTrunk or CommandCase.HonkAndFlash;

    /// <summary>
    /// A regular refresh cadence resumes when no observable receipt remains inside its window.
    /// </summary>
    public static TimeSpan? ConfirmationPollDelay(
        IEnumerable<CommandReceiptRecord> receipts, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(receipts);
        return receipts.Any(receipt =>
            CanObserve(receipt.Command) && Settlement(receipt, now) == CommandSettlement.Awaiting)
            ? ConfirmationPollInterval
            : null;
    }

    /// <summary>The value a limit command asked for, which its proof has to match.</summary>
    public static int? RequestedValue(CommandCase command, IReadOnlyDictionary<string, string>? parameters)
    {
        var name = command switch
        {
            CommandCase.SetChargeTarget => "percent",
            CommandCase.SetAmpLimit => "amps",
            _ => null
        };
        return name is not null && parameters is not null && parameters.TryGetValue(name, out var text)
            && int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value)
                ? value
                : null;
    }

    /// <summary>
    /// The instant of the reading that proves the receipt, or null when this reading does not.
    /// Locks, climate and openings need the car's own report time after the command. The rest
    /// carry no report time, so a fetch made after the command that shows the effect counts.
    /// Honk &amp; Flash is momentary and no reading field records it: only a provider stage of
    /// Completed proves it, stamped by the fetch that observed that stage. Accepted or merely
    /// delivered receipts are never promoted by a fetch alone.
    /// </summary>
    public static DateTimeOffset? ProofTime(CommandReceiptRecord receipt, ReadingSnapshot reading)
    {
        ArgumentNullException.ThrowIfNull(receipt);
        if (receipt.Command is CommandCase.OpenWindows or CommandCase.CloseWindows)
        {
            var expected = receipt.Command == CommandCase.OpenWindows
                ? DomainOpeningState.Open : DomainOpeningState.Closed;
            var proof = SideWindows.Select(window => ReportTime(reading, NowTelemetry.OpeningReportedAt(window)))
                .ToArray();
            return AllWindows(reading, expected) && proof.All(at => at > receipt.IssuedAt)
                ? proof.Min() : null;
        }

        var (matches, timestampKey) = receipt.Command switch
        {
            CommandCase.Lock => (NowTelemetry.Flag(reading, NowTelemetry.Locked) == true, LocksReportedAt),
            CommandCase.Unlock => (NowTelemetry.Flag(reading, NowTelemetry.Locked) == false, LocksReportedAt),
            CommandCase.StartClimate => (NowTelemetry.Flag(reading, TraySignals.ClimateActiveKey) == true,
                NowTelemetry.ClimateReportedAt),
            CommandCase.StopClimate => (NowTelemetry.Flag(reading, TraySignals.ClimateActiveKey) == false,
                NowTelemetry.ClimateReportedAt),
            CommandCase.OpenTailgate => (NowTelemetry.Opening(reading, "tailgate")
                is DomainOpeningState.Open or DomainOpeningState.Ajar, NowTelemetry.OpeningReportedAt("tailgate")),
            CommandCase.CloseTailgate => (NowTelemetry.Opening(reading, "tailgate") == DomainOpeningState.Closed,
                NowTelemetry.OpeningReportedAt("tailgate")),
            CommandCase.StartPreCleaning => (NowTelemetry.Flag(reading, NowTelemetry.Cleaning) == true, null),
            CommandCase.StopPreCleaning => (NowTelemetry.Flag(reading, NowTelemetry.Cleaning) == false, null),
            CommandCase.SetChargeTarget => (Equals(reading, VolvoProvider.TargetChargeLevelKey,
                receipt.RequestedValue), null),
            CommandCase.SetAmpLimit => (Equals(reading, VolvoProvider.ChargingCurrentLimitKey,
                receipt.RequestedValue), null),
            CommandCase.StartChargingOverride => (VehicleReadouts.ChargingStateOf(reading)
                is DomainChargingState.Charging or DomainChargingState.SmartCharging, (string?)null),
            CommandCase.StopChargingOverride => (StopChargingOverrideMatches(reading), null),
            CommandCase.UnlockTrunk => (TrunkIsUnlocked(reading), LocksReportedAt),
            CommandCase.HonkAndFlash => (receipt.ProviderStage == ProviderCommandStage.Completed, null),
            _ => (false, (string?)null)
        };
        if (!matches)
        {
            return null;
        }

        var observed = timestampKey is null ? reading.FetchedAt : ReportTime(reading, timestampKey);
        return observed is { } at && at > receipt.IssuedAt ? at : null;
    }

    public static CommandSettlement Settlement(CommandReceiptRecord receipt, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(receipt);
        return receipt.State == CommandReceiptStatus.Confirmed ? CommandSettlement.Confirmed
            : receipt.State == CommandReceiptStatus.Expired || now >= receipt.ConfirmationDeadline
                ? CommandSettlement.Unconfirmed
                : CommandSettlement.Awaiting;
    }

    /// <summary>
    /// The audit label for a receipt. A command with no telemetry proof is acknowledged when the
    /// provider accepted it, matching the macOS coordinator; an observable command is never
    /// promoted past what the car reported.
    /// </summary>
    public static string AuditOutcome(CommandReceiptRecord receipt)
    {
        ArgumentNullException.ThrowIfNull(receipt);
        if (receipt.OutcomeUncertain)
        {
            return "Uncertain";
        }

        if (!CanObserve(receipt.Command))
        {
            return "Acknowledged";
        }

        return receipt.State switch
        {
            CommandReceiptStatus.Confirmed => "Confirmed",
            CommandReceiptStatus.Expired => "No observation",
            _ => receipt.ProviderStage switch
            {
                ProviderCommandStage.Accepted => "Accepted",
                ProviderCommandStage.Completed => "Completed",
                _ => "Delivered"
            }
        };
    }

    // Trunk-only unlock leaves central locking engaged, so the tailgate's own lock proves it;
    // a provider with no tailgate lock flag can only prove it by the tailgate standing open.
    private static bool TrunkIsUnlocked(ReadingSnapshot reading) =>
        NowTelemetry.Flag(reading, TailgateLocked) switch
        {
            false => true,
            true => false,
            _ => NowTelemetry.Opening(reading, "tailgate")
                is DomainOpeningState.Open or DomainOpeningState.Ajar
        };

    // A cleared override flag is the direct proof. Providers that never report the flag fall
    // back to a scheduled, paused or idle state — never the charging states that prove a start.
    private static bool StopChargingOverrideMatches(ReadingSnapshot reading) =>
        NowTelemetry.Flag(reading, NowTelemetry.ChargingOverride) switch
        {
            false => true,
            true => false,
            _ => VehicleReadouts.ChargingStateOf(reading)
                is DomainChargingState.Scheduled or DomainChargingState.Paused or DomainChargingState.Idle
        };

    private static bool AllWindows(ReadingSnapshot reading, DomainOpeningState expected) =>
        SideWindows.All(window => NowTelemetry.Opening(reading, window) == expected);

    private static bool Equals(ReadingSnapshot reading, string key, int? requested) =>
        requested is { } wanted && reading.Values.TryGetValue(key, out var value) && value == wanted;

    private static DateTimeOffset? ReportTime(ReadingSnapshot reading, string key) =>
        reading.Values.TryGetValue(key, out var value) && value is >= 0 and <= 253402300799
            ? DateTimeOffset.FromUnixTimeSeconds((long)value.Value)
            : null;
}
