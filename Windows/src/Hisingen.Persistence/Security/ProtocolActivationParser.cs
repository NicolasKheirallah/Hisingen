using System;
using System.Collections.Generic;

namespace Hisingen.Persistence.Security;

/// <summary>
/// Pure extraction of the fields an inbound protocol-activation callback carries. It has no WinRT
/// or UI dependency, holds no state and performs no I/O, so parsing the same URI twice returns the
/// same fields and cannot consume or replay a live flow. Acceptance remains the OAuthCallbackAuthority's
/// decision; this helper only separates what the host routes on.
/// </summary>
public static class ProtocolActivationParser
{
    // The keys OAuthCallbackAuthority.Complete accepts (including the inert PingFederate `uid`
    // subject), plus two routing hints. Every other key is refused outright. None of these auxiliary
    // values are authorization inputs or are forwarded into storage or diagnostics.
    private static readonly HashSet<string> AllowedQueryKeys =
        new((string[])["code", "state", "error", "error_description", "grant", "account", "uid",
                "session_state", "iss"],
            StringComparer.Ordinal);

    public readonly struct ActivationFields
    {
        public ActivationFields(string? state, string? code, string? error, string? errorDescription,
            string? grantHint, string? accountHint, bool isWellFormed)
        {
            State = state;
            Code = code;
            Error = error;
            ErrorDescription = errorDescription;
            GrantHint = grantHint;
            AccountHint = accountHint;
            IsWellFormed = isWellFormed;
        }

        public string? State { get; }
        public string? Code { get; }
        public string? Error { get; }
        public string? ErrorDescription { get; }
        public string? GrantHint { get; }
        public string? AccountHint { get; }
        public bool IsWellFormed { get; }
        public bool HasState => State is not null;
        public bool HasCode => Code is not null;
    }

    public static ActivationFields Parse(Uri callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        if (callback.UserInfo.Length > 0 || callback.Fragment.Length > 0)
        {
            return default;
        }

        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var segment in callback.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var pair = segment.Split('=', 2);
            var name = Uri.UnescapeDataString(pair[0]);
            if (pair.Length != 2 || !AllowedQueryKeys.Contains(name)
                || !values.TryAdd(name, Uri.UnescapeDataString(pair[1])))
            {
                return default;
            }
        }

        if (!values.ContainsKey("state"))
        {
            return default;
        }

        return new ActivationFields(
            Present(values.GetValueOrDefault("state")),
            Present(values.GetValueOrDefault("code")),
            Present(values.GetValueOrDefault("error")),
            Present(values.GetValueOrDefault("error_description")),
            Present(values.GetValueOrDefault("grant")),
            Present(values.GetValueOrDefault("account")),
            isWellFormed: true);
    }

    private static string? Present(string? value) => string.IsNullOrEmpty(value) ? null : value;

    /// <summary>
    /// Accepts only an OIDC web callback that matches the registered redirect and carries no claim
    /// from a different issuer. The URI is routed back unchanged; parsing alone consumes no flow,
    /// binds no account and produces no token.
    /// </summary>
    public static Uri? NormalizeOidcCallback(Uri candidate, Uri redirect, string? expectedIssuer)
    {
        if (candidate is null || redirect is null
            || !candidate.IsAbsoluteUri || candidate.Scheme != Uri.UriSchemeHttps
            || candidate.UserInfo.Length > 0 || candidate.Fragment.Length > 0
            || !string.Equals(candidate.GetLeftPart(UriPartial.Path),
                redirect.GetLeftPart(UriPartial.Path), StringComparison.Ordinal))
        {
            return null;
        }

        return !Parse(candidate).IsWellFormed
            || IssuerMismatch(QueryValue(candidate, "iss"), expectedIssuer)
            ? null
            : candidate;
    }

    /// <summary>
    /// Accepts either the Volvo app-scheme bridge or the hosted HTTPS page itself. The bridge is
    /// rewritten to the registered redirect with the same query; the provider then validates state,
    /// the one-time flow and the PKCE verifier. No code is exchanged and no grant is stored here.
    /// </summary>
    public static Uri? NormalizeVolvoCallback(Uri candidate, Uri hostedRedirect, string? expectedIssuer)
    {
        if (candidate is null || hostedRedirect is null
            || !candidate.IsAbsoluteUri || !hostedRedirect.IsAbsoluteUri
            || hostedRedirect.Scheme != Uri.UriSchemeHttps
            || candidate.UserInfo.Length > 0 || candidate.Fragment.Length > 0)
        {
            return null;
        }

        Uri normalized;
        if (IsVolvoAppCallback(candidate))
        {
            normalized = new Uri(hostedRedirect.GetLeftPart(UriPartial.Path) + candidate.Query);
        }
        else if (string.Equals(candidate.GetLeftPart(UriPartial.Path),
                     hostedRedirect.GetLeftPart(UriPartial.Path), StringComparison.Ordinal))
        {
            normalized = candidate;
        }
        else
        {
            return null;
        }

        return !Parse(normalized).IsWellFormed
            || IssuerMismatch(QueryValue(normalized, "iss"), expectedIssuer)
            ? null
            : normalized;
    }

    // Mirrors VolvoSignInHost.AppCallback: only this address is rewritten back to the hosted
    // redirect. An explicit port is refused because the registered redirect has none.
    private static bool IsVolvoAppCallback(Uri candidate) =>
        candidate.Scheme == "hisingen"
        && candidate.Host == "oauth"
        && candidate.AbsolutePath.TrimEnd('/') == "/volvo/callback"
        && candidate.Port == -1;

    // Only a verbatim issuer claim is accepted. When no issuer was configured, any claim is
    // refused rather than assumed to belong to this provider. A missing claim cannot contradict
    // the expected one, so it stays with the provider's own callback validation.
    private static bool IssuerMismatch(string? issuer, string? expectedIssuer) =>
        issuer is not null
        && (expectedIssuer is null || !string.Equals(issuer, expectedIssuer, StringComparison.Ordinal));

    // Parse has already refused unknown and duplicate keys, so the first match is decisive.
    private static string? QueryValue(Uri callback, string name)
    {
        foreach (var segment in callback.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var pair = segment.Split('=', 2);
            if (pair.Length == 2
                && string.Equals(Uri.UnescapeDataString(pair[0]), name, StringComparison.Ordinal))
            {
                return Uri.UnescapeDataString(pair[1]);
            }
        }

        return null;
    }
}
