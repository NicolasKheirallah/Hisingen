using System.Text;
using System.Text.RegularExpressions;

namespace Hisingen.Persistence.Diagnostics;

public static class DiagnosticRedaction
{
    // Same VIN shape as DiagnosticRedactor: bounded by any letter/digit (so a longer
    // CamelCase identifier is never cut at 17 characters), any case mixture, and requiring at
    // least one digit, so a 17-letter label is kept while a digit-carrying VIN echo in any
    // casing is still masked.
    private static readonly Regex Vin = new(
        @"(?<![A-Za-z0-9])(?=[A-HJ-NPR-Za-hj-npr-z0-9]{0,16}\d)[A-HJ-NPR-Za-hj-npr-z0-9]{17}(?![A-Za-z0-9])",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex Token = new(
        @"[A-Za-z0-9_+./=-]{20,}", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex Path = new(
        @"(?:[A-Za-z]:[\\/]|\\\\)[^\s:]+", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly string[] SensitiveNames =
        new[]
        {
            "authorization_code", "authorization-code", "authorizationCode", "authorization",
            "client_secret", "client-secret", "clientSecret",
            "access_token", "access-token", "accessToken",
            "refresh_token", "refresh-token", "refreshToken",
            "oauth_code", "oauth-code", "oauthCode",
            "code_verifier", "code-verifier", "codeVerifier",
            "device_code", "device-code", "deviceCode",
            "id_token", "id-token", "idToken",
            "api_key", "api-key", "apiKey",
            "password", "passwd", "secret", "token", "code"
        }
        .OrderByDescending(alias => alias.Length)
        .ThenBy(alias => alias, StringComparer.Ordinal)
        .ToArray();

    public static string SingleLine(string? message) => Sanitize(message, redactTokens: true);

    /// <summary>
    /// Sanitizes a known diagnostic label (a stage name or exception type). It still removes
    /// paths, VINs and credential assignments, but it does not treat a long identifier as a
    /// bearer token: names such as "notification-register" and "HttpRequestException" are the
    /// labels a support log needs to keep.
    /// </summary>
    public static string Label(string? value) => Sanitize(value, redactTokens: false);

    private static string Sanitize(string? message, bool redactTokens)
    {
        var line = (message ?? string.Empty).Replace('\r', ' ').Replace('\n', ' ');
        line = Path.Replace(line, "[path]");
        line = Vin.Replace(line, "[vin]");
        line = RedactCredentialValues(line, "[redacted]");
        if (redactTokens)
        {
            line = Token.Replace(line, "[redacted]");
        }

        return line.Length <= 240 ? line : line[..240] + "...";
    }

    /// <summary>
    /// Runs the structured credential-value parser without the path, identifier or length policy
    /// used by <see cref="SingleLine"/>. Logging callers can supply their historical marker and
    /// keep the older regex as a fallback without losing quoted or escaped suffixes.
    /// </summary>
    internal static string RedactCredentialValues(string? text, string replacement)
    {
        var input = text ?? string.Empty;
        if (string.IsNullOrEmpty(input))
        {
            return string.Empty;
        }

        try
        {
            return RedactAssignments(input, replacement ?? string.Empty);
        }
        catch (Exception)
        {
            // Fail closed: a parser failure must never hand the unscrubbed text (which may
            // carry a credential) to a log line. The whole value is replaced by the caller's
            // marker; losing one diagnostic line beats leaking a secret.
            return string.IsNullOrWhiteSpace(replacement) ? "[redacted]" : replacement;
        }
    }

    private static string RedactAssignments(string input, string replacement)
    {
        var result = new StringBuilder(input.Length);
        for (var index = 0; index < input.Length;)
        {
            if (!TryReadSensitiveAssignment(input, index, out var nameEnd, out var separatorEnd,
                    out var valueEnd, out var quote))
            {
                result.Append(input[index]);
                index++;
                continue;
            }

            result.Append(input, index, separatorEnd - index);
            if (quote is '"' or '\'')
            {
                result.Append(quote);
                result.Append(replacement);
                result.Append(quote);
            }
            else
            {
                result.Append(replacement);
            }

            index = valueEnd;
        }

        return result.ToString();
    }

    private static bool TryReadSensitiveAssignment(
        string text,
        int start,
        out int nameEnd,
        out int separatorEnd,
        out int valueEnd,
        out char? quote)
    {
        nameEnd = separatorEnd = valueEnd = start;
        quote = null;
        if (start > 0 && IsIdentifierCharacter(text[start - 1]))
        {
            return false;
        }

        foreach (var alias in SensitiveNames)
        {
            if (!text.AsSpan(start).StartsWith(alias, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            nameEnd = start + alias.Length;
            if (nameEnd < text.Length && IsIdentifierCharacter(text[nameEnd]))
            {
                continue;
            }

            var cursor = nameEnd;
            if (cursor < text.Length && text[cursor] is '"' or '\'')
            {
                cursor++;
            }

            while (cursor < text.Length && char.IsWhiteSpace(text[cursor]))
            {
                cursor++;
            }

            if (cursor >= text.Length || text[cursor] is not (':' or '='))
            {
                continue;
            }

            cursor++;
            while (cursor < text.Length && char.IsWhiteSpace(text[cursor]))
            {
                cursor++;
            }

            separatorEnd = cursor;
            if (TryReadSensitiveValue(text, cursor, alias, out valueEnd, out quote))
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryReadSensitiveValue(
        string text,
        int cursor,
        string matched,
        out int valueEnd,
        out char? quote)
    {
        valueEnd = cursor;
        quote = null;
        if (cursor >= text.Length)
        {
            return true;
        }

        var opener = text[cursor];
        if (opener is '"' or '\'')
        {
            quote = opener;
            valueEnd = QuotedValueEnd(text, cursor, opener);
            return true;
        }

        if (opener is '{' or '[')
        {
            valueEnd = StructuredValueEnd(text, cursor);
            return true;
        }

        var unquotedEnd = cursor;
        if (matched.StartsWith("authorization", StringComparison.OrdinalIgnoreCase))
        {
            var schemeEnd = unquotedEnd;
            while (schemeEnd < text.Length && !char.IsWhiteSpace(text[schemeEnd])
                && text[schemeEnd] is not ('&' or ',' or ';' or '}' or ']')
                && !IsEscapedLineMarker(text, schemeEnd))
            {
                schemeEnd++;
            }

            var scheme = text.AsSpan(unquotedEnd, schemeEnd - unquotedEnd);
            if (scheme.Equals("Bearer", StringComparison.OrdinalIgnoreCase)
                || scheme.Equals("Basic", StringComparison.OrdinalIgnoreCase)
                || scheme.Equals("Digest", StringComparison.OrdinalIgnoreCase)
                || scheme.Equals("Negotiate", StringComparison.OrdinalIgnoreCase)
                || scheme.Equals("NTLM", StringComparison.OrdinalIgnoreCase))
            {
                var tokenStart = schemeEnd;
                while (tokenStart < text.Length && char.IsWhiteSpace(text[tokenStart]))
                {
                    tokenStart++;
                }

                unquotedEnd = tokenStart;
            }
        }

        while (unquotedEnd < text.Length
            && !char.IsWhiteSpace(text[unquotedEnd])
            && text[unquotedEnd] is not ('&' or ',' or ';' or '}' or ']')
            && !IsEscapedLineMarker(text, unquotedEnd))
        {
            unquotedEnd++;
        }

        valueEnd = Math.Max(cursor + 1, unquotedEnd);
        return true;
    }

    private static int QuotedValueEnd(string text, int start, char quote)
    {
        for (var index = start + 1; index < text.Length; index++)
        {
            if (text[index] == '\\')
            {
                index++;
                continue;
            }

            if (text[index] == quote)
            {
                return index + 1;
            }
        }

        return text.Length;
    }

    private static int StructuredValueEnd(string text, int start)
    {
        var stack = new Stack<char>();
        char? quote = null;
        for (var index = start; index < text.Length; index++)
        {
            var character = text[index];
            if (quote is { } activeQuote)
            {
                if (character == '\\')
                {
                    index++;
                }
                else if (character == activeQuote)
                {
                    quote = null;
                }

                continue;
            }

            if (character is '"' or '\'')
            {
                quote = character;
            }
            else if (character == '{' || character == '[')
            {
                stack.Push(character);
            }
            else if (character == '}' || character == ']')
            {
                if (stack.Count == 0)
                {
                    return index;
                }

                var opener = stack.Pop();
                if ((opener == '{' && character != '}') || (opener == '[' && character != ']'))
                {
                    return index;
                }

                if (stack.Count == 0)
                {
                    return index + 1;
                }
            }
        }

        return text.Length;
    }

    private static bool IsIdentifierCharacter(char character) =>
        char.IsLetterOrDigit(character) || character is '_' or '-';

    private static bool IsEscapedLineMarker(string text, int index) =>
        text[index] == '\\'
        && index + 1 < text.Length
        && text[index + 1] is 'n' or 'r';
}
