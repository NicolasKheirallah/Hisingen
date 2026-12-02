using Hisingen.Persistence.Diagnostics;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System.Text.Json;

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class IntegrationParityDiagnosticsTests
{
    private static readonly string[] AuthorizationAliases =
    [
        "authorization", "authorizationCode", "authorization_code", "authorization-code"
    ];

    [TestMethod]
    public void FileLogWriteRedactsACompleteQuotedCredentialAndKeepsTrailingText()
    {
        using var fixture = new LogFixture();
        var log = new FileLog(fixture.Directory);

        var message = string.Join(' ', AuthorizationAliases.Select(alias =>
            $"{alias}: \"a1\"")) + " owner=visible";
        log.Write(FileLogLevel.Warning, "review", message);

        var line = File.ReadAllText(log.FilePath);
        var parsed = DiagnosticRedaction.SingleLine(message);
        foreach (var alias in AuthorizationAliases)
        {
            StringAssert.Contains(line, $"{alias}: \"<redacted>\"", alias);
            StringAssert.Contains(parsed, $"{alias}: \"[redacted]\"", alias);
        }

        StringAssert.Contains(line, "owner=visible");
        Assert.IsFalse(line.Contains("\"a1\"", StringComparison.Ordinal), line);
        Assert.IsFalse(parsed.Contains("\"a1\"", StringComparison.Ordinal), parsed);
    }

    [TestMethod]
    public void FileLogWriteRedactsEscapedQuotesWithoutLeavingASecretSuffix()
    {
        using var fixture = new LogFixture();
        var log = new FileLog(fixture.Directory);

        var message = string.Join(' ', AuthorizationAliases.Select(alias =>
            $"{alias}=\"say \\\"{alias}\\\" tail\"")) + " result=refused";
        log.Write(FileLogLevel.Error, "review", message);

        var line = File.ReadAllText(log.FilePath);
        var parsed = DiagnosticRedaction.SingleLine(message);
        foreach (var alias in AuthorizationAliases)
        {
            StringAssert.Contains(line, $"{alias}=\"<redacted>\"", alias);
            StringAssert.Contains(parsed, $"{alias}=\"[redacted]\"", alias);
            Assert.IsFalse(line.Contains($"\\\"{alias}\\\"", StringComparison.Ordinal), alias);
            Assert.IsFalse(parsed.Contains($"\\\"{alias}\\\"", StringComparison.Ordinal), alias);
        }

        StringAssert.Contains(line, "result=refused");
        Assert.IsFalse(line.Contains("tail", StringComparison.Ordinal), line);
        Assert.IsFalse(parsed.Contains("tail", StringComparison.Ordinal), parsed);
    }

    [TestMethod]
    public void FileLogWriteRedactsCompleteJsonCredentialValues()
    {
        using var fixture = new LogFixture();
        var log = new FileLog(fixture.Directory);
        var values = AuthorizationAliases.ToDictionary(
            alias => alias,
            alias => $"say \"{alias}\" now",
            StringComparer.Ordinal);
        values["detail"] = "visible";
        var message = JsonSerializer.Serialize(values);

        log.Write(FileLogLevel.Info, "review", message);

        var line = File.ReadAllText(log.FilePath);
        var parsed = DiagnosticRedaction.SingleLine(message);
        foreach (var alias in AuthorizationAliases)
        {
            StringAssert.Contains(line, $"\"{alias}\":\"<redacted>\"", alias);
            StringAssert.Contains(parsed, $"\"{alias}\":\"[redacted]\"", alias);
            Assert.IsFalse(line.Contains($"say \\\"{alias}\\\" now", StringComparison.Ordinal), alias);
            Assert.IsFalse(parsed.Contains($"say \\\"{alias}\\\" now", StringComparison.Ordinal), alias);
        }

        StringAssert.Contains(line, """"detail":"visible"""");
        StringAssert.Contains(parsed, """"detail":"visible"""");
    }

    private sealed class LogFixture : IDisposable
    {
        public LogFixture()
        {
            Directory = Path.Combine(
                AppContext.BaseDirectory,
                "integration-parity-diagnostics-" + Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(Directory);
        }

        public string Directory { get; }

        public void Dispose()
        {
            if (System.IO.Directory.Exists(Directory))
            {
                System.IO.Directory.Delete(Directory, recursive: true);
            }
        }
    }
}
