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
}
