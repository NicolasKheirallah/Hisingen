using Hisingen.Persistence.Export;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

/// <summary>
/// P2-60/P3-30 production gate: the real session exporter and the settings archive refuse a
/// document the privacy audit marks, and the settings import deep-scans credential material.
/// </summary>
[TestClass]
public sealed class ExportAuditParityTests
{
    private const string RawVin = "WVWZZZ1JZXW000001";
    private static readonly DateTimeOffset Start = new(2026, 2, 10, 8, 0, 0, TimeSpan.Zero);

    [TestMethod]
    public void TheSessionExporterRefusesARawVinAtTheProductionGate()
    {
        var exporter = new HistoryExporter(new HistoryExportRequest(
            HistoryExportScope.FullHistory, null, includePreciseLocation: false,
            HistoryExportFormat.Json, redactVin: false));

        var failure = Assert.ThrowsExactly<ExportAuditException>(
            () => exporter.Export([Row()]));

        Assert.IsTrue(failure.Findings.Any(finding => finding.Rule == ExportAudit.VinRule));
        Assert.IsFalse(failure.Message.Contains(RawVin, StringComparison.Ordinal));
    }

    [TestMethod]
    public void TheSessionExporterWritesTheRedactedAndConsentedForms()
    {
        var redacted = new HistoryExporter(new HistoryExportRequest(
            HistoryExportScope.FullHistory, null, includePreciseLocation: false,
            HistoryExportFormat.Json));
        var deniedLocation = redacted.Export([Row()]);
        Assert.IsFalse(deniedLocation.Contains(RawVin, StringComparison.Ordinal));
        Assert.IsFalse(deniedLocation.Contains("57.70", StringComparison.Ordinal));

        var located = new HistoryExporter(new HistoryExportRequest(
            HistoryExportScope.FullHistory, null, includePreciseLocation: true,
            HistoryExportFormat.Json));
        var consented = located.Export([Row()]);
        StringAssert.Contains(consented, "57.7");
    }

    [TestMethod]
    public void TheSettingsArchiveRefusesAVinSmuggledThroughATransferableValue()
    {
        var preferences = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["distance_unit"] = RawVin
        };

        Assert.ThrowsExactly<ExportAuditException>(() => SettingsTransfer.Export(preferences));
    }

    [TestMethod]
    public void TheSettingsImportRefusesNestedCredentialMaterial()
    {
        const string archive = """
            {"distance_unit":"miles","notify_settings":{"access_token":"abcdefghijklmnopqrstuvwxyz012345"}}
            """;

        Assert.ThrowsExactly<InvalidDataException>(() => SettingsTransfer.Import(archive));
    }

    private static HistoryExportRow Row() => new(
        "trip-1", RawVin, Start, endedAt: Start.AddMinutes(40), distanceKm: 12.5,
        startLatitude: 57.7089, startLongitude: 11.9746,
        endLatitude: 57.7, endLongitude: 11.98, address: "Home");
}
