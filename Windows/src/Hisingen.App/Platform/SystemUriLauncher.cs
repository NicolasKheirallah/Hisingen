using Windows.System;

namespace Hisingen.App.Platform;

/// <summary>
/// Default IUriLauncher: hands the sign-in URI to Windows through the WinRT launcher, the
/// platform counterpart of macOS `NSWorkspace.shared.open`. Every failure becomes false so a
/// browser handoff never throws into a UI callback, and nothing about the URI is logged. Only
/// https URIs are launched.
/// </summary>
public sealed class SystemUriLauncher : IUriLauncher
{
    public async Task<bool> Open(Uri uri)
    {
        // Sign-in and Maps handoffs are web links. A file:, ms-settings: or custom-scheme URI
        // would let a crafted callback or provider value start another handler.
        if (uri is null || !uri.IsAbsoluteUri
            || !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        try
        {
            return await Launcher.LaunchUriAsync(uri).AsTask().ConfigureAwait(false);
        }
        catch (Exception)
        {
            // No registered handler, unpackaged identity, a cancelled prompt or a COM failure:
            // the caller treats this as a rejected sign-in, not an unhandled UI exception.
            return false;
        }
    }
}
