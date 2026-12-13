using Hisingen.Persistence.Automation;
using Hisingen.Persistence.Commands;
using Hisingen.Persistence.Trips;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class SelectedAutomationSessionTests
{
    private static readonly TripHistoryScope Car = new("polestar", "account", "VIN1");
    private static readonly DateTimeOffset Now = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly IReadOnlySet<CommandCase> Supported = new HashSet<CommandCase> { CommandCase.Lock };

    [TestMethod]
    public void RequiresCurrentVehicleFreshCapabilitiesConsentAndGrant()
    {
        AutomationCapabilitySnapshot Make(TripHistoryScope? observed, DateTimeOffset at,
            bool automation = true, bool consent = true, bool grant = true) =>
            SelectedAutomationSession.Create(Car, observed, Supported, at, Now, automation, consent, grant, false);

        var target = AutomationTarget.Create(Car.Provider, Car.AccountId, Car.Vin);
        Assert.IsTrue(Make(Car, Now).Allows(target, CommandCase.Lock));
        Assert.IsFalse(Make(new TripHistoryScope("polestar", "account", "VIN2"), Now).Allows(target, CommandCase.Lock));
        Assert.IsFalse(Make(Car, Now.AddMinutes(-15)).Allows(target, CommandCase.Lock));
        Assert.IsFalse(Make(Car, Now.AddSeconds(1)).Allows(target, CommandCase.Lock));
        Assert.IsFalse(Make(Car, Now, automation: false).Allows(target, CommandCase.Lock));
        Assert.IsFalse(Make(Car, Now, consent: false).Allows(target, CommandCase.Lock));
        Assert.IsFalse(Make(Car, Now, grant: false).Allows(target, CommandCase.Lock));
        Assert.IsFalse(Make(Car, Now).Allows(target, CommandCase.Unlock));
    }

    [TestMethod]
    public void AProfileFromAnotherProviderOrAccountDeniesEverything()
    {
        var target = AutomationTarget.Create(Car.Provider, Car.AccountId, Car.Vin);
        foreach (var observed in new[]
        {
            new TripHistoryScope("volvo", "account", "VIN1"),
            new TripHistoryScope("polestar", "other", "VIN1")
        })
        {
            var snapshot = SelectedAutomationSession.Create(
                Car, observed, Supported, Now, Now, true, true, true, false);
            Assert.IsFalse(snapshot.Authorized);
            Assert.IsEmpty(snapshot.Capabilities);
            Assert.IsEmpty(snapshot.GrantedCommands);
            Assert.AreEqual(default, snapshot.ObservedAt);
            Assert.IsFalse(snapshot.Allows(target, CommandCase.Lock));
        }
    }

    [TestMethod]
    public void FreshnessWindowIncludesFourteenMinutesAndExcludesFifteen()
    {
        var target = AutomationTarget.Create(Car.Provider, Car.AccountId, Car.Vin);
        Assert.IsTrue(SelectedAutomationSession.Create(
            Car, Car, Supported, Now.AddMinutes(-14).AddSeconds(59), Now, true, true, true, false)
            .Allows(target, CommandCase.Lock));
        Assert.IsFalse(SelectedAutomationSession.Create(
            Car, Car, Supported, Now.AddMinutes(-15), Now, true, true, true, false)
            .Allows(target, CommandCase.Lock));
    }

    [TestMethod]
    public void PerVehicleMapsAdmitOnlyACarWithItsOwnCapabilityAndGrant()
    {
        var second = new TripHistoryScope("polestar", "account-2", "VIN2");
        var secondTarget = AutomationTarget.Create(second.Provider, second.AccountId, second.Vin);
        IReadOnlySet<CommandCase> lockOnly = new HashSet<CommandCase> { CommandCase.Lock };
        AutomationCapabilitySnapshot Make(
            IReadOnlyDictionary<string, IReadOnlySet<CommandCase>>? capabilities,
            IReadOnlyDictionary<string, IReadOnlySet<CommandCase>>? grants) =>
            SelectedAutomationSession.Create(
                Car, Car, Supported, Now, Now, true, true, true, false, null, lockOnly,
                capabilities, grants);

        var proven = Make(
            new Dictionary<string, IReadOnlySet<CommandCase>>(StringComparer.OrdinalIgnoreCase)
            {
                [Car.Vin] = lockOnly,
                [second.Vin] = lockOnly
            },
            new Dictionary<string, IReadOnlySet<CommandCase>>(StringComparer.OrdinalIgnoreCase)
            {
                [Car.Vin] = lockOnly,
                [second.Vin] = lockOnly
            });
        Assert.IsTrue(proven.Allows(secondTarget, CommandCase.Lock));

        var unprovenCapability = Make(
            new Dictionary<string, IReadOnlySet<CommandCase>>(StringComparer.OrdinalIgnoreCase)
            {
                [second.Vin] = new HashSet<CommandCase>()
            },
            new Dictionary<string, IReadOnlySet<CommandCase>>(StringComparer.OrdinalIgnoreCase)
            {
                [second.Vin] = lockOnly
            });
        Assert.AreEqual(AutomationAccessDenial.MissingCapabilities,
            unprovenCapability.DenialFor(secondTarget, CommandCase.Lock));

        var missingCapability = Make(
            new Dictionary<string, IReadOnlySet<CommandCase>>(StringComparer.OrdinalIgnoreCase)
            {
                [second.Vin] = new HashSet<CommandCase> { CommandCase.CloseWindows }
            },
            new Dictionary<string, IReadOnlySet<CommandCase>>(StringComparer.OrdinalIgnoreCase)
            {
                [second.Vin] = lockOnly
            });
        Assert.AreEqual(AutomationAccessDenial.MissingCommandCapability,
            missingCapability.DenialFor(secondTarget, CommandCase.Lock));

        var noCapabilityMap = Make(
            new Dictionary<string, IReadOnlySet<CommandCase>>(StringComparer.OrdinalIgnoreCase),
            new Dictionary<string, IReadOnlySet<CommandCase>>(StringComparer.OrdinalIgnoreCase)
            {
                [second.Vin] = lockOnly
            });
        Assert.AreEqual(AutomationAccessDenial.MissingCapabilities,
            noCapabilityMap.DenialFor(secondTarget, CommandCase.Lock));

        var unprovenGrant = Make(
            new Dictionary<string, IReadOnlySet<CommandCase>>(StringComparer.OrdinalIgnoreCase)
            {
                [second.Vin] = lockOnly
            },
            new Dictionary<string, IReadOnlySet<CommandCase>>(StringComparer.OrdinalIgnoreCase)
            {
                [second.Vin] = new HashSet<CommandCase>()
            });
        Assert.AreEqual(AutomationAccessDenial.MissingGrant,
            unprovenGrant.DenialFor(secondTarget, CommandCase.Lock));

        var missingGrant = Make(
            new Dictionary<string, IReadOnlySet<CommandCase>>(StringComparer.OrdinalIgnoreCase)
            {
                [second.Vin] = lockOnly
            },
            new Dictionary<string, IReadOnlySet<CommandCase>>(StringComparer.OrdinalIgnoreCase)
            {
                [second.Vin] = new HashSet<CommandCase> { CommandCase.CloseWindows }
            });
        Assert.AreEqual(AutomationAccessDenial.MissingCommandGrant,
            missingGrant.DenialFor(secondTarget, CommandCase.Lock));
    }

    [TestMethod]
    public void OnlyRulesForTheSelectedCarMayUseItsCapabilities()
    {
        Assert.IsTrue(SelectedAutomationSession.TargetsSelected(new AutomationRule(), Car));
        Assert.IsTrue(SelectedAutomationSession.TargetsSelected(new AutomationRule
        {
            Target = AutomationTarget.Create("polestar", "account", "vin1")
        }, Car));
        Assert.IsFalse(SelectedAutomationSession.TargetsSelected(new AutomationRule
        {
            Target = AutomationTarget.Create("polestar", "other", "VIN1")
        }, Car));
        Assert.IsFalse(SelectedAutomationSession.TargetsSelected(new AutomationRule
        {
            Kind = AutomationRuleKind.Broadcast
        }, Car));
    }
}
