using Hisingen.Persistence.Providers;
using Hisingen.Persistence.Security;

namespace Hisingen.Persistence.Auth;

public sealed class PolestarBrowserFlow(Uri authorizationUrl, string state)
{
    private static readonly Uri Redirect = new(PolestarFlows.WebRedirectUri);
    private bool resumedWebsiteLogin;

    public Uri AuthorizationUrl { get; } = authorizationUrl;

    public Uri? Callback(Uri candidate)
    {
        var callback = ProtocolActivationParser.NormalizeOidcCallback(candidate, Redirect, PolestarEndpoints.Issuer);
        if (callback is null)
        {
            return null;
        }

        var fields = ProtocolActivationParser.Parse(callback);
        return fields.IsWellFormed && fields.State == state && (fields.HasCode || fields.Error is not null)
            ? callback : null;
    }

    public Uri? ResumeAfterWebsiteLogin(Uri candidate)
    {
        if (resumedWebsiteLogin || !CanNavigate(candidate) || candidate.Host != Redirect.Host
            || Callback(candidate) is not null)
        {
            return null;
        }

        resumedWebsiteLogin = true;
        return AuthorizationUrl;
    }

    public static bool CanNavigate(Uri candidate) =>
        candidate.IsAbsoluteUri && candidate.Scheme == Uri.UriSchemeHttps && candidate.IsDefaultPort
        && candidate.UserInfo.Length == 0
        && (candidate.Host == "polestar.com" || candidate.Host.EndsWith(".polestar.com", StringComparison.OrdinalIgnoreCase));
}
