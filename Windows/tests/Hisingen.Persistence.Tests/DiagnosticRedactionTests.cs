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
}
