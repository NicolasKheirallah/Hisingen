using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Hisingen.App.Views;
using Hisingen.App.Views.History;
using Hisingen.App.Views.Settings;
using Hisingen.Domain;
using Hisingen.Persistence.Preferences;
using Hisingen.Persistence.Refresh;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.App.Tests;

/// <summary>
/// Review of the Log history and Settings sections: atomic exports, constant-time session detail
/// lookup, honest partial totals, unknown readings that stay unknown, and a culture-free rule form.
/// </summary>
[TestClass]
public sealed class HistorySettingsReviewTests
{
    private static string TempFolder()
    {
        var folder = Path.Combine(Path.GetTempPath(), "hisingen-review-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        return folder;
    }

    private static string Source(params string[] parts)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "src", "Hisingen.App", "Hisingen.App.csproj")))
        {
            directory = directory.Parent;
        }

        Assert.IsNotNull(directory, "The Windows source root was not found above the test binaries.");
        return File.ReadAllText(Path.Combine([directory.FullName, "src", "Hisingen.App", .. parts]));
    }

    [TestMethod]
    public void AtomicExportReplacesTheDestinationOnlyWhenTheWriterFinishes()
    {
        var folder = TempFolder();
        try
        {
            var path = Path.Combine(folder, "export.csv");
            File.WriteAllText(path, "old");

            AtomicExportFile.WriteAllBytes(path, Encoding.UTF8.GetBytes("new"));

            Assert.AreEqual("new", File.ReadAllText(path));
            Assert.AreEqual(1, Directory.GetFileSystemEntries(folder).Length, "No partial file may remain.");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [TestMethod]
    public void AFailedWriterLeavesTheOldFileAndNoPartialFile()
    {
        var folder = TempFolder();
        try
        {
            var path = Path.Combine(folder, "export.csv");
            File.WriteAllText(path, "old");

            Assert.ThrowsExactly<InvalidOperationException>(() => AtomicExportFile.Write(path, stream =>
            {
                stream.Write([1, 2, 3]);
                throw new InvalidOperationException("audit blocked a row");
            }));

            Assert.AreEqual("old", File.ReadAllText(path));
            Assert.AreEqual(1, Directory.GetFileSystemEntries(folder).Length);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [TestMethod]
    public void ACancelledExportKeepsTheOldFile()
    {
        var folder = TempFolder();
        try
        {
            var path = Path.Combine(folder, "export.csv");
            File.WriteAllText(path, "old");
            using var cancellation = new CancellationTokenSource();

            Assert.ThrowsExactly<OperationCanceledException>(() => AtomicExportFile.Write(path, stream =>
            {
                stream.Write([1, 2, 3]);
                cancellation.Cancel();
            }, cancellation.Token));

            Assert.AreEqual("old", File.ReadAllText(path));
            Assert.AreEqual(1, Directory.GetFileSystemEntries(folder).Length);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [TestMethod]
    public void TheLogExportServicesWriteThroughTheAtomicHelper()
    {
        var service = Source("Views", "History", "LogExportFileService.cs");
        StringAssert.Contains(service, "AtomicExportFile.Write(");
        Assert.IsFalse(service.Contains("OpenStreamForWriteAsync", StringComparison.Ordinal),
            "Opening the picked file for write truncates it before the export is complete.");
        Assert.IsFalse(Source("Views", "History", "HistoryExportService.cs")
            .Contains("FileIO.WriteTextAsync", StringComparison.Ordinal));
        Assert.IsFalse(Source("Views", "Settings", "VehicleCapabilitySection.cs")
            .Contains("FileIO.WriteTextAsync", StringComparison.Ordinal));
    }

    [TestMethod]
    public void SessionDetailLookupIsKeyedAndFollowsAReassignedList()
    {
        var context = new LogHistoryContext
        {
            SessionDetails = new List<LogSessionDetail>
            {
                new LogSessionDetail("a", PeakPowerKw: 11),
                new LogSessionDetail("b", PeakPowerKw: 50),
                new LogSessionDetail("a", PeakPowerKw: 99)
            }
        };

        Assert.AreEqual(11, context.FindSessionDetail("a")?.PeakPowerKw, "The first row for an id wins.");
        Assert.AreEqual(50, context.FindSessionDetail("b")?.PeakPowerKw);
        Assert.IsNull(context.FindSessionDetail("missing"));
        Assert.IsNull(context.FindSessionDetail(null));

        context.SessionDetails = new List<LogSessionDetail> { new LogSessionDetail("c", PeakPowerKw: 7) };
        Assert.IsNull(context.FindSessionDetail("a"), "A stale index must not answer for a replaced list.");
        Assert.AreEqual(7, context.FindSessionDetail("c")?.PeakPowerKw);
    }

    [TestMethod]
    public void NoLogPageFileScansSessionDetailsPerSession()
    {
        foreach (var file in new[]
        {
            "LogPage.Data.cs", "LogPage.Details.cs", "LogPage.Export.cs", "LogPage.Navigation.cs"
        })
        {
            Assert.IsFalse(
                Source("Views", file).Contains("SessionDetails.FirstOrDefault", StringComparison.Ordinal),
                file + " scans every detail row for each session.");
        }
    }

    [TestMethod]
    public void APartialEnergyTotalNamesTheSessionsWithoutAReading()
    {
        const string format = "{0} of {1} sessions have no reading";
        Assert.AreEqual("2 of 5 sessions have no reading", LogPage.PartialEnergyNote(2, 5, format));
        Assert.IsNull(LogPage.PartialEnergyNote(0, 5, format), "A complete total needs no note.");
        Assert.IsNull(LogPage.PartialEnergyNote(5, 5, format),
            "With no reading at all the headline already says Unavailable.");
    }

    [TestMethod]
    public void ObservationRowsAnnounceTheirTrailingNote()
    {
        var row = new LogValueRow("12 kWh", "Energy", Trailing: "estimated");
        Assert.AreEqual("Energy: 12 kWh, estimated", LogObservationSection.RowAccessibleName(row, "n/a"));
        Assert.AreEqual("Energy: n/a",
            LogObservationSection.RowAccessibleName(new LogValueRow(string.Empty, "Energy"), "n/a"));
        Assert.AreEqual("Custom",
            LogObservationSection.RowAccessibleName(new LogValueRow("1", "Energy", AccessibleName: "Custom"), "n/a"));
        Assert.AreEqual("Peak: not reported",
            LogSummaryCard.RowAccessibleName("Peak", null, null, "not reported"));
        Assert.AreEqual("Peak: 3 kW, est.",
            LogSummaryCard.RowAccessibleName("Peak", "3 kW", "est.", "not reported"));
    }

    [TestMethod]
    public void RuleNumbersAreDigitsOnlyWhateverTheRegion()
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            foreach (var name in new[] { "en-US", "sv-SE", "de-DE", "ar-SA" })
            {
                CultureInfo.CurrentCulture = new CultureInfo(name);
                Assert.IsTrue(AutomationSection.TryWhole(" 15 ", 0, 23, out var value), name);
                Assert.AreEqual(15, value, name);
                Assert.IsFalse(AutomationSection.TryWhole("-1", 0, 23, out _), name);
                Assert.IsFalse(AutomationSection.TryWhole("+5", 0, 23, out _), name);
                Assert.IsFalse(AutomationSection.TryWhole("1,5", 0, 23, out _), name);
                Assert.IsFalse(AutomationSection.TryWhole("24", 0, 23, out _), name);
                Assert.IsFalse(AutomationSection.TryWhole(string.Empty, 0, 23, out _), name);
                Assert.IsFalse(AutomationSection.TryWhole("0", 1, 1440, out _), name);
            }
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [TestMethod]
    public void WeekdayChipsStartAtTheRegionsFirstDay()
    {
        var monday = new CultureInfo("sv-SE").DateTimeFormat;
        var sunday = new CultureInfo("en-US").DateTimeFormat;
        var saturday = new CultureInfo("ar-SA").DateTimeFormat;

        CollectionAssert.AreEqual(
            new[] { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday,
                DayOfWeek.Friday, DayOfWeek.Saturday, DayOfWeek.Sunday },
            AutomationSection.OrderedWeekdays(monday).ToArray());
        Assert.AreEqual(DayOfWeek.Sunday, AutomationSection.OrderedWeekdays(sunday)[0]);
        Assert.AreEqual(saturday.FirstDayOfWeek, AutomationSection.OrderedWeekdays(saturday)[0]);
        Assert.AreEqual(7, AutomationSection.OrderedWeekdays(monday).Distinct().Count());
    }

    [TestMethod]
    public void AGeofenceHasNoDefaultCoordinatesAndRuleDeletionAsks()
    {
        var source = Source("Views", "Settings", "AutomationSection.cs");
        Assert.IsFalse(source.Contains("Latitude\", \"Latitude\"), \"0\")", StringComparison.Ordinal));
        Assert.IsFalse(source.Contains("Longitude\", \"Longitude\"), \"0\")", StringComparison.Ordinal));
        StringAssert.Contains(source, "ConfirmDeleteAsync(described");
        Assert.IsFalse(source.Contains("store.Delete(rule.Id));\n                RefreshRules();\n            };",
            StringComparison.Ordinal), "The delete button must not remove the rule without asking.");
    }

    [TestMethod]
    public void DiagnosticsLinesAreRedactedAndFilteredAfterRedaction()
    {
        var vin = "YV1ABCDEFG1234567";
        var lines = new[]
        {
            "12:00:01 GET /v1/vehicles/" + vin + "/state 200 40 ms",
            "12:00:02 GET /v1/other 429 12 ms"
        };

        var shown = DiagnosticsSection.VisibleLines(lines, null);
        Assert.AreEqual(2, shown.Length);
        Assert.IsFalse(shown.Any(line => line.Contains(vin, StringComparison.OrdinalIgnoreCase)));

        Assert.AreEqual(0, DiagnosticsSection.VisibleLines(lines, vin).Length,
            "A search for a VIN must not confirm which line carried it.");
        Assert.AreEqual(1, DiagnosticsSection.VisibleLines(lines, " 429 ").Length);
    }

    [TestMethod]
    public void ReferenceFieldsRejectZeroAndOutOfRangeFiguresButAcceptBlank()
    {
        Assert.IsTrue(VehicleReferencesSection.CapacityIsValid(string.Empty));
        Assert.IsTrue(VehicleReferencesSection.CapacityIsValid("  "));
        Assert.IsTrue(VehicleReferencesSection.CapacityIsValid("75"));
        Assert.IsFalse(VehicleReferencesSection.CapacityIsValid("0"));
        Assert.IsFalse(VehicleReferencesSection.CapacityIsValid("201"));
        Assert.IsFalse(VehicleReferencesSection.CapacityIsValid("abc"));
        Assert.IsTrue(VehicleReferencesSection.RangeIsValid("500"));
        Assert.IsFalse(VehicleReferencesSection.RangeIsValid("0"));
        Assert.IsFalse(VehicleReferencesSection.RangeIsValid("1201"));
    }

    [TestMethod]
    public void AStoredSpecificationOfZeroReadsBackAsUnknown()
    {
        var path = Path.Combine(Path.GetTempPath(), $"hisingen-spec-{Guid.NewGuid():N}.sqlite3");
        try
        {
            var store = new PreferencesStore(path);
            VehiclePreferenceStore.SetSpecification(store, "YV1ABCDEFG1234567", 0, -4);
            var unknown = VehiclePreferenceStore.Specification(store, "YV1ABCDEFG1234567");
            Assert.IsNull(unknown.Capacity);
            Assert.IsNull(unknown.Range);

            VehiclePreferenceStore.SetSpecification(store, "YV1ABCDEFG1234567", 82, null);
            var known = VehiclePreferenceStore.Specification(store, "YV1ABCDEFG1234567");
            Assert.AreEqual(82d, known.Capacity);
            Assert.IsNull(known.Range);
        }
        finally
        {
            TryDelete(path);
        }
    }

    [TestMethod]
    public void TheSameVinUnderTwoAccountsMovesAsTwoRows()
    {
        var path = Path.Combine(Path.GetTempPath(), $"hisingen-garage-{Guid.NewGuid():N}.sqlite3");
        try
        {
            var store = new PreferencesStore(path);
            var fleet = new[]
            {
                new FleetVehicle("Volvo", "account-a", "YV1ABCDEFG1234567"),
                new FleetVehicle("Volvo", "account-b", "YV1ABCDEFG1234567"),
                new FleetVehicle("Polestar", "account-c", "LPSVSEDE1ML000001")
            };

            var ordered = SettingsParityPreferences.OrderedFleet(store, fleet);
            var second = ordered[1];
            SettingsParityPreferences.MoveFleetVehicle(store, ordered, 1, -1);

            var moved = SettingsParityPreferences.OrderedFleet(store, fleet);
            Assert.AreEqual(second.Scope, moved[0].Scope, "The row that was pressed moves, not the first row with its VIN.");
            Assert.AreEqual(3, moved.Select(vehicle => vehicle.Scope).Distinct().Count());
        }
        finally
        {
            TryDelete(path);
        }
    }

    [TestMethod]
    public void DeletingACustomThemeRaisesChangedOnce()
    {
        var path = Path.Combine(Path.GetTempPath(), $"hisingen-themes-{Guid.NewGuid():N}.sqlite3");
        try
        {
            var store = new ThemeDefinitionStore(new PreferencesStore(path));
            var definition = new CustomThemeDefinition("one", "Harbour", "#336699", "#F0F4F8", "#10151A");
            Assert.IsTrue(store.Save(definition));
            var raised = 0;
            store.Changed += () => raised++;

            Assert.IsTrue(store.Delete("one"));

            Assert.AreEqual(1, raised);
            Assert.AreEqual(0, store.All().Count);
        }
        finally
        {
            TryDelete(path);
        }
    }

    [TestMethod]
    public void EveryCodeFallbackPlanStringHasATableEntry()
    {
        var table = Path.Combine(AppContext.BaseDirectory);
        var root = new DirectoryInfo(table);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "scripts", "shell-strings", "plan_page_strings.json")))
        {
            root = root.Parent;
        }

        Assert.IsNotNull(root);
        var json = File.ReadAllText(Path.Combine(root.FullName, "scripts", "shell-strings", "plan_page_strings.json"));
        StringAssert.Contains(json, "\"PlanChargerTimerUnavailable\"");
        StringAssert.Contains(json, "\"PlanRoutineTargetOutOfRange\"");
    }

    private static void TryDelete(string path)
    {
        foreach (var candidate in new[] { path, path + "-wal", path + "-shm" })
        {
            try
            {
                File.Delete(candidate);
            }
            catch (IOException)
            {
                // A leftover temp database does not affect the result.
            }
        }
    }
}
