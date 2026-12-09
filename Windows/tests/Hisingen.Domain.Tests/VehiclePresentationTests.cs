using Hisingen.Domain;

namespace Hisingen.Domain.Tests;

[TestClass]
public sealed class VehiclePresentationTests
{
    [TestMethod]
    public void EveryFormatUsesItsFirstAvailableValue()
    {
        Assert.AreEqual("My car", Title(VehicleLabelFormat.Nickname, nick: "My car", reg: "ABC 123"));
        Assert.AreEqual("ABC 123", Title(VehicleLabelFormat.Registration, nick: "My car", reg: "ABC 123"));
        Assert.AreEqual("Polestar 3 · 2025", Title(VehicleLabelFormat.ModelAndYear, nick: "My car", reg: "ABC 123"));
        Assert.AreEqual("Polestar 3", Title(VehicleLabelFormat.ModelOnly, nick: "My car", reg: "ABC 123"));
        Assert.AreEqual("My car (ABC 123)",
            Title(VehicleLabelFormat.NicknameAndRegistration, nick: "My car", reg: "ABC 123"));
        Assert.AreEqual("ABC 123 · Polestar 3",
            Title(VehicleLabelFormat.RegistrationAndModel, nick: "My car", reg: "ABC 123"));
    }

    [TestMethod]
    public void AMissingPreferredValueFallsThroughAndTheBrandIsLast()
    {
        Assert.AreEqual("Polestar 3 · 2025",
            Title(VehicleLabelFormat.Nickname, nick: null, reg: null));
        Assert.AreEqual("Polestar",
            VehiclePresentation.Title(VehicleLabelFormat.Nickname, null, null, null, null, "Polestar", false));
    }

    [TestMethod]
    public void RedactionReturnsTheModelAndNeverThePlate()
    {
        var title = Title(VehicleLabelFormat.Registration, nick: "My car", reg: "ABC 123", redacted: true);
        Assert.AreEqual("Polestar 3", title);
        Assert.IsNull(VehiclePresentation.RegistrationBadge(title, "ABC 123", redacted: true));
    }

    [TestMethod]
    public void ABadgeIsDroppedWhenTheTitleAlreadyShowsIt()
    {
        Assert.IsNull(VehiclePresentation.ModelBadge("Polestar 3 · 2025", "Polestar 3", "2025"));
        Assert.AreEqual("Polestar 3 · 2025",
            VehiclePresentation.ModelBadge("My car", "Polestar 3", "2025"));
        Assert.IsNull(VehiclePresentation.RegistrationBadge("ABC 123", "ABC 123", redacted: false));
        Assert.AreEqual("ABC 123",
            VehiclePresentation.RegistrationBadge("My car", "ABC 123", redacted: false));
    }

    [TestMethod]
    public void UnknownStoredSpellingsFallBackToTheShippedFormat()
    {
        Assert.AreEqual(VehicleLabelFormat.ModelAndYear,
            VehiclePresentation.ParseLabelFormat("later-format"));
        Assert.AreEqual(VehicleLabelFormat.RegistrationAndModel,
            VehiclePresentation.ParseLabelFormat("registration-and-model"));
    }

    private static string Title(
        VehicleLabelFormat format,
        string? nick = null,
        string? reg = null,
        bool redacted = false) =>
        VehiclePresentation.Title(
            format, nick, reg, "Polestar 3", "2025", "Polestar", redacted);
}
