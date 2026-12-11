using Hisingen.Persistence.Release;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class LocalReleaseAuditTests
{
    private const string FragmentPath = "changelog.d/windows-local-release-audit.added.md";
    private const string PublishScriptPath = "Windows/scripts/publish-development.ps1";
    private const string SolutionPath = "Windows/Hisingen.Windows.slnx";
    private const string WorkflowPath = ".github/workflows/windows.yml";

    private const string ValidWorkflow = """
        name: Windows
        on:
          push:
            paths: &windows-paths
              - 'changelog.d/**'
              - 'Shared/Fixtures/**'
              - 'Sources/Hisingen/Domain/**'
              - 'Sources/Hisingen/Resources/**'
              - 'Tests/HisingenTests/Fixtures/**'
              - 'Tests/HisingenTests/Unit/SharedDomainCalculationTests.swift'
              - 'Tests/HisingenTests/Unit/SharedDomainCalculationV2Tests.swift'
              - 'Tests/HisingenTests/Unit/SharedTripSegmentationTests.swift'
              - 'Tests/HisingenTests/Unit/TripSegmentationTests.swift'
          pull_request:
            paths: *windows-paths
        steps:
          - name: Validate changelog fragments
            working-directory: .
            run: python3 Scripts/changelog.py check
          - name: Check shell resources
            run: python scripts/sync-shell-resources.py --check
        """;

    [TestMethod]
    public void AllLocalChecksPassButHostedGatesRemainPending()
    {
        var result = Run(Fixture());

        Assert.AreEqual(10, result.Checks.Count);
        Assert.IsTrue(result.Checks.All(check => check.Passed), Describe(result));
        Assert.IsTrue(result.AllLocalChecksPassed, Describe(result));
        Assert.IsFalse(result.IsReadyForHostedGates, "A local audit never clears hosted gates.");
        CollectionAssert.AreEquivalent(
            new[]
            {
                LocalReleaseAuditResult.HostedCiGate,
                LocalReleaseAuditResult.SigningAuthorizationGate,
                LocalReleaseAuditResult.HardwareGate
            },
            result.PendingHostedGates.ToArray());
    }

    [TestMethod]
    public void MissingGlobalJsonFailsSdkPin()
    {
        var inputs = Fixture().Remove("Windows/global.json");

        AssertOnlyFailed(Run(inputs), LocalReleaseCheckNames.SdkPin, "missing from the tracked inputs");
    }

    [TestMethod]
    public void MalformedGlobalJsonFailsSdkPin()
    {
        var inputs = Fixture().Set("Windows/global.json", "{ \"sdk\": }\n");

        AssertOnlyFailed(Run(inputs), LocalReleaseCheckNames.SdkPin, "not valid JSON");
    }

    [TestMethod]
    public void LockedRestoreMissingFromPublishScriptFails()
    {
        var inputs = Fixture().Set(PublishScriptPath, "-p:NuGetAuditMode=all\n");

        AssertOnlyFailed(Run(inputs), LocalReleaseCheckNames.LockedRestore, "does not request a locked restore");
    }

    [TestMethod]
    public void SolutionWithoutArm64FailsPlatformCheck()
    {
        const string solution = """
            <Solution>
              <Configurations>
                <Platform Name="x64" />
              </Configurations>
            </Solution>
            """;
        var inputs = Fixture().Set(SolutionPath, solution + "\n");

        AssertOnlyFailed(Run(inputs), LocalReleaseCheckNames.Platforms, "ARM64");
    }

    [TestMethod]
    public void ResourceSyncCheckMissingFromCiFails()
    {
        var inputs = Fixture().Set(WorkflowPath,
            ValidWorkflow.Replace("sync-shell-resources.py --check", "unrelated", StringComparison.Ordinal));

        AssertOnlyFailed(Run(inputs), LocalReleaseCheckNames.ResourceSync, "does not run");
    }

    [TestMethod]
    public void NuGetAuditMissingFromPublishScriptFails()
    {
        var inputs = Fixture().Set(PublishScriptPath, "-p:RestoreLockedMode=true\n");

        AssertOnlyFailed(Run(inputs), LocalReleaseCheckNames.NuGetAudit, "NuGetAuditMode=all");
    }

    [TestMethod]
    public void TrackedVolvoSecretSourceFails()
    {
        var inputs = Fixture().Set(
            "Sources/Hisingen/Services/API/GeneratedVolvoSecrets.swift",
            "// generated\n");

        AssertOnlyFailed(Run(inputs), LocalReleaseCheckNames.NoGeneratedSecrets, "GeneratedVolvoSecrets.swift");
    }

    [TestMethod]
    public void TrackedPolestarSecretSourceFails()
    {
        var inputs = Fixture().Set(
            "Sources/Hisingen/Services/API/GeneratedPolestarSecrets.swift",
            "// generated\n");

        AssertOnlyFailed(Run(inputs), LocalReleaseCheckNames.NoGeneratedSecrets, "GeneratedPolestarSecrets.swift");
    }

    [TestMethod]
    public void TrackedVolvoSecretSourceCsFails()
    {
        var inputs = Fixture().Set(
            "Windows/src/Hisingen.App/GeneratedVolvoSecrets.cs",
            "// generated\n");

        AssertOnlyFailed(Run(inputs), LocalReleaseCheckNames.NoGeneratedSecrets, "GeneratedVolvoSecrets.cs");
    }

    [TestMethod]
    public void TrackedPolestarSecretSourceCsFails()
    {
        var inputs = Fixture().Set(
            "Windows/src/Hisingen.App/GeneratedPolestarSecrets.cs",
            "// generated\n");

        AssertOnlyFailed(Run(inputs), LocalReleaseCheckNames.NoGeneratedSecrets, "GeneratedPolestarSecrets.cs");
    }

    [TestMethod]
    public void PlaintextEnvValueInTrackedConfigFails()
    {
        var inputs = Fixture().Set("Windows/appsettings.json", "VOLVO_CLIENT_SECRET=hunter2\n");

        AssertOnlyFailed(Run(inputs), LocalReleaseCheckNames.NoPlaintextEnv, "VOLVO_CLIENT_SECRET");
    }

    [TestMethod]
    public void PlaceholderEnvValueIsNotReportedAsPlaintext()
    {
        var inputs = Fixture().Set("Windows/appsettings.json", "VOLVO_CLIENT_SECRET=${VOLVO_CLIENT_SECRET}\n");

        var result = Run(inputs);
        Assert.IsTrue(result.AllLocalChecksPassed, Describe(result));
        Assert.IsFalse(result.IsReadyForHostedGates);
    }

    [TestMethod]
    public void PlaintextValueInDotenvPathFailsEvenWithoutACredentialKey()
    {
        var inputs = Fixture().Set("Windows/.env.local", "DISPLAY_NAME=Hunter\n");

        AssertOnlyFailed(Run(inputs), LocalReleaseCheckNames.NoPlaintextEnv, "DISPLAY_NAME");
    }

    [TestMethod]
    public void NonCredentialPlaintextInRegularConfigIsNotReported()
    {
        var inputs = Fixture().Set("Windows/appsettings.json", "DISPLAY_NAME=Hunter\n");

        var result = Run(inputs);
        Assert.IsTrue(result.AllLocalChecksPassed, Describe(result));
        Assert.IsFalse(result.IsReadyForHostedGates);
    }

    [TestMethod]
    public void UnderscorePlaceholdersAreNotReportedAsPlaintext()
    {
        var inputs = Fixture().Set(
            "Windows/.env.local", "API_TOKEN=your_key_here\nCLIENT_SECRET=change_me_now\n");

        var result = Run(inputs);
        Assert.IsTrue(result.AllLocalChecksPassed, Describe(result));
        Assert.IsFalse(result.IsReadyForHostedGates);
    }

    [TestMethod]
    public void InvalidChangelogFragmentNameFails()
    {
        var inputs = Fixture()
            .Remove(FragmentPath)
            .Set("changelog.d/Bad_Name.fixed.md", "- **Fixed a local bug.** It is described here.\n");

        AssertOnlyFailed(Run(inputs), LocalReleaseCheckNames.ChangelogFragments, "name must be");
    }

    [TestMethod]
    public void InvalidChangelogFragmentLeadFails()
    {
        var inputs = Fixture().Set(FragmentPath, "a fragment without a bold lead\n");

        AssertOnlyFailed(Run(inputs), LocalReleaseCheckNames.ChangelogFragments, "first line must be");
    }

    [TestMethod]
    public void SecondBulletInChangelogFragmentFails()
    {
        var inputs = Fixture().Set(
            FragmentPath,
            "- **Added a local release audit.** It checks Windows build inputs.\n- Another bullet.\n");

        AssertOnlyFailed(Run(inputs), LocalReleaseCheckNames.ChangelogFragments, "one fragment holds one bullet");
    }

    [TestMethod]
    public void ChangelogValidationWiredInCiPasses()
    {
        var check = Run(Fixture()).Checks.Single(item => item.Name == LocalReleaseCheckNames.WindowsChangelogCi);

        Assert.IsTrue(check.Passed, check.Reason);
        StringAssert.Contains(check.Reason, "changelog.d/**");
        StringAssert.Contains(check.Reason, "changelog.py check");
    }

    [TestMethod]
    public void ChangelogTriggerMissingFromCiFails()
    {
        var inputs = Fixture().Set(WorkflowPath,
            ValidWorkflow.Replace("changelog.d/**", "unrelated", StringComparison.Ordinal));

        AssertOnlyFailed(
            Run(inputs), LocalReleaseCheckNames.WindowsChangelogCi, "does not trigger on 'changelog.d/**'");
    }

    [TestMethod]
    public void ChangelogValidationMissingFromCiFails()
    {
        var inputs = Fixture().Set(WorkflowPath,
            ValidWorkflow.Replace("changelog.py check", "unrelated", StringComparison.Ordinal));

        AssertOnlyFailed(
            Run(inputs), LocalReleaseCheckNames.WindowsChangelogCi, "does not run 'changelog.py check'");
    }

    [TestMethod]
    public void WindowsCiTriggersForSharedDomainAndVectorInputs()
    {
        var check = Run(Fixture()).Checks.Single(item => item.Name == LocalReleaseCheckNames.WindowsSharedPaths);
        Assert.IsTrue(check.Passed, check.Reason);
        var missing = Fixture().Set(WorkflowPath,
            ValidWorkflow.Replace("Tests/HisingenTests/Fixtures/**", "unrelated", StringComparison.Ordinal));
        AssertOnlyFailed(Run(missing), LocalReleaseCheckNames.WindowsSharedPaths, "is missing shared path filters");
    }

    private static LocalReleaseAuditResult Run(FakeReleaseInputs inputs) =>
        new LocalReleaseAudit(inputs.Paths, inputs.Content).Run();

    private static void AssertOnlyFailed(
        LocalReleaseAuditResult result, string expectedCheck, string expectedReason)
    {
        var failed = result.Checks.Where(check => !check.Passed).ToArray();
        Assert.AreEqual(1, failed.Length, Describe(result));
        Assert.AreEqual(expectedCheck, failed[0].Name);
        StringAssert.Contains(failed[0].Reason, expectedReason);
        Assert.IsFalse(result.IsReadyForHostedGates);
    }

    private static string Describe(LocalReleaseAuditResult result) =>
        string.Join(" | ", result.Checks.Select(check =>
            $"{check.Name}: {check.Passed} ({check.Reason})"));

    private static FakeReleaseInputs Fixture()
    {
        const string globalJson = """
            {
              "sdk": { "version": "11.0.100", "rollForward": "latestPatch" },
              "test": { "runner": "Microsoft.Testing.Platform" }
            }
            """;
        const string publishScript = """
            & dotnet publish src/Hisingen.App/Hisingen.App.csproj -c Release `
              -r win-x64 --self-contained "-p:Platform=x64" `
              '-p:RestoreLockedMode=true' '-p:NuGetAuditMode=all' --disable-build-servers
            """;
        const string solution = """
            <Solution>
              <Configurations>
                <Platform Name="x64" />
                <Platform Name="ARM64" />
              </Configurations>
            </Solution>
            """;
        const string fragment =
            "- **Added a deterministic local release audit.** It inspects Windows build inputs.\n";

        return new FakeReleaseInputs()
            .Set("Windows/global.json", globalJson + "\n")
            .Set(PublishScriptPath, publishScript + "\n")
            .Set(SolutionPath, solution + "\n")
            .Set(WorkflowPath, ValidWorkflow)
            .Set(FragmentPath, fragment);
    }

    private sealed class FakeReleaseInputs
    {
        private readonly Dictionary<string, string> files = new(StringComparer.OrdinalIgnoreCase);

        public IReleasePathReader Paths => new FakePathReader(files.Keys.ToArray());

        public IReleaseContentReader Content => new FakeContentReader(files);

        public FakeReleaseInputs Set(string path, string content)
        {
            files[Normalize(path)] = content;
            return this;
        }

        public FakeReleaseInputs Remove(string path)
        {
            files.Remove(Normalize(path));
            return this;
        }

        private static string Normalize(string path) => path.Replace('\\', '/');
    }

    private sealed class FakePathReader(string[] tracked) : IReleasePathReader
    {
        public IReadOnlyList<string> TrackedPaths => tracked;
    }

    private sealed class FakeContentReader(IReadOnlyDictionary<string, string> files) : IReleaseContentReader
    {
        public string? Read(string path) => files.TryGetValue(path, out var text) ? text : null;
    }
}
