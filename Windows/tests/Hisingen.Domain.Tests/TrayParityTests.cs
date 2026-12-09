using Hisingen.Domain;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Domain.Tests;

/// <summary>
/// P2-03, P2-02 and P2-14/P3-01: the tray's privacy gates, the persistent update notice and the
/// jump-list identity selection. Every input is a plain value; no shell handle is involved.
/// </summary>
[TestClass]
public sealed class TrayParityTests
{
    private static TrayIdentityActionInputs Inputs(
        string? vin = "YV1ABCDEF1234567",
        bool redact = false,
        bool location = true,
        double? latitude = 57.7089,
        double? longitude = 11.9746) =>
        new(vin, redact, location, latitude, longitude);

    [TestMethod]
    public void IdentityRowsOfferAllThreeWhenNothingIsWithheld()
    {
        CollectionAssert.AreEqual(
            new[]
            {
                TrayIdentityAction.CopyVin,
                TrayIdentityAction.OpenParkingInMaps,
                TrayIdentityAction.OpenHistory
            },
            TrayIdentityActions.Offered(Inputs()).ToArray());
    }

    [TestMethod]
    public void RedactionWithholdsTheVinAndTheCoordinatesButKeepsHistory()
    {
        var offered = TrayIdentityActions.Offered(Inputs(redact: true));

        CollectionAssert.AreEqual(
            new[] { TrayIdentityAction.OpenHistory }, offered.ToArray());
    }

    [TestMethod]
    public void MissingOrInvalidCoordinatesWithholdTheMapsRow()
    {
        Assert.IsFalse(TrayIdentityActions.CanOpenParkingInMaps(Inputs(latitude: null)));
        Assert.IsFalse(TrayIdentityActions.CanOpenParkingInMaps(Inputs(longitude: null)));
        Assert.IsFalse(TrayIdentityActions.CanOpenParkingInMaps(Inputs(latitude: 91d)));
        Assert.IsFalse(TrayIdentityActions.CanOpenParkingInMaps(Inputs(longitude: -181d)));
        Assert.IsFalse(TrayIdentityActions.CanOpenParkingInMaps(Inputs(latitude: 0d, longitude: 0d)));
        Assert.IsTrue(TrayIdentityActions.CanOpenParkingInMaps(Inputs()));
    }

    [TestMethod]
    public void LocationConsentOffWithholdsTheMapsRow()
    {
        Assert.IsFalse(TrayIdentityActions.CanOpenParkingInMaps(Inputs(location: false)));
    }

    [TestMethod]
    public void MissingVinWithholdsTheCopyRow()
    {
        Assert.IsFalse(TrayIdentityActions.CanCopyVin(Inputs(vin: null)));
        Assert.IsFalse(TrayIdentityActions.CanCopyVin(Inputs(vin: "  ")));
    }

    [TestMethod]
    public void UpdateNoticeStaysVisibleUntilDismissed()
    {
        Assert.IsTrue(TrayUpdateNoticePolicy.Shows(updateAvailable: true, dismissed: false));
        Assert.IsFalse(TrayUpdateNoticePolicy.Shows(updateAvailable: true, dismissed: true));
        Assert.IsFalse(TrayUpdateNoticePolicy.Shows(updateAvailable: false, dismissed: false));
    }

    [TestMethod]
    public void MainPageJumpTokensParseWithoutVehicleIdentity()
    {
        foreach (var (token, action) in new[]
                 {
                     (JumpListTokens.NowToken, JumpListTokens.JumpAction.Now),
                     (JumpListTokens.LogToken, JumpListTokens.JumpAction.Log),
                     (JumpListTokens.CarPageToken, JumpListTokens.JumpAction.CarPage),
                     (JumpListTokens.SettingsToken, JumpListTokens.JumpAction.Settings)
                 })
        {
            Assert.IsTrue(JumpListTokens.TryParseToken(token, out var parsed), token);
            Assert.AreEqual(action, parsed.Action);
            Assert.AreEqual(-1, parsed.CarIndex);
        }
    }

    [TestMethod]
    public void PackagedJumpListUsesThePackageAumid()
    {
        Assert.AreEqual(
            "Hisingen.Windows_8wekyb3d8bbwe!App",
            JumpListIdentity.AppUserModelId(true, "Hisingen.Windows_8wekyb3d8bbwe!App"));
        Assert.IsNull(JumpListIdentity.AppUserModelId(true, " "));
        Assert.AreEqual(
            JumpListIdentity.UnpackagedAppId,
            JumpListIdentity.AppUserModelId(false, "Hisingen.Windows_8wekyb3d8bbwe!App"));
    }
}
