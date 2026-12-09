using System.Text;
using Hisingen.Domain;
using Hisingen.Domain.Trips;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Domain.Tests;

[TestClass]
public sealed class CarHandoverPackTests
{
    private static readonly DateTimeOffset GeneratedAt = new(2026, 12, 8, 15, 30, 0, TimeSpan.Zero);
    private static FormatPolicy Format => new(LocaleCatalog.Resolve("en-US"));

    private static CarHandoverInput Input(
        bool includesIdentifiers = true,
        IReadOnlyList<CarHandoverSession>? sessions = null,
        IReadOnlyList<DetectedTrip>? trips = null,
        IReadOnlyList<CarHandoverField>? passport = null) => new(
        "Polestar 2", "2024", "LPSVSEDEEM1234567", includesIdentifiers, Format, GeneratedAt,
        RegistrationNumber: "ABC 123",
        InternalVehicleIdentifier: "internal-7",
        FactorySpecificationCode: "PNO34-9988",
        BuildWeek: "2024-W12",
        Market: "se",
        ExteriorColour: "Midnight",
        Upholstery: "Charcoal",
        OdometerKm: 12_345,
        Sessions: sessions ?? [],
        Trips: trips ?? [],
        Passport: passport ?? [],
        ReportText: "Vehicle report body");

    [TestMethod]
    public void FolderNameCarriesModelAndDateAndNeverAVin()
    {
        var pack = CarHandoverPackBuilder.Build(Input());
        Assert.AreEqual("Hisingen Handover Polestar 2 2026-12-08", pack.FolderName);
        Assert.IsFalse(pack.FolderName.Contains("LPSV", StringComparison.Ordinal));
    }

    [TestMethod]
    public void FolderNameReplacesPathCharacters()
    {
        var name = CarHandoverPackBuilder.FolderName(@"A/B\C:D", GeneratedAt);
        Assert.AreEqual("Hisingen Handover A B C D 2026-12-08", name);
    }

    [TestMethod]
    public void WithoutIdentifiersTheVinAndRegistrationNeverReachAFile()
    {
        var pack = CarHandoverPackBuilder.Build(Input(includesIdentifiers: false));
        foreach (var file in pack.Files)
        {
            Assert.IsFalse(file.Contents.Contains("LPSVSEDEEM1234567", StringComparison.Ordinal), file.Name);
            Assert.IsFalse(file.Contents.Contains("ABC 123", StringComparison.Ordinal), file.Name);
        }
    }

    [TestMethod]
    public void WithIdentifiersThePassportCarriesTheVIN()
    {
        var pack = CarHandoverPackBuilder.Build(Input());
        var passport = pack.Files.Single(file => file.Name == CarHandoverPackBuilder.PassportFileName);
        StringAssert.Contains(passport.Contents, "VIN,LPSVSEDEEM1234567");
        StringAssert.Contains(passport.Contents, "Factory Spec (PNO34),PNO34-9988");
    }

    [TestMethod]
    public void PackContainsSummarySessionsTripsAndReport()
    {
        var pack = CarHandoverPackBuilder.Build(Input(
            sessions:
            [
                new("session-1", GeneratedAt.AddHours(-3), GeneratedAt.AddHours(-2), 42.5,
                    PeakPowerKw: 150, StartSoc: 20, EndSoc: 80, Cost: 12.5, CurrencySymbol: "kr")
            ],
            trips:
            [
                new("trip-1", "LPSVSEDEEM1234567", GeneratedAt.AddHours(-8), GeneratedAt.AddHours(-7),
                    42, 18.5, 4, 0, 0, 0, 0)
            ]));
        Assert.IsTrue(pack.Files.Any(file => file.Name == CarHandoverPackBuilder.SummaryFileName));
        Assert.IsTrue(pack.Files.Any(file => file.Name == CarHandoverPackBuilder.SessionsFileName));
        Assert.IsTrue(pack.Files.Any(file => file.Name == CarHandoverPackBuilder.TripsFileName));
        Assert.IsTrue(pack.Files.Any(file => file.Name == CarHandoverPackBuilder.ReportFileName));

        var sessions = pack.Files.Single(file => file.Name == CarHandoverPackBuilder.SessionsFileName).Contents;
        StringAssert.Contains(sessions, "session-1");
        var trips = pack.Files.Single(file => file.Name == CarHandoverPackBuilder.TripsFileName).Contents;
        StringAssert.Contains(trips, "trip-1");
        StringAssert.Contains(trips, "42.00");
    }

