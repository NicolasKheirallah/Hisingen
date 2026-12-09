using Hisingen.Domain;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Domain.Tests;

/// <summary>
/// Pins the tray menu rows, the Switch car rule, the quick-control gate and the tooltip. Every
/// input is a plain value, so no vehicle, window or shell handle is involved.
/// </summary>
[TestClass]
public sealed class TrayMenuModelTests
{
    private static readonly DateTimeOffset Now = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

    private static readonly TrayMenuText Text = new(
        "Locked", "Unlocked", "Checked {0}", "Last known readings",
        "just now", "{0} min ago", "{0} hr ago", "{0} d ago", "Charging, finish {0}");

    private static readonly NowQuickControl[] Direct =
    [
        NowQuickControl.AirCleaning, NowQuickControl.Windows, NowQuickControl.Locate, NowQuickControl.Tailgate
    ];

    private static bool SendsDirectly(NowQuickControl control) => Direct.Contains(control);

    private static TrayMenuInputs Car() => new()
    {
        HasCar = true,
        CarName = "EX30",
        BatteryText = "78 %",
        RangeText = "312 km",
        CheckedAt = Now - TimeSpan.FromMinutes(2),
        IsLocked = true
    };

    private static TrayMenuModel Compose(TrayMenuInputs inputs) =>
        TrayMenuComposer.Compose(inputs, Text, SendsDirectly, Now);

    [TestMethod]
    public void SummaryAndStatusRowsRead_AsTheMockup()
    {
        var model = Compose(Car());

        Assert.AreEqual("EX30 · 78 % · 312 km", model.SummaryRow);
        Assert.AreEqual("Locked · Checked 2 min ago", model.StatusRow);
    }

    [TestMethod]
    public void MissingValuesStayDashes_NeverZero()
    {
        var model = Compose(Car() with { BatteryText = null, RangeText = " ", CarName = null });

        Assert.AreEqual("-- · -- · --", model.SummaryRow);
    }

    [TestMethod]
    public void CriticalConditionLeadsTheStatusRowEvenWhenOffline()
    {
        Assert.AreEqual("Alarm triggered · Locked · Checked 2 min ago",
            Compose(Car() with { CriticalText = "Alarm triggered" }).StatusRow);
        Assert.AreEqual("Charging fault · Last known readings",
            Compose(Car() with { CriticalText = "Charging fault", IsOffline = true }).StatusRow);
    }

    [TestMethod]
    public void UnreportedLockAndAgeAreLeftOut()
    {
        Assert.AreEqual("Checked 2 min ago", Compose(Car() with { IsLocked = null }).StatusRow);
        Assert.AreEqual("Unlocked", Compose(Car() with { IsLocked = false, CheckedAt = null }).StatusRow);
        Assert.IsNull(Compose(Car() with { IsLocked = null, CheckedAt = null }).StatusRow);
    }

    [TestMethod]
    public void FreshnessBucketsRoundDown()
    {
        string Row(TimeSpan age) => Compose(Car() with { IsLocked = null, CheckedAt = Now - age }).StatusRow!;

        Assert.AreEqual("Checked just now", Row(TimeSpan.FromSeconds(30)));
        Assert.AreEqual("Checked just now", Row(TimeSpan.FromMinutes(-5)));
        Assert.AreEqual("Checked 59 min ago", Row(TimeSpan.FromMinutes(59.9)));
        Assert.AreEqual("Checked 3 hr ago", Row(TimeSpan.FromHours(3.5)));
        Assert.AreEqual("Checked 2 d ago", Row(TimeSpan.FromDays(2.5)));
    }

    [TestMethod]
    public void OfflineSaysLastKnownReadings()
    {
        var model = Compose(Car() with { IsOffline = true });

        Assert.AreEqual("Last known readings", model.StatusRow);
        Assert.AreEqual("EX30 · 78 % · 312 km", model.SummaryRow);
        Assert.IsNull(Compose(Car() with { IsOffline = true, CheckedAt = null }).StatusRow);
    }

