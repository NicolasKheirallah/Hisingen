using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.App.Tests;

[TestClass]
public sealed class SignInPageResourceTests
{
    private static readonly string[] Localizable =
    [
        "AutomationProperties.Name", "AutomationProperties.HelpText", "Header", "PlaceholderText"
    ];

    private static string AppRoot()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !File.Exists(Path.Combine(dir, "src", "Hisingen.App", "Views", "SignInPage.xaml")))
        {
            dir = Path.GetDirectoryName(dir);
        }

        Assert.IsNotNull(dir, "Windows root not found.");
        return Path.Combine(dir, "src", "Hisingen.App");
    }

    [TestMethod]
    public void EveryLocalizedAutomationPropertyHasAnEntryInEveryLocale()
    {
        var root = AppRoot();
        var xaml = File.ReadAllText(Path.Combine(root, "Views", "SignInPage.xaml"));
        var needed = new List<string>();
        foreach (Match element in Regex.Matches(xaml, @"<\w+\s[^>]*?>", RegexOptions.Singleline))
        {
            var uid = Regex.Match(element.Value, "x:Uid=\"(\\w+)\"");
            if (!uid.Success)
            {
                continue;
            }

            foreach (var property in Localizable)
            {
                if (Regex.IsMatch(element.Value, Regex.Escape(property) + "=\"(?!\\{)"))
                {
                    needed.Add(uid.Groups[1].Value + "." + property);
                }
            }
        }

        Assert.IsTrue(needed.Count > 20, "The scan should find the sign-in page's named controls.");
        var locales = Directory.GetDirectories(Path.Combine(root, "Strings"));
        Assert.IsTrue(locales.Length > 1);
        foreach (var locale in locales)
        {
            var resw = File.ReadAllText(Path.Combine(locale, "Resources.resw"));
            var missing = needed.Where(key => !resw.Contains("name=\"" + key + "\"", StringComparison.Ordinal)).ToList();
            Assert.AreEqual(0, missing.Count, Path.GetFileName(locale) + " lacks: " + string.Join(", ", missing));
        }
    }

    [TestMethod]
    public void StartingTheWaitMovesFocusToTheCallbackBox()
    {
        var code = File.ReadAllText(Path.Combine(AppRoot(), "Views", "SignInPage.xaml.cs"));
        StringAssert.Contains(code, "CallbackPasteBox.Focus(FocusState.Programmatic)");
        var connect = code[code.IndexOf("private void OnConnectClick", StringComparison.Ordinal)..];
        connect = connect[..connect.IndexOf("private void FocusCallbackBox", StringComparison.Ordinal)];
        StringAssert.Contains(connect, "FocusCallbackBox();");
    }
}
