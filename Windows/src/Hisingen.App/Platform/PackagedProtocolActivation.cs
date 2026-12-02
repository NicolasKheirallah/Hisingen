using Hisingen.Persistence.Security;

namespace Hisingen.App.Platform;

/// <summary>
/// The narrow packaged protocol surface. Hisingen owns exactly one app-scheme endpoint: the
/// Volvo OAuth bridge. Everything else is refused before a pending sign-in can inspect it.
/// </summary>
internal static class PackagedProtocolActivation
{
    private const int MaximumUriLength = 8192;
    private const int MaximumStateLength = 512;
    private const int MaximumCodeLength = 4096;
    private const int MaximumErrorLength = 1024;

    private static string ProtocolIdentifier(string key, string fallback) => key;

    public static bool TryParseCallback(Uri? candidate, out Uri? callback)
    {
        callback = null;
        if (candidate is null || !candidate.IsAbsoluteUri
            || candidate.OriginalString.Length > MaximumUriLength
            || candidate.Scheme != "hisingen"
            || !candidate.Host.Equals(
                ProtocolIdentifier("oauth", "OAuth callback host"),
                StringComparison.OrdinalIgnoreCase)
            || candidate.AbsolutePath != VolvoSignInCallbackPath
            || candidate.Port != -1
            || candidate.UserInfo.Length > 0
            || candidate.Fragment.Length > 0)
        {
            return false;
        }

        var fields = ProtocolActivationParser.Parse(candidate);
        if (!fields.IsWellFormed
            || fields.State is not { Length: > 0 } state
            || state.Length > MaximumStateLength
            || fields.GrantHint is not null
            || fields.AccountHint is not null
            || fields.Code is { Length: > MaximumCodeLength }
            || fields.Error is { Length: > MaximumErrorLength }
            || fields.ErrorDescription is { Length: > MaximumErrorLength }
            || (fields.Code is null) == (fields.Error is null))
        {
            return false;
        }

        callback = candidate;
        return true;
    }

    internal static readonly string VolvoSignInCallbackPath =
        ProtocolIdentifier("/volvo/callback", "Volvo callback path");
}
