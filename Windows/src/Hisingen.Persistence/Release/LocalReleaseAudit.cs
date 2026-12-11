using System.Text.Json;

namespace Hisingen.Persistence.Release;

/// <summary>Stable names for the checks reported by <see cref="LocalReleaseAudit"/>.</summary>
public static class LocalReleaseCheckNames
{
    public const string SdkPin = "SDK pin in global.json";
    public const string LockedRestore = "Locked restore in build scripts";
    public const string Platforms = "x64 and ARM64 solution platforms";
    public const string ResourceSync = "Resource sync check in CI";
    public const string NuGetAudit = "NuGet audit enabled";
    public const string NoGeneratedSecrets = "No tracked generated secret sources";
    public const string NoPlaintextEnv = "No plaintext .env values in tracked config";
    public const string ChangelogFragments = "Changelog fragment validity";
    public const string WindowsChangelogCi = "Changelog validation in Windows CI";
    public const string WindowsSharedPaths = "Shared Swift and fixture paths in Windows CI";
}

/// <summary>The tracked file names the audit inspects, supplied by the caller.</summary>
public interface IReleasePathReader
{
    IReadOnlyList<string> TrackedPaths { get; }
}

/// <summary>Text of a tracked file, supplied by the caller; null means the file is absent.</summary>
public interface IReleaseContentReader
{
    string? Read(string path);
}

/// <summary>One local check outcome: what was checked, whether it passed and why.</summary>
public readonly record struct LocalReleaseCheck(string Name, bool Passed, string Reason)
{
    public static LocalReleaseCheck Pass(string name, string reason) => new(name, true, reason);

    public static LocalReleaseCheck Fail(string name, string reason) => new(name, false, reason);
}

/// <summary>The collected local outcomes and the gates this audit deliberately does not clear.</summary>
public sealed record LocalReleaseAuditResult(IReadOnlyList<LocalReleaseCheck> Checks)
{
    public const string HostedCiGate = "hosted Windows CI";
    public const string SigningAuthorizationGate = "signing authorization";
    public const string HardwareGate = "x64/ARM64 hardware smoke checks";

    /// <summary>Every individual local check passed.</summary>
    public bool AllLocalChecksPassed => Checks.Count > 0 && Checks.All(check => check.Passed);

    public IReadOnlyList<string> PendingHostedGates =>
        [HostedCiGate, SigningAuthorizationGate, HardwareGate];

    /// <summary>
    /// Always false. A local audit checks build inputs only; hosted CI, signing authorization and
    /// hardware smoke checks remain pending and are outside its scope, so it never claims release
    /// readiness even when every local check passes.
    /// </summary>
    public bool IsReadyForHostedGates => false;
}

/// <summary>
/// Deterministic, read-only inspection of the Windows build inputs. Readers are injected so the
/// audit runs against fake content in tests and never performs a build, release, signing or network
/// action.
/// </summary>
public sealed class LocalReleaseAudit
{
    private const string GlobalJsonPath = "Windows/global.json";
    private const string PublishScriptPath = "Windows/scripts/publish-development.ps1";
    private const string SolutionPath = "Windows/Hisingen.Windows.slnx";
    private const string WorkflowPath = ".github/workflows/windows.yml";
    private const string ChangelogDirectory = "changelog.d/";

    private static readonly string[] GeneratedSecretFileNames =
        ["GeneratedVolvoSecrets.swift", "GeneratedPolestarSecrets.swift",
         "GeneratedVolvoSecrets.cs", "GeneratedPolestarSecrets.cs"];

    private static readonly string[] ConfigSuffixes =
        [".json", ".config", ".yml", ".yaml", ".props", ".targets", ".csproj", ".slnx", ".ps1", ".py"];

    private static readonly string[] FragmentTypes = ["added", "changed", "fixed", "removed", "security"];

