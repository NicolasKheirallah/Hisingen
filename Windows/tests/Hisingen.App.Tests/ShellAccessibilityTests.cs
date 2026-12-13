using Hisingen.App.Platform;
using Hisingen.App.Views.Settings;
using Hisingen.Domain;
using Hisingen.Persistence.Commands;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.App.Tests;

/// <summary>
/// SHELL-13: the shell surfaces that leave the app (jump list, taskbar, global shortcuts and the
/// tray menu seam) keep their stable tokens, UIA names and safe labels.
/// </summary>
[TestClass]
public sealed class ShellAccessibilityTests
{
    [TestMethod]
    public void EveryJumpListTokenRoundTripsWithoutAProviderOrVin()
    {
        Assert.AreEqual(
            JumpListTokens.JumpAction.Refresh,
            Parse(JumpListTokens.RefreshToken).Action);
        Assert.AreEqual(
            JumpListTokens.JumpAction.Now,
            Parse(JumpListTokens.NowToken).Action);
        Assert.AreEqual(
            JumpListTokens.JumpAction.Plan,
            Parse(JumpListTokens.PlanToken).Action);
        Assert.AreEqual(
            JumpListTokens.JumpAction.Log,
            Parse(JumpListTokens.LogToken).Action);
        Assert.AreEqual(
            JumpListTokens.JumpAction.CarPage,
            Parse(JumpListTokens.CarPageToken).Action);
        Assert.AreEqual(
            JumpListTokens.JumpAction.Settings,
            Parse(JumpListTokens.SettingsToken).Action);

        var car = Parse(JumpListTokens.CarToken(4));
        Assert.AreEqual(JumpListTokens.JumpAction.SwitchCar, car.Action);
        Assert.AreEqual(4, car.CarIndex);
        Assert.IsFalse(car.ToString().Contains("YV1", StringComparison.OrdinalIgnoreCase));
    }

    [TestMethod]
    public void JumpListRejectsVinShapedAndMalformedArguments()
    {
        Assert.IsFalse(JumpListTokens.TryParseToken(null, out _));
        Assert.IsFalse(JumpListTokens.TryParseToken("jump:car:YV1TESTVIN", out _));
        Assert.IsFalse(JumpListTokens.TryParseToken("jump:car:-1", out _));
        Assert.IsFalse(JumpListTokens.TryParseToken("YV1TESTVIN0001234", out _));

        var label = JumpListTokens.SafeLabel("YV1ABCDEFG1234567\nCar", maxLength: 64);
        Assert.IsFalse(label.Contains("YV1ABCDEFG1234567", StringComparison.Ordinal));
        Assert.IsFalse(label.Contains('\n'));
        Assert.AreEqual("Hisingen", JumpListTokens.SafeLabel(" ", fallback: "Hisingen"));
    }

    [TestMethod]
    public void TaskbarProgressClampsAndTreatsUnknownTargetsAsInactive()
    {
        Assert.AreEqual(50, TaskbarProgressMapping.MapPercent(50, 100));
        Assert.AreEqual(100, TaskbarProgressMapping.MapPercent(120, 100));
        Assert.AreEqual(0, TaskbarProgressMapping.MapPercent(10, 0));

        var active = TaskbarProgressMapping.FromReadings(40, 80);
        Assert.IsTrue(active.IsActive);
        Assert.AreEqual(50, active.Percent);

        foreach (var (battery, target) in new (double?, double?)[]
                 {
                     (null, 80), (40, null), (double.NaN, 80), (40, 0), (40, 101)
                 })
        {
            var unknown = TaskbarProgressMapping.FromReadings(battery, target);
            Assert.IsFalse(unknown.IsActive);
            Assert.AreEqual(0, unknown.Percent);
        }
    }

    [TestMethod]
    public void EveryGlobalShortcutRoundTripsThroughItsCanonicalCodec()
    {
        foreach (var action in HotkeyBindings.Actions)
        {
            var defaultBinding = HotkeyBindings.Default(action);
            var text = HotkeyBindings.Serialize(defaultBinding);
            var parsed = HotkeyBindings.Parse(text, action);
            Assert.IsNotNull(parsed, action.ToString());
            Assert.AreEqual(defaultBinding, parsed.Value);
            Assert.AreEqual(text, HotkeyBindings.Normalize(text, action));
            Assert.AreEqual(
                HotkeyBindings.DefaultText(action),
                HotkeyBindings.Normalize("not+a+binding", action));
        }

        var bindings = HotkeyBindings.Actions.ToDictionary(
            action => action, HotkeyBindings.Default);
        Assert.IsFalse(HotkeyBindings.HasConflict(bindings));
        bindings[HotkeyAction.Settings] = HotkeyBindings.Default(HotkeyAction.Plan);
        Assert.IsTrue(HotkeyBindings.HasConflict(bindings));
    }

    [TestMethod]
    public void TrayRowsCarryANameHelpAndDisabledReason()
    {
        var disabled = new TrayCommandRequest(
            CommandCase.Lock,
            "car-1",
            "Lock",
            disabledReason: "Remote controls are switched off.",
            accessibilityName: "Lock vehicle",
            helpText: "Sends a lock command.");
        Assert.IsFalse(disabled.IsEnabled);
        Assert.AreEqual("Lock vehicle", disabled.Name);
        StringAssert.Contains(disabled.MenuText, "Remote controls are switched off.");
        Assert.AreEqual("Sends a lock command.", disabled.HelpText);

        var custom = new TrayCommandRequest(
            CommandCase.Lock,
            string.Empty,
            "Compact",
            accessibilityName: "Compact panel",
            invoke: () => { });
        Assert.IsTrue(custom.IsCustom);
        Assert.IsTrue(custom.IsEnabled);
        Assert.AreEqual("Compact panel", custom.Name);
    }

    [TestMethod]
    public void TheTrayLabelOnlyKeepsTheFourShippedStyles()
    {
        Assert.AreEqual(
            "battery",
            SettingsPreferences.StatusbarDisplayOption.Coerce("charging-aware"));
        Assert.AreEqual(
            "battery",
            SettingsPreferences.StatusbarDisplayOption.Coerce("compact-charging"));
        Assert.AreEqual(
            "battery",
            SettingsPreferences.StatusbarDisplayOption.Coerce("lock-and-battery"));
        Assert.AreEqual(
            "battery-and-range",
            SettingsPreferences.StatusbarDisplayOption.Coerce("battery-and-range"));
        Assert.AreEqual(
            "range",
            SettingsPreferences.StatusbarDisplayOption.Coerce("range"));
        Assert.AreEqual(
            "icon-only",
            SettingsPreferences.StatusbarDisplayOption.Coerce("icon-only"));
    }

    [TestMethod]
    public void EveryTrayCommandKeyIsUniqueAndNamesARealCase()
    {
        Assert.AreEqual(
            TrayCommandCatalog.All.Count,
            TrayCommandCatalog.All.Select(definition => definition.Key).Distinct().Count());
        foreach (var definition in TrayCommandCatalog.All)
        {
            Assert.IsFalse(string.IsNullOrWhiteSpace(definition.Key));
            Assert.IsTrue(Enum.IsDefined(definition.Command));
            Assert.IsNotNull(TrayCommandCatalog.Find(definition.Key));
        }
    }

    private static JumpListTokens.JumpArgument Parse(string token)
    {
        Assert.IsTrue(JumpListTokens.TryParseToken(token, out var argument), token);
        return argument;
    }
}