    [TestMethod]
    public void SignedOutLeavesOutRowsAndControls()
    {
        var model = Compose(new TrayMenuInputs
        {
            HasCar = false,
            CarName = "EX30",
            Cars = [new("a", "EX30", true), new("b", "C40", false)],
            QuickControlCandidates = [new(NowQuickControl.Windows, "Windows")],
            EnabledFeatures = new HashSet<NowFeatureFlag> { NowFeatureFlag.RemoteWindows },
            Capabilities = new HashSet<NowCapability> { NowCapability.Windows }
        });

        Assert.IsNull(model.SummaryRow);
        Assert.IsNull(model.StatusRow);
        Assert.AreEqual(0, model.QuickControls.Count);
        Assert.IsFalse(model.ShowsSwitchCar);
    }

    [TestMethod]
    public void SwitchCarNeedsMoreThanOneCar()
    {
        var one = Compose(Car() with { Cars = [new("a", "EX30", true)] });
        var two = Compose(Car() with { Cars = [new("a", "EX30", true), new("b", "C40", false)] });

        Assert.IsFalse(one.ShowsSwitchCar);
        Assert.AreEqual("a", one.SelectedCarId);
        Assert.IsTrue(two.ShowsSwitchCar);
        Assert.AreEqual("a", two.SelectedCarId);
        Assert.AreEqual(2, two.Cars.Count);
        Assert.IsTrue(two.Cars[0].Selected);
        Assert.IsFalse(two.Cars[1].Selected);
    }

    private static TrayMenuInputs WithControls(
        IEnumerable<NowFeatureFlag> features, IEnumerable<NowCapability> capabilities, bool trunk = false) =>
        Car() with
        {
            HasElectricRange = true,
            SupportsTrunkControl = trunk,
            EnabledFeatures = features.ToHashSet(),
            Capabilities = capabilities.ToHashSet(),
            QuickControlCandidates = [.. NowQuickControls.All.Select(control => new TrayQuickControlInput(control, control.ToString()))]
        };

    [TestMethod]
    public void QuickControlsListOnlyDirectSendsThatPassTheGate()
    {
        var model = Compose(WithControls(
            [NowFeatureFlag.RemotePreCleaning, NowFeatureFlag.RemoteWindows, NowFeatureFlag.RemoteHonkFlash,
                NowFeatureFlag.RemoteLocks, NowFeatureFlag.RemoteClimate, NowFeatureFlag.RemoteCharging],
            [NowCapability.PreCleaning, NowCapability.Windows, NowCapability.HonkAndFlash,
                NowCapability.ChargeTarget, NowCapability.ChargingCurrentLimit],
            trunk: true));

        CollectionAssert.AreEqual(
            new[] { NowQuickControl.AirCleaning, NowQuickControl.Windows, NowQuickControl.Locate, NowQuickControl.Tailgate },
            model.QuickControls.Select(item => item.Control).ToArray());
    }

    [TestMethod]
    public void QuickControlsNeedFeatureAndCapability()
    {
        var noCapability = Compose(WithControls([NowFeatureFlag.RemoteWindows], []));
        var noFeature = Compose(WithControls([], [NowCapability.Windows]));
        var both = Compose(WithControls([NowFeatureFlag.RemoteWindows], [NowCapability.Windows]));
        var noTrunk = Compose(WithControls([NowFeatureFlag.RemoteLocks], [], trunk: false));

        Assert.AreEqual(0, noCapability.QuickControls.Count);
        Assert.AreEqual(0, noFeature.QuickControls.Count);
        CollectionAssert.AreEqual(new[] { NowQuickControl.Windows }, both.QuickControls.Select(item => item.Control).ToArray());
        Assert.AreEqual(0, noTrunk.QuickControls.Count);
    }

    [TestMethod]
    public void ValueControlsNeverAppearEvenWhenGated()
    {
        var model = Compose(WithControls(
            [NowFeatureFlag.RemoteLocks, NowFeatureFlag.RemoteClimate, NowFeatureFlag.RemoteCharging],
            [NowCapability.ChargeTarget, NowCapability.ChargingCurrentLimit]));

        Assert.AreEqual(0, model.QuickControls.Count);
    }

    [TestMethod]
    public void TooltipHasThreeLines()
    {
        var tip = TrayMenuComposer.ComposeTooltip(Car(), Text, TrayState.Climate, "Climate running", "Hisingen");

        Assert.AreEqual("Hisingen\nEX30 · 78 % · 312 km\nClimate running", tip);
    }

