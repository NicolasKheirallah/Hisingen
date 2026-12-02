using System.Globalization;
using Hisingen.App.Platform;

namespace Hisingen.App.Views;

/// <summary>
/// Looks up the strings the Now surface composes in code. A missing resource never stops a view
/// from drawing; the English fallback is used instead.
/// </summary>
internal static class NowResources
{
    /// <summary>Reads the resource a <c>x:Uid="uid"</c> element would apply to <paramref name="property"/>.</summary>
    public static string Get(string uid, string property, string fallback) =>
        Lookup(uid + "/" + property) ?? Lookup(uid + "." + property) ?? fallback;

    /// <summary>Reads a standalone key such as <c>NowControlHelp.reported</c>.</summary>
    public static string Get(string key, string fallback) =>
        Lookup(key) ?? Lookup(key.Replace('.', '/')) ?? fallback;

    public static string Format(string uid, string property, string fallback, params object[] arguments) =>
        string.Format(CultureInfo.CurrentCulture, Get(uid, property, fallback), arguments);

    private static string? Lookup(string key) => AppStrings.Find(key);
}