    private static readonly string[] PlaceholderValues =
        ["example", "changeme", "placeholder", "your-", "your_", "change_me", "xxx", "todo"];

    private readonly IReleasePathReader paths;
    private readonly IReleaseContentReader content;

    public LocalReleaseAudit(IReleasePathReader paths, IReleaseContentReader content)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(content);
        this.paths = paths;
        this.content = content;
    }

    public LocalReleaseAuditResult Run()
    {
        var checks = new[]
        {
            CheckSdkPin(),
            CheckLockedRestore(),
            CheckPlatforms(),
            CheckResourceSync(),
            CheckNuGetAudit(),
            CheckNoGeneratedSecrets(),
            CheckNoPlaintextEnvValues(),
            CheckChangelogFragments(),
            CheckWindowsChangelogCi(),
            CheckWindowsSharedPaths()
        };
        return new LocalReleaseAuditResult(checks);
    }

    private LocalReleaseCheck CheckSdkPin()
    {
        var text = Text(GlobalJsonPath);
        if (text is null)
        {
            return LocalReleaseCheck.Fail(LocalReleaseCheckNames.SdkPin,
                $"{GlobalJsonPath} is missing from the tracked inputs.");
        }

        try
        {
            using var document = JsonDocument.Parse(text);
            var version = document.RootElement.TryGetProperty("sdk", out var sdk)
                && sdk.ValueKind == JsonValueKind.Object
                && sdk.TryGetProperty("version", out var pinned)
                ? pinned.GetString()
                : null;
            if (!string.IsNullOrWhiteSpace(version))
            {
                return LocalReleaseCheck.Pass(LocalReleaseCheckNames.SdkPin,
                    $"global.json pins SDK {version}.");
            }
        }
        catch (JsonException error)
        {
            return LocalReleaseCheck.Fail(LocalReleaseCheckNames.SdkPin,
                $"global.json is not valid JSON: {error.Message}");
        }

        return LocalReleaseCheck.Fail(LocalReleaseCheckNames.SdkPin,
            "global.json does not declare a non-empty sdk.version.");
    }

    private LocalReleaseCheck CheckLockedRestore()
    {
        var text = Text(PublishScriptPath);
        if (text is null)
        {
            return LocalReleaseCheck.Fail(LocalReleaseCheckNames.LockedRestore,
                $"{PublishScriptPath} is missing from the tracked inputs.");
        }

        return HasToken(text, "RestoreLockedMode=true") || HasToken(text, "--locked-mode")
            ? LocalReleaseCheck.Pass(LocalReleaseCheckNames.LockedRestore,
                "The development publish script requests a locked restore.")
            : LocalReleaseCheck.Fail(LocalReleaseCheckNames.LockedRestore,
                $"{PublishScriptPath} does not request a locked restore.");
    }

    private LocalReleaseCheck CheckPlatforms()
    {
        var text = Text(SolutionPath);
        if (text is null)
        {
            return LocalReleaseCheck.Fail(LocalReleaseCheckNames.Platforms,
                $"{SolutionPath} is missing from the tracked inputs.");
        }

        var missing = new[] { "x64", "ARM64" }
            .Where(platform => !HasToken(text, $"<Platform Name=\"{platform}\""))
            .ToArray();
        return missing.Length == 0
            ? LocalReleaseCheck.Pass(LocalReleaseCheckNames.Platforms,
                "The solution declares both x64 and ARM64 platforms.")
            : LocalReleaseCheck.Fail(LocalReleaseCheckNames.Platforms,
                $"The solution does not declare: {string.Join(", ", missing)}.");
    }

    private LocalReleaseCheck CheckResourceSync()
    {
        var text = Text(WorkflowPath);
        if (text is null)
        {
            return LocalReleaseCheck.Fail(LocalReleaseCheckNames.ResourceSync,
                $"{WorkflowPath} is missing from the tracked inputs.");
        }

        return HasToken(text, "sync-shell-resources.py --check")
            ? LocalReleaseCheck.Pass(LocalReleaseCheckNames.ResourceSync,
                "CI runs the shell resource check in verification mode.")
            : LocalReleaseCheck.Fail(LocalReleaseCheckNames.ResourceSync,
                $"{WorkflowPath} does not run 'sync-shell-resources.py --check'.");
    }

    private LocalReleaseCheck CheckNuGetAudit()
    {
        var text = Text(PublishScriptPath);
        if (text is null)
        {
            return LocalReleaseCheck.Fail(LocalReleaseCheckNames.NuGetAudit,
                $"{PublishScriptPath} is missing from the tracked inputs.");
        }

        return HasToken(text, "NuGetAuditMode=all")
            ? LocalReleaseCheck.Pass(LocalReleaseCheckNames.NuGetAudit,
                "The publish script enables the full NuGet audit.")
            : LocalReleaseCheck.Fail(LocalReleaseCheckNames.NuGetAudit,
                $"{PublishScriptPath} does not set 'NuGetAuditMode=all'.");
    }

    private LocalReleaseCheck CheckNoGeneratedSecrets()
    {
        var tracked = TrackedPaths();
        var found = tracked.FirstOrDefault(path =>
            GeneratedSecretFileNames.Any(name =>
                path.EndsWith("/" + name, StringComparison.OrdinalIgnoreCase)
                || path.Equals(name, StringComparison.OrdinalIgnoreCase)));
        return found is null
            ? LocalReleaseCheck.Pass(LocalReleaseCheckNames.NoGeneratedSecrets,
                "No generated secret source file is tracked.")
            : LocalReleaseCheck.Fail(LocalReleaseCheckNames.NoGeneratedSecrets,
                $"Generated secret source is tracked: {found}.");
    }

    private LocalReleaseCheck CheckNoPlaintextEnvValues()
    {
        var offenders = new List<string>();
        foreach (var path in TrackedPaths().Where(IsConfigPath))
        {
            var text = Text(path);
            if (text is null)
            {
                continue;
            }

            foreach (var line in text.Split('\n'))
            {
                if (TryFindPlaintextEnvValue(line, out var key)
                    && (IsDotenvPath(path) || IsCredentialKey(key)))
                {
                    offenders.Add($"{path}: {key}");
                }
            }
        }

        return offenders.Count == 0
            ? LocalReleaseCheck.Pass(LocalReleaseCheckNames.NoPlaintextEnv,
                "No tracked config contains a plaintext .env assignment.")
            : LocalReleaseCheck.Fail(LocalReleaseCheckNames.NoPlaintextEnv,
                $"Plaintext .env values: {string.Join("; ", offenders)}.");
    }

    private LocalReleaseCheck CheckChangelogFragments()
    {
        var fragments = TrackedPaths()
            .Where(path => path.StartsWith(ChangelogDirectory, StringComparison.OrdinalIgnoreCase)
                && path.EndsWith(".md", StringComparison.OrdinalIgnoreCase)
                && !path.EndsWith("/README.md", StringComparison.OrdinalIgnoreCase)
                && !path.Equals(ChangelogDirectory + "README.md", StringComparison.OrdinalIgnoreCase))
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (fragments.Length == 0)
        {
            return LocalReleaseCheck.Pass(LocalReleaseCheckNames.ChangelogFragments,
                "No changelog fragments to validate.");
        }

        var problems = new List<string>();
        foreach (var fragment in fragments)
        {
            var text = Text(fragment);
            if (text is null)
            {
                problems.Add($"{fragment}: file is tracked but its content is unavailable");
                continue;
            }

            problems.AddRange(FragmentProblems(fragment, text).Select(problem => $"{fragment}: {problem}"));
        }

        return problems.Count == 0
            ? LocalReleaseCheck.Pass(LocalReleaseCheckNames.ChangelogFragments,
                $"{fragments.Length} changelog fragment(s) are valid.")
            : LocalReleaseCheck.Fail(LocalReleaseCheckNames.ChangelogFragments, string.Join("; ", problems));
    }

    private LocalReleaseCheck CheckWindowsChangelogCi()
    {
        var text = Text(WorkflowPath);
        if (text is null)
        {
            return LocalReleaseCheck.Fail(LocalReleaseCheckNames.WindowsChangelogCi,
                $"{WorkflowPath} is missing from the tracked inputs.");
        }

        var problems = new List<string>();
        if (!HasToken(text, "changelog.d/**"))
        {
            problems.Add($"{WorkflowPath} does not trigger on 'changelog.d/**'");
        }

        if (!HasToken(text, "changelog.py check"))
        {
            problems.Add($"{WorkflowPath} does not run 'changelog.py check'");
        }

        return problems.Count == 0
            ? LocalReleaseCheck.Pass(LocalReleaseCheckNames.WindowsChangelogCi,
                "CI triggers on changelog.d/** and runs 'changelog.py check'.")
            : LocalReleaseCheck.Fail(LocalReleaseCheckNames.WindowsChangelogCi, string.Join("; ", problems));
    }

    private LocalReleaseCheck CheckWindowsSharedPaths()
    {
        var text = Text(WorkflowPath);
        if (text is null)
        {
            return LocalReleaseCheck.Fail(LocalReleaseCheckNames.WindowsSharedPaths,
                $"{WorkflowPath} is missing from the tracked inputs.");
        }

        var required = new[]
        {
            "Shared/Fixtures/**",
            "Sources/Hisingen/Domain/**",
            "Sources/Hisingen/Resources/**",
            "Tests/HisingenTests/Fixtures/**",
            "Tests/HisingenTests/Unit/SharedDomainCalculationTests.swift",
            "Tests/HisingenTests/Unit/SharedDomainCalculationV2Tests.swift",
            "Tests/HisingenTests/Unit/SharedTripSegmentationTests.swift",
            "Tests/HisingenTests/Unit/TripSegmentationTests.swift"
        };
        var missing = required.Where(path => !HasToken(text, path)).ToArray();
        return missing.Length == 0
            ? LocalReleaseCheck.Pass(LocalReleaseCheckNames.WindowsSharedPaths,
                "Windows CI triggers for shared fixture, domain, resource and Swift contract-test inputs.")
            : LocalReleaseCheck.Fail(LocalReleaseCheckNames.WindowsSharedPaths,
                $"{WorkflowPath} is missing shared path filters: {string.Join(", ", missing)}.");
    }

    private static IReadOnlyList<string> FragmentProblems(string path, string text)
    {
        var problems = new List<string>();
        var name = path[(path.LastIndexOf('/') + 1)..];
        var parts = name.Split('.');
        if (parts.Length != 3 || parts[2] != "md" || !IsSlug(parts[0])
            || !FragmentTypes.Contains(parts[1], StringComparer.Ordinal))
        {
            problems.Add("name must be <slug>.<added|changed|fixed|removed|security>.md");
        }

        var normalized = text.Replace("\r\n", "\n");
        if (!normalized.EndsWith('\n') || normalized.EndsWith("\n\n"))
        {
            problems.Add("must end with exactly one newline");
        }

        var lines = normalized.EndsWith('\n') ? normalized[..^1].Split('\n') : normalized.Split('\n');
        if (lines.Length == 0 || !ValidLead(lines[0]))
        {
            problems.Add("first line must be '- **Short sentence.** Then the explanation.'");
        }

        for (var index = 1; index < lines.Length; index++)
        {
            var line = lines[index];
            if (line.Length == 0)
            {
                problems.Add($"line {index + 1}: one entry is one paragraph, with no blank lines");
                continue;
            }

            if (!line.StartsWith("  ", StringComparison.Ordinal)
                || line.StartsWith("   ", StringComparison.Ordinal))
            {
                problems.Add($"line {index + 1}: continuation lines are indented by exactly two spaces");
            }

            if (line.StartsWith("#", StringComparison.Ordinal)
                || line.StartsWith("- ", StringComparison.Ordinal)
                || line.StartsWith("* ", StringComparison.Ordinal))
            {
                problems.Add($"line {index + 1}: one fragment holds one bullet and no headings");
            }
        }

        if (text.Contains('\t'))
        {
            problems.Add("no tabs");
        }

        return problems;
    }

    private static bool ValidLead(string line)
    {
        if (!line.StartsWith("- **", StringComparison.Ordinal))
        {
            return false;
        }

        var close = line.IndexOf("**", 4, StringComparison.Ordinal);
        return close > 4
            && line[close - 1] == '.'
            && close + 3 < line.Length
            && line[close + 2] == ' '
            && !char.IsWhiteSpace(line[close + 3]);
    }

    private static bool IsSlug(string value)
    {
        if (value.Length == 0 || !IsSlugCharacter(value[0], allowHyphen: false))
        {
            return false;
        }

        return value.All(character => IsSlugCharacter(character, allowHyphen: true));
    }

    private static bool IsSlugCharacter(char character, bool allowHyphen) =>
        (character is >= 'a' and <= 'z' or >= '0' and <= '9') || (allowHyphen && character == '-');

    private static bool IsEnvKey(string candidate)
    {
        if (candidate.Length < 3 || !candidate.Contains('_') || candidate[0] is < 'A' or > 'Z')
        {
            return false;
        }

        return candidate.All(character => character is >= 'A' and <= 'Z' or >= '0' and <= '9' or '_');
    }

    private static bool TryFindPlaintextEnvValue(string line, out string key)
    {
        key = string.Empty;
        var trimmed = line.Trim();
        if (trimmed.Length == 0 || trimmed[0] is '#' or '/' or ';' or '[')
        {
            return false;
        }

        var equals = trimmed.IndexOf('=');
        if (equals <= 0)
        {
            return false;
        }

        var candidate = trimmed[..equals].Trim();
        if (!IsEnvKey(candidate))
        {
            return false;
        }

        var value = trimmed[(equals + 1)..].Trim().Trim('"', '\'');
        if (value.Length == 0 || value[0] is '$' or '<' or '%'
            || PlaceholderValues.Any(placeholder =>
                value.StartsWith(placeholder, StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        key = candidate;
        return true;
    }

    private static bool IsCredentialKey(string key) =>
        key.EndsWith("_SECRET", StringComparison.Ordinal)
        || key.EndsWith("_SECRET_KEY", StringComparison.Ordinal)
        || key.EndsWith("_PASSWORD", StringComparison.Ordinal)
        || key.EndsWith("_PASS", StringComparison.Ordinal)
        || key.EndsWith("_TOKEN", StringComparison.Ordinal)
        || key.EndsWith("_API_KEY", StringComparison.Ordinal)
        || key.EndsWith("_VCC_KEY", StringComparison.Ordinal);

    private static bool IsDotenvPath(string path) =>
        path[(path.LastIndexOf('/') + 1)..].StartsWith(".env", StringComparison.OrdinalIgnoreCase);

    private static bool IsConfigPath(string path) =>
        ConfigSuffixes.Any(suffix => path.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
        || IsDotenvPath(path);

    private static bool HasToken(string text, string token) =>
        text.Contains(token, StringComparison.OrdinalIgnoreCase);

    private IReadOnlyList<string> TrackedPaths() => paths.TrackedPaths.Select(NormalizePath).ToArray();

    private string? Text(string path) => content.Read(NormalizePath(path));

    private static string NormalizePath(string path)
    {
        var value = path.Replace('\\', '/');
        while (value.StartsWith("./", StringComparison.Ordinal))
        {
            value = value[2..];
        }

        return value.TrimStart('/');
    }
}