    [TestMethod]
    public void NormalStateAddsNoThirdLine()
    {
        var tip = TrayMenuComposer.ComposeTooltip(Car(), Text, TrayState.Normal, "Hisingen", "Hisingen");

        Assert.AreEqual("Hisingen\nEX30 · 78 % · 312 km", tip);
    }

    [TestMethod]
    public void ChargingShowsFinishTime()
    {
        var finish = new DateTimeOffset(2026, 1, 1, 14, 5, 0, TimeSpan.Zero);
        var tip = TrayMenuComposer.ComposeTooltip(
            Car() with { ChargeFinishAt = finish }, Text, TrayState.Charging, "Charging", "Hisingen", TimeZoneInfo.Utc);
        var withoutFinish = TrayMenuComposer.ComposeTooltip(Car(), Text, TrayState.Charging, "Charging", "Hisingen", TimeZoneInfo.Utc);
        var offline = TrayMenuComposer.ComposeTooltip(
            Car() with { ChargeFinishAt = finish }, Text, TrayState.Offline, "Offline", "Hisingen", TimeZoneInfo.Utc);

        Assert.AreEqual("Hisingen\nEX30 · 78 % · 312 km\nCharging, finish 14:05", tip);
        Assert.AreEqual("Hisingen\nEX30 · 78 % · 312 km\nCharging, finish 02:05 PM", TrayMenuComposer.ComposeTooltip(
            Car() with { ChargeFinishAt = finish, Clock = ClockCycle.TwelveHour },
            Text, TrayState.Charging, "Charging", "Hisingen", TimeZoneInfo.Utc));
        Assert.AreEqual("Hisingen\nEX30 · 78 % · 312 km\nCharging", withoutFinish);
        Assert.AreEqual("Hisingen\nEX30 · 78 % · 312 km\nOffline", offline);
    }

    [TestMethod]
    public void SignedOutTooltipIsTitleAndState()
    {
        Assert.AreEqual("Hisingen", TrayMenuComposer.ComposeTooltip(
            TrayMenuInputs.Empty, Text, TrayState.Normal, "Hisingen", "Hisingen"));
        Assert.AreEqual("Hisingen\nOffline", TrayMenuComposer.ComposeTooltip(
            TrayMenuInputs.Empty, Text, TrayState.Offline, "Offline", "Hisingen"));
    }

    [TestMethod]
    public void TooltipMissingValuesAreDashes()
    {
        var tip = TrayMenuComposer.ComposeTooltip(
            Car() with { BatteryText = null, RangeText = null }, Text, TrayState.Normal, "Hisingen", "Hisingen");

        Assert.AreEqual("Hisingen\nEX30 · -- · --", tip);
    }

    [TestMethod]
    public void TooltipNeverExceeds127Characters()
    {
        var longName = new string('V', 300);
        var tip = TrayMenuComposer.ComposeTooltip(
            Car() with { CarName = longName }, Text, TrayState.Charging, "Charging", "Hisingen");

        Assert.IsLessThanOrEqualTo(TrayMenuComposer.TooltipLimit, tip.Length);
        StringAssert.StartsWith(tip, "Hisingen\nVVV");
        StringAssert.Contains(tip, "…");
        StringAssert.EndsWith(tip, " · 78 % · 312 km\nCharging");
    }

    [TestMethod]
    public void TooltipDoesNotSplitEmojiWhenShorteningVehicleName()
    {
        const string withoutName = "Hisingen\n · 78 % · 312 km\nCharging";
        var prefixLength = TrayMenuComposer.TooltipLimit - withoutName.Length - 2;
        var inputs = Car() with { CarName = new string('A', prefixLength) + "😀Z" };
        var tip = TrayMenuComposer.ComposeTooltip(inputs, Text, TrayState.Charging, "Charging", "Hisingen");

        Assert.IsFalse(tip.Any(char.IsSurrogate));
        StringAssert.Contains(tip, "… · 78 % · 312 km");
        StringAssert.EndsWith(tip, "\nCharging");
    }

    [TestMethod]
    public void TooltipHardCapsWhenTheStateTextAloneIsHuge()
    {
        var tip = TrayMenuComposer.ComposeTooltip(
            Car(), Text, TrayState.Warning, new string('w', 400), "Hisingen");

        Assert.AreEqual(TrayMenuComposer.TooltipLimit, tip.Length);
        StringAssert.StartsWith(tip, "Hisingen\n");
    }
}
