using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.App.Tests;

/// <summary>
/// Translations are carried over from the macOS tables, which write placeholders as %@ and %d. A
/// value that drops, adds or leaves one unconverted would break string.Format at run time.
/// </summary>
[TestClass]
public sealed class LocaleResourcePlaceholderTests
{
    private static readonly Regex Placeholder = new(@"\{\d+(?:[,:][^{}]*)?\}", RegexOptions.Compiled);
    private static readonly Regex MacPlaceholder = new(
        @"%(?:\d+\$)?(?:lld|llu|ld|lu|@|d\b)", RegexOptions.Compiled);

    private static string StringsRoot()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !Directory.Exists(Path.Combine(dir, "src", "Hisingen.App", "Strings")))
        {
            dir = Path.GetDirectoryName(dir);
        }

        Assert.IsNotNull(dir, "Windows root not found.");
        return Path.Combine(dir, "src", "Hisingen.App", "Strings");
    }

    private static Dictionary<string, string> Load(string path) =>
        XDocument.Load(path).Root!.Elements("data").ToDictionary(
            data => (string)data.Attribute("name")!,
            data => (string?)data.Element("value") ?? string.Empty,
            StringComparer.Ordinal);

    private static string Signature(string value) =>
        string.Join("|", Placeholder.Matches(value).Select(match => match.Value).Order(StringComparer.Ordinal));

    [TestMethod]
    [DataRow("Resources.resw")]
    [DataRow("RuntimeResources.resw")]
    public void EveryLocaleKeepsTheEnglishPlaceholders(string file)
    {
        var root = StringsRoot();
        var english = Load(Path.Combine(root, "en-US", file));
        var failures = new List<string>();
        var locales = Directory.GetDirectories(root);
        Assert.AreEqual(15, locales.Length);
        foreach (var locale in locales)
        {
            var name = Path.GetFileName(locale);
            var values = Load(Path.Combine(locale, file));
            failures.AddRange(english.Keys.Except(values.Keys).Select(key => $"{name} lacks {key}"));
            foreach (var (key, value) in values)
            {
                if (!english.TryGetValue(key, out var source))
                {
                    failures.Add($"{name} has an extra key {key}");
                }
                else if (Signature(value) != Signature(source))
                {
                    failures.Add($"{name} {key}: '{value}' does not match '{source}'");
                }
                else if (MacPlaceholder.IsMatch(value))
                {
                    failures.Add($"{name} {key}: unconverted macOS placeholder in '{value}'");
                }
            }
        }

        Assert.AreEqual(0, failures.Count, string.Join(Environment.NewLine, failures.Take(20)));
    }
}