    [TestMethod]
    public void CsvCellsNeutraliseFormulasAndQuoteSeparators()
    {
        var pack = CarHandoverPackBuilder.Build(Input(passport:
        [
            new("=HYPERLINK(\"http://example\")", "a,b")
        ]));
        var passport = pack.Files.Single(file => file.Name == CarHandoverPackBuilder.PassportFileName).Contents;
        StringAssert.Contains(passport, "\"'=HYPERLINK(\"\"http://example\"\")\"");
        StringAssert.Contains(passport, "\"a,b\"");
    }

    [TestMethod]
    public void EmptyPassportIsNotWritten()
    {
        var input = Input(passport: []) with
        {
            RegistrationNumber = null,
            InternalVehicleIdentifier = null,
            FactorySpecificationCode = null,
            BuildWeek = null,
            Market = null,
            ExteriorColour = null,
            Upholstery = null,
            ModelName = null,
            ModelYear = null,
            IncludesIdentifiers = false
        };
        var pack = CarHandoverPackBuilder.Build(input);
        Assert.IsFalse(pack.Files.Any(file => file.Name == CarHandoverPackBuilder.PassportFileName));
    }

    [TestMethod]
    public void SummaryEscapesHtml()
    {
        var input = Input() with { ModelName = "<script>alert(1)</script>" };
        var summary = CarHandoverPackBuilder.Build(input)
            .Files.Single(file => file.Name == CarHandoverPackBuilder.SummaryFileName).Contents;
        Assert.IsFalse(summary.Contains("<script>", StringComparison.Ordinal));
        StringAssert.Contains(summary, "&lt;script&gt;");
    }
}

[TestClass]
public sealed class CarReportPdfTests
{
    private static readonly DateTimeOffset GeneratedAt = new(2026, 12, 8, 15, 30, 0, TimeSpan.Zero);

    [TestMethod]
    public void PdfHasHeaderXrefAndEof()
    {
        var bytes = CarReportPdf.FromText("Vehicle report", "VIN: withheld\nBattery: 92.5 %", GeneratedAt);
        var text = Encoding.ASCII.GetString(bytes);
        StringAssert.StartsWith(text, "%PDF-1.4");
        StringAssert.Contains(text, "/Type /Page");
        StringAssert.Contains(text, "startxref");
        StringAssert.EndsWith(text.TrimEnd(), "%%EOF");
    }

    [TestMethod]
    public void TextIsPdfEscapedAndWrapped()
    {
        var longLine = new string('x', 200) + " (parenthesised) \\";
        var bytes = CarReportPdf.FromText("Report", longLine, GeneratedAt);
        var text = Encoding.ASCII.GetString(bytes);
        StringAssert.Contains(text, "\\(parenthesised\\)");
        Assert.IsTrue(text.Contains("xxxxxxxx", StringComparison.Ordinal));
        Assert.IsFalse(text.Contains("(200", StringComparison.Ordinal));
    }

    [TestMethod]
    public void LongReportsUseMoreThanOnePage()
    {
        var body = string.Join('\n', Enumerable.Range(0, 400).Select(index => "Line " + index));
        var text = Encoding.ASCII.GetString(CarReportPdf.FromText("Report", body, GeneratedAt));
        var pageCount = text.Split("/Type /Page ").Length - 1;
        Assert.IsTrue(pageCount > 1);
        StringAssert.Contains(text, "/Count " + pageCount);
    }

    [TestMethod]
    public void SuggestedFileNameIsFilesystemSafeAndCarriesNoVin()
    {
        var name = CarReportPdf.SuggestedFileName("Polestar 2 / BST", GeneratedAt);
        Assert.AreEqual("hisingen-Polestar 2 _ BST-report-2026-12-08.pdf", name);
        Assert.IsFalse(name.Contains('/', StringComparison.Ordinal));
    }
}
