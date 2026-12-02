using Hisingen.Domain;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Domain.Tests;

[TestClass]
public sealed class MiscDomainBugFixTests
{
    private const string FakeVin = "YV1FAKE0000000001";

    [TestMethod]
    public void RedactVinsMasksSeventeenCharacterVinsInsideDiagnosticText()
    {
        var redacted = DiagnosticRedactor.RedactVins($"refresh failed for {FakeVin} at step two");

        Assert.IsFalse(redacted.Contains(FakeVin, StringComparison.Ordinal));
        Assert.AreEqual($"refresh failed for {DiagnosticRedactor.VinMask} at step two", redacted);
    }

    [TestMethod]
    public void RedactVinsLeavesLongerTokensAloneAndMasksLowerCaseVins()
    {
        // 18 characters: not a VIN, so the match must not chop it up.
        Assert.AreEqual("YV1FAKE00000000001", DiagnosticRedactor.RedactVins("YV1FAKE00000000001"));
        // Letters I, O and Q are not part of the VIN alphabet.
        Assert.AreEqual("IIIIIIIIIIIIIIIII", DiagnosticRedactor.RedactVins("IIIIIIIIIIIIIIIII"));
        Assert.AreEqual(string.Empty, DiagnosticRedactor.RedactVins(null));
        // A service may echo the VIN in lower case; it is still a VIN.
        Assert.AreEqual(DiagnosticRedactor.VinMask,
            DiagnosticRedactor.RedactVins(FakeVin.ToLowerInvariant()));
    }
}
