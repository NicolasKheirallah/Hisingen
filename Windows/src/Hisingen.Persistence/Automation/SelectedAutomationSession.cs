using Hisingen.Persistence.Commands;
using Hisingen.Persistence.Trips;
using Hisingen.Domain;

namespace Hisingen.Persistence.Automation;

public static class SelectedAutomationSession
{
    /// <summary>
    /// Builds the selected car's live snapshot. <paramref name="grantedCommands"/> lets the shell
    /// prove grants per command rather than with one account-wide flag; when it is absent the
    /// legacy whole-account grant behavior is kept. The optional per-vehicle maps let a fleet
    /// broadcast carry an entry for each visible car. A non-selected car without both entries is
    /// denied instead of borrowing the selected car's capability.
    /// </summary>
    public static AutomationCapabilitySnapshot Create(TripHistoryScope selected, TripHistoryScope? observedScope,
        IReadOnlySet<CommandCase> supported, DateTimeOffset observedAt, DateTimeOffset now,
        bool automationEnabled, bool remoteConsent, bool hasGrant, bool ownerRequired,
        ResolvedHomeTimeZone? homeTimeZone = null,
        IReadOnlySet<CommandCase>? grantedCommands = null,
        IReadOnlyDictionary<string, IReadOnlySet<CommandCase>>? perVehicleCapabilities = null,
        IReadOnlyDictionary<string, IReadOnlySet<CommandCase>>? perVehicleGrants = null)
    {
        ArgumentNullException.ThrowIfNull(selected);
        ArgumentNullException.ThrowIfNull(supported);
        var fresh = selected == observedScope && observedAt != default && observedAt <= now
            && now - observedAt < TimeSpan.FromMinutes(15);
        var usable = fresh && remoteConsent;
        var commands = usable && (grantedCommands is not null || hasGrant)
            ? supported.ToHashSet()
            : [];
        var grants = grantedCommands is not null
            ? (usable ? grantedCommands.ToHashSet() : [])
            : commands;

        var capabilitiesByVin = new Dictionary<string, IReadOnlySet<string>>(StringComparer.OrdinalIgnoreCase);
        if (perVehicleCapabilities is not null)
        {
            foreach (var (vin, capabilities) in perVehicleCapabilities)
            {
                capabilitiesByVin[vin.ToUpperInvariant()] = capabilities
                    .Select(command => command.ToString())
                    .ToHashSet(StringComparer.Ordinal);
            }
        }

        var grantsByVin = new Dictionary<string, IReadOnlySet<CommandCase>>(StringComparer.OrdinalIgnoreCase);
        if (perVehicleGrants is not null)
        {
            foreach (var (vin, vehicleGrants) in perVehicleGrants)
            {
                grantsByVin[vin.ToUpperInvariant()] = vehicleGrants.ToHashSet();
            }
        }

        return new AutomationCapabilitySnapshot
        {
            Authorized = automationEnabled && remoteConsent && fresh
                && (grantedCommands is not null || hasGrant),
            OwnerVerificationRequiredForEveryCommand = ownerRequired,
            ActiveTarget = AutomationTarget.Create(selected.Provider, selected.AccountId, selected.Vin),
            Capabilities = commands.Select(command => command.ToString()).ToHashSet(StringComparer.Ordinal),
            GrantedCommands = grants,
            PerVehicleCapabilities = capabilitiesByVin,
            PerVehicleGrants = grantsByVin,
            ObservedAt = fresh ? observedAt : default,
            HomeTimeZone = homeTimeZone ?? ResolvedHomeTimeZone.Local
        };
    }

    public static bool TargetsSelected(AutomationRule rule, TripHistoryScope selected)
    {
        var target = rule.Target;
        return rule.Kind is not (AutomationRuleKind.Broadcast or AutomationRuleKind.RecurringReport)
            && (target.IsEmpty || (target.IsValid
            && string.Equals(target.Provider, selected.Provider, StringComparison.OrdinalIgnoreCase)
            && string.Equals(target.AccountId, selected.AccountId, StringComparison.Ordinal)
            && string.Equals(target.Vin, selected.Vin, StringComparison.OrdinalIgnoreCase)));
    }
}
