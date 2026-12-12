using System.Globalization;
using Hisingen.App.Platform;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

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

    /// <summary>Whether a figure string carries a reading; blank means the source did not report one.</summary>
    internal static bool FigureIsReported(string? text) => !string.IsNullOrWhiteSpace(text);

    /// <summary>The tooltip an icon-only button shows: its localized accessible name, or none when unnamed.</summary>
    internal static string? ToolTipFor(string? automationName) =>
        string.IsNullOrWhiteSpace(automationName) ? null : automationName.Trim();

    /// <summary>
    /// Gives an icon-only button a tooltip that repeats its localized accessible name, so a sighted
    /// pointer or keyboard reader sees the same word a screen reader speaks. Call after the name changes.
    /// </summary>
    internal static void SyncToolTip(Button button) =>
        ToolTipService.SetToolTip(button, ToolTipFor(AutomationProperties.GetName(button)));

    private static string? Lookup(string key) => AppStrings.Find(key);
}
