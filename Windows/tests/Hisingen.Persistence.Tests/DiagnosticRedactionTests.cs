using Hisingen.Domain;
using Hisingen.Persistence.Diagnostics;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class DiagnosticRedactionTests
{
    [TestMethod]
    public void StartupMessageMasksVehicleIdentificationWithOtherSensitiveFields()
    {
        var message = "Vehicle wvwzzza1zj0000001\nPath C:\\Private\\test Credential abcdefghijklmnopqrstuvwxyz";

        Assert.AreEqual("Vehicle [vin] Path [path] Credential [redacted]",
            DiagnosticRedaction.SingleLine(message));
    }

    [TestMethod]
    public void LabelKeepsDiagnosticStageNamesAndExceptionTypes()
    {
        Assert.AreEqual("notification-register", DiagnosticRedaction.Label("notification-register"));
        Assert.AreEqual("global-hotkey-register", DiagnosticRedaction.Label("global-hotkey-register"));
        Assert.AreEqual("InvalidOperationException", DiagnosticRedaction.Label("InvalidOperationException"));
        Assert.AreEqual("HttpRequestException", DiagnosticRedaction.Label("HttpRequestException"));
    }

    [TestMethod]
    public void LabelStillMasksVehicleIdentityPathAndCredentialValue()
    {
        Assert.AreEqual("[vin]", DiagnosticRedaction.Label("wvwzzza1zj0000001"));
        Assert.AreEqual("[path]", DiagnosticRedaction.Label("C:\\Private\\hisingen.log"));
        Assert.AreEqual("secret=[redacted]",
            DiagnosticRedaction.Label("secret=abcdefghijklmnopqrstuvwxyz"));
    }

    [TestMethod]
    public void SingleLineStillRedactsLongOpaqueTokens()
    {
        Assert.AreEqual("[redacted]",
            DiagnosticRedaction.SingleLine("abcdefghijklmnopqrstuvwxyz012345"));
    }

    [TestMethod]
    public void VinMaskingLeavesCamelCaseIdentifiersAlone()
    {
        // Regression: the VIN-shaped pattern used to cut "RefusedFutureVersion" at 17
        // characters because the following "i" was not in the VIN alphabet, so the negative
        // lookahead passed mid-word. The boundary must be any letter or digit.
        Assert.AreEqual("RefusedFutureVersion",
            DiagnosticRedactor.RedactVins("RefusedFutureVersion"));
        Assert.AreEqual("RefusedFutureVersion",
            DiagnosticRedaction.Label("RefusedFutureVersion"));
        Assert.AreEqual("action RefusedFutureVersion refused",
            FileLog.SanitizeLine("action RefusedFutureVersion refused"));

        // A mixed-case identifier of exactly 17 VIN-alphabet letters and no digit is a label,
        // not a VIN, so it stays visible; case alone no longer decides the mask.
        Assert.AreEqual("DeleteSavedStates",
            DiagnosticRedactor.RedactVins("DeleteSavedStates"));
        Assert.AreEqual("DeleteSavedStates",
            DiagnosticRedaction.Label("DeleteSavedStates"));
    }

    [TestMethod]
    public void VinMaskingStillMasksUpperAndLowerCaseVins()
    {
        Assert.AreEqual("car [vin] ok",
            DiagnosticRedactor.RedactVins("car YV1FAKE0000000001 ok"));
        Assert.AreEqual("[vin]",
            DiagnosticRedactor.RedactVins("yv1fake0000000001"));
        // Any case mixture carrying a digit masks too, in both copies of the pattern.
        Assert.AreEqual("car [vin] ok",
            DiagnosticRedactor.RedactVins("car Yv1Fake0000000001 ok"));
        Assert.AreEqual("[vin]",
            DiagnosticRedaction.Label("Yv1Fake0000000001"));
        Assert.AreEqual("[vin]",
            DiagnosticRedaction.Label("YV1RS61R5N1234567"));
        Assert.AreEqual("car [vin] ok",
            FileLog.SanitizeLine("car YV1FAKE0000000001 ok"));
    }

    [TestMethod]
    public void BareTokenMaskingMasksUnkeyedDigitCarryingTokens()
    {
        Assert.AreEqual("caller <redacted> done",
            FileLog.SanitizeLine("caller Ab3dEf7hIjKlMnOpQrStUv done"));
        Assert.AreEqual("<redacted>",
            FileLog.SanitizeLine("a1b2c3d4e5f6g7h8i9j0"));
        Assert.AreEqual("key <redacted> done",
            FileLog.SanitizeLine("key Ab3dEf7h+QwErTyUiOp1234 done"));

        // Masking is a fixed point, which the export audit's safe-line check relies on.
        var masked = FileLog.SanitizeLine("caller Ab3dEf7hIjKlMnOpQrStUv done");
        Assert.AreEqual(masked, FileLog.SanitizeLine(masked));
    }

    [TestMethod]
    public void BareTokenMaskingLeavesLongIdentifiersAndNumbersAlone()
    {
        // Exception type names appear in every logged exception; they carry no digit and
        // are identifiers, not credentials.
        Assert.AreEqual("fault InvalidOperationException again",
            FileLog.SanitizeLine("fault InvalidOperationException again"));
        Assert.AreEqual("fault System.InvalidOperationException again",
            FileLog.SanitizeLine("fault System.InvalidOperationException again"));
        Assert.AreEqual("count 123456789012345678901234 done",
            FileLog.SanitizeLine("count 123456789012345678901234 done"));
        Assert.AreEqual("caller a1b2c3d4e5f6g7h8i9j done",
            FileLog.SanitizeLine("caller a1b2c3d4e5f6g7h8i9j done"));
    }

    [TestMethod]
    public void CredentialParserStillMasksQuotedValuesAndKeepsTrailingText()
    {
        // Success path of the structured parser (its failure path has no test seam and is
        // source-verified fail-closed): quoted credential values are consumed whole.
        Assert.AreEqual("password: \"[redacted]\" owner=visible",
            DiagnosticRedaction.RedactCredentialValues(
                "password: \"hello world\" owner=visible", "[redacted]"));
    }
}
