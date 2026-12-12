using System;
using System.IO;
using Hisingen.App.Views;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.App.Tests;

[TestClass]
public sealed class ManualSessionValidationTests
{
    private static readonly DateTimeOffset Start = new(2026, 3, 1, 18, 0, 0, TimeSpan.Zero);

    [TestMethod]
    public void MissingZeroOrNonFiniteEnergyIsRefused()
    {
        Assert.AreEqual(ManualSessionIssue.EnergyMissing, ManualSessionValidation.Check(null, Start, Start));
        Assert.AreEqual(ManualSessionIssue.EnergyMissing, ManualSessionValidation.Check(0, Start, Start));
        Assert.AreEqual(ManualSessionIssue.EnergyMissing, ManualSessionValidation.Check(double.NaN, Start, Start));
        Assert.AreEqual(ManualSessionIssue.EnergyMissing, ManualSessionValidation.Check(double.PositiveInfinity, Start, Start));
    }

    [TestMethod]
    public void EndBeforeStartIsRefusedNotDropped()
    {
        Assert.AreEqual(ManualSessionIssue.EndBeforeStart,
            ManualSessionValidation.Check(12.5, Start, Start.AddMinutes(-1)));
    }

    [TestMethod]
    public void ValidSessionAndUnenteredEndPass()
    {
        Assert.AreEqual(ManualSessionIssue.None, ManualSessionValidation.Check(12.5, Start, Start.AddHours(2)));
        Assert.AreEqual(ManualSessionIssue.None, ManualSessionValidation.Check(12.5, Start, Start));
    }

    [TestMethod]
    public void AddDialogCancelsClosingInsteadOfDiscardingInput()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !File.Exists(Path.Combine(dir, "src", "Hisingen.App", "Views", "LogPage.Details.cs")))
        {
            dir = Path.GetDirectoryName(dir);
        }

        Assert.IsNotNull(dir, "Windows root not found.");
        var source = File.ReadAllText(Path.Combine(dir, "src", "Hisingen.App", "Views", "LogPage.Details.cs"));
        var add = source[source.IndexOf("OnAddSessionClickCoreAsync(object", StringComparison.Ordinal)..];
        add = add[..add.IndexOf("private ComboBox PlaceBox", StringComparison.Ordinal)];
        StringAssert.Contains(add, "dialog.Closing +=");
        StringAssert.Contains(add, "closing.Cancel = true");
        StringAssert.Contains(add, "ManualSessionValidation.Check");
        Assert.IsFalse(add.Contains("LogAddSessionFailed\", \"The session could not be added. Check the energy and times.\"));\n        if (saved)", StringComparison.Ordinal));
    }

    private static string Source(params string[] parts)
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !File.Exists(Path.Combine(dir, "src", "Hisingen.App", "Views", "LogPage.Details.cs")))
        {
            dir = Path.GetDirectoryName(dir);
        }

        Assert.IsNotNull(dir, "Windows root not found.");
        return File.ReadAllText(Path.Combine([dir, "src", "Hisingen.App", .. parts]));
    }

    [TestMethod]
    public void LogEditorDialogsRunOneAtATime()
    {
        var details = Source("Views", "LogPage.Details.cs");
        var fuel = Source("Views", "LogPage.FuelEditors.cs");
        foreach (var name in new[] { "OnSessionEditClick", "OnAddSessionClick" })
        {
            StringAssert.Contains(details, "RunDialogFlowOnceAsync(() => " + name + "CoreAsync(sender, e))");
        }

        foreach (var name in new[] { "OnAddFuelClick", "OnEditFuelClick", "OnAddMaintenanceClick", "OnEditMaintenanceClick" })
        {
            StringAssert.Contains(fuel, "RunDialogFlowOnceAsync(() => " + name + "CoreAsync(sender, e))");
        }
    }

    [TestMethod]
    public void NumberPromptKeepsTheDialogOpenOnAnInvalidEntry()
    {
        var plan = Source("Views", "PlanPage.xaml.cs");
        var prompt = plan[plan.IndexOf("Task<int?> PromptNumberAsync", StringComparison.Ordinal)..];
        prompt = prompt[..prompt.IndexOf("lastChargingRequestAt", StringComparison.Ordinal)];
        StringAssert.Contains(prompt, "dialog.Closing +=");
        StringAssert.Contains(prompt, "closing.Cancel = true");
    }

    [TestMethod]
    public void ScheduleEditorIgnoresReentryAndRenameRejectsBlankInPlace()
    {
        StringAssert.Contains(Source("Views", "PlanPage.xaml.cs"), "if (scheduleEditorBusy)");
        var tabs = Source("Views", "Settings", "TabLayoutSection.xaml.cs");
        StringAssert.Contains(tabs, "dialog.IsPrimaryButtonEnabled = name.Text.Trim().Length > 0");
    }
}
