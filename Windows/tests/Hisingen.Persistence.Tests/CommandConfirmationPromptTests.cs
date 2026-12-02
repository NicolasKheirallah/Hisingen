using Hisingen.Persistence.Commands;
using Hisingen.Persistence.Trips;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class CommandConfirmationPromptTests
{
    private static readonly TripHistoryScope Vehicle = new("volvo", "account-1", "WVWZZZ1JZXW000001");

    [TestMethod]
    public void PromptNamesTheCommandAndMasksTheVin()
    {
        var authority = new CommandAuthority();
        authority.Select(Vehicle.Provider, Vehicle.AccountId, Vehicle.Vin);
        var request = new CommandRequest(CommandCase.Unlock, Vehicle,
            new Dictionary<string, string>(), "remoteCommands", "Unlock", true);

        var confirmation = authority.ConfirmationFor(request);

        Assert.AreEqual("Unlock", confirmation.CommandName);
        Assert.AreEqual("0001", confirmation.VinSuffix);
        Assert.AreEqual("Confirm Unlock for vehicle ending in 0001.", confirmation.PromptText);
        Assert.IsFalse(confirmation.PromptText.Contains(Vehicle.Vin, StringComparison.Ordinal));
        Assert.IsFalse(confirmation.VehicleDisplay.Contains(Vehicle.Vin, StringComparison.Ordinal));
    }

    [TestMethod]
    public void LocalizedTemplatesKeepTheMaskedSuffix()
    {
        var vehicle = CommandConfirmationRequest.DescribeVehicle(
            "  wvwzzz1jzxw000001  ", "bil med registrering {0}");
        var prompt = CommandConfirmationRequest.ComposePrompt("Lås upp", vehicle, "Bekräfta {0} för {1}.");

        Assert.AreEqual("bil med registrering 0001", vehicle);
        Assert.AreEqual("Bekräfta Lås upp för bil med registrering 0001.", prompt);
        Assert.IsFalse(prompt.Contains("WVWZZZ1JZXW000001", StringComparison.Ordinal));
    }

    [TestMethod]
    public void ShortVinsCannotExposeMoreThanFourCharacters()
    {
        Assert.AreEqual("AB12", CommandConfirmationRequest.SuffixOf("  ab12  "));
        Assert.AreEqual("AB12", CommandConfirmationRequest.SuffixOf("AB12"));
        Assert.AreEqual("Confirm Lock for vehicle ending in AB12.",
            CommandConfirmationRequest.ComposePrompt("Lock",
                CommandConfirmationRequest.DescribeVehicle("AB12")));
    }
}
