using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Hisingen.Persistence.CLI;

/// <summary>
/// Pure helpers for forwarding one CLI invocation from a second launch to the running instance.
/// Nothing here touches the OS: the App layer supplies the activation arguments and the pipe.
/// </summary>
public static class CliInvocation
{
    /// <summary>True when a launch's arguments name the `cli` or `send` surface.</summary>
    public static bool IsCliInvocation(IEnumerable<string> tokens)
    {
        ArgumentNullException.ThrowIfNull(tokens);
        return tokens.Any(token =>
            string.Equals(token, "cli", StringComparison.OrdinalIgnoreCase)
            || string.Equals(token, "send", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Windows launch activation can include the executable as the first token. Keep the command
    /// surface and everything after it; ordinary first-instance argv normalization never calls this.
    /// </summary>
    public static string[] FromForwardedArguments(IReadOnlyList<string> tokens)
    {
        ArgumentNullException.ThrowIfNull(tokens);
        for (var index = 0; index < tokens.Count; index++)
        {
            if (string.Equals(tokens[index], "cli", StringComparison.OrdinalIgnoreCase)
                || string.Equals(tokens[index], "send", StringComparison.OrdinalIgnoreCase))
            {
                return tokens.Skip(index).ToArray();
            }
        }

        return [];
    }
}

/// <summary>
/// Splits a forwarded command line into argv-style tokens using the CommandLineToArgvW rules:
/// whitespace separates tokens unless quoted, `""` inside quotes is not special, and backslashes
/// are literal unless they precede a double quote.
/// </summary>
public static class CliArgumentLine
{
    public static string[] Split(string? commandLine)
    {
        if (string.IsNullOrEmpty(commandLine))
        {
            return [];
        }

        var tokens = new List<string>();
        var current = new StringBuilder();
        var inToken = false;
        var inQuotes = false;
        for (var index = 0; index < commandLine.Length; index++)
        {
            var character = commandLine[index];
            if (character == '\\')
            {
                var run = 0;
                while (index + run < commandLine.Length && commandLine[index + run] == '\\')
                {
                    run++;
                }

                inToken = true;
                var next = index + run < commandLine.Length ? commandLine[index + run] : '\0';
                if (next == '"')
                {
                    current.Append('\\', run / 2);
                    if (run % 2 == 1)
                    {
                        current.Append('"');
                    }
                    else
                    {
                        inQuotes = !inQuotes;
                    }

                    index += run;
                }
                else
                {
                    current.Append('\\', run);
                    index += run - 1;
                }

                continue;
            }

            if (character == '"')
            {
                inQuotes = !inQuotes;
                inToken = true;
                continue;
            }

            if (char.IsWhiteSpace(character) && !inQuotes)
            {
                if (inToken)
                {
                    tokens.Add(current.ToString());
                    current.Clear();
                    inToken = false;
                }

                continue;
            }

            current.Append(character);
            inToken = true;
        }

        if (inToken)
        {
            tokens.Add(current.ToString());
        }

        return tokens.ToArray();
    }
}

/// <summary>
/// The running instance's answer to a forwarded CLI invocation: the exit code the second launch
/// must return, and the exact console text it should print.
/// </summary>
public sealed record CliReply(int ExitCode, string Stdout, string Stderr)
{
    /// <summary>Highest exit code the CLI reports; mirrors the App's CliEntryPoint.ExitCode table.</summary>
    public const int MaxExitCode = 6;

    private static readonly JsonSerializerOptions WireOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public string Encode() => JsonSerializer.Serialize(new Wire(ExitCode, Stdout, Stderr), WireOptions);

    /// <summary>Returns null for anything that is not a complete, in-range reply.</summary>
    public static CliReply? Decode(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        try
        {
            var wire = JsonSerializer.Deserialize<Wire>(text, WireOptions);
            if (wire is null || wire.Stdout is null || wire.Stderr is null
                || wire.ExitCode < 0 || wire.ExitCode > MaxExitCode)
            {
                return null;
            }

            return new CliReply(wire.ExitCode, wire.Stdout, wire.Stderr);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private sealed record Wire(
        [property: JsonPropertyName("exitCode")] int ExitCode,
        [property: JsonPropertyName("stdout")] string? Stdout,
        [property: JsonPropertyName("stderr")] string? Stderr);
}
