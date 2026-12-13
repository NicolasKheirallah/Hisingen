using System.Xml;
using System.Xml.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.App.Tests;

/// <summary>
/// Accessibility naming gate for the XAML surfaces that carry the most interactive controls.
/// Every Button, ToggleButton, ComboBox, TextBox, CheckBox, ToggleSwitch, Slider and ListView
/// needs an accessible name in markup (an AutomationProperties.Name or LabeledBy, a Content or
/// Header, a localized x:Uid that resolves to one of those in the en-US resources, or visible
/// text inside it). A control whose name is only assigned from code-behind must be listed in
/// <see cref="CodeNamedControls"/> with the file that assigns it, so a new unnamed control fails
/// here instead of reaching a screen reader as "button".
/// </summary>
[TestClass]
public sealed class AccessibilityNamingTests
{
    private static readonly XNamespace XamlNamespace = "http://schemas.microsoft.com/winfx/2006/xaml";

    private static readonly string[] ScannedViews =
    [
        "HomeChargerCard.xaml",
        "CommandReceiptCard.xaml",
        "LogPage.xaml",
        "CompactPanelWindow.xaml"
    ];

    private static readonly HashSet<string> InteractiveControls = new(StringComparer.Ordinal)
    {
        "Button",
        "ToggleButton",
        "RepeatButton",
        "HyperlinkButton",
        "RadioButton",
        "ComboBox",
        "TextBox",
        "AutoSuggestBox",
        "NumberBox",
        "CheckBox",
        "ToggleSwitch",
        "Slider",
        "ListView"
    };

    private static readonly string[] NameBearingProperties =
    [
        "AutomationProperties.Name",
        "Content",
        "Header",
        "PlaceholderText"
    ];

    /// <summary>Controls named at runtime. Each entry is "View.xaml#x:Name" and the assigning file.</summary>
    private static readonly Dictionary<string, string> CodeNamedControls = new(StringComparer.Ordinal)
    {
        ["LogPage.xaml#ShowAllHistoryButton"] = "LogPage.Summary.cs sets Content from the period.",
        ["LogPage.xaml#SessionChartTextButton"] = "LogPage.Details.cs sets the name and help text.",
        ["CompactPanelWindow.xaml#TryAgainRow"] = "CompactPanelWindow.xaml.cs LocalizeChrome names it.",
        ["CompactPanelWindow.xaml#PlanOpenButton"] = "CompactPanelWindow.xaml.cs LocalizeChrome names it.",
        ["CompactPanelWindow.xaml#LogOpenButton"] = "CompactPanelWindow.xaml.cs LocalizeChrome names it.",
        ["CompactPanelWindow.xaml#CarOpenButton"] = "CompactPanelWindow.xaml.cs LocalizeChrome names it.",
        ["CompactPanelWindow.xaml#UpdateButton"] = "CompactPanelWindow.xaml.cs LocalizeChrome names it.",
        ["CompactPanelWindow.xaml#OpenRow"] = "CompactPanelWindow.xaml.cs LocalizeChrome names it.",
        ["CompactPanelWindow.xaml#TrayActionsButton"] = "CompactPanelWindow.xaml.cs sets Content.",
        ["CompactPanelWindow.xaml#SignInRow"] = "CompactPanelWindow.xaml.cs LocalizeChrome names it."
    };

    [TestMethod]
    public void InteractiveControlsCarryAnAccessibleNameOrAreListedAsCodeNamed()
    {
        var resources = EnglishResourceNames();
        var unnamed = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var view in ScannedViews)
        {
            foreach (var element in InteractiveElements(LoadView(view)))
            {
                if (HasName(element, resources))
                {
                    continue;
                }

                var key = $"{view}#{element.Attribute(XamlNamespace + "Name")?.Value ?? "line" + Line(element)}";
                seen.Add(key);
                if (!CodeNamedControls.ContainsKey(key))
                {
                    unnamed.Add($"{key} ({element.Name.LocalName}, line {Line(element)})");
                }
            }
        }

        Assert.AreEqual(
            0,
            unnamed.Count,
            "Interactive controls without an accessible name:" + Environment.NewLine
            + string.Join(Environment.NewLine, unnamed));

        var stale = CodeNamedControls.Keys.Where(key => !seen.Contains(key)).ToList();
        Assert.AreEqual(
            0,
            stale.Count,
            "Allowlist entries that now carry a markup name or no longer exist; remove them:"
            + Environment.NewLine + string.Join(Environment.NewLine, stale));
    }

    [TestMethod]
    public void ScannerFlagsAnUnnamedButtonAndAcceptsEveryNamingForm()
    {
        var resources = new HashSet<string>(StringComparer.Ordinal)
        {
            "KnownUid.AutomationProperties.Name",
            "TextUid.Text"
        };
        var root = XElement.Parse(
            """
            <Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                  xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
              <Button x:Name="Bare" />
              <Button x:Name="IconOnly"><FontIcon Glyph="x" /></Button>
              <Button x:Name="Named" AutomationProperties.Name="Go" />
              <Button x:Name="Labeled" Content="Go" />
              <Button x:Name="Uid" x:Uid="KnownUid" />
              <Button x:Name="UnknownUid" x:Uid="MissingUid" />
              <Button x:Name="Child"><TextBlock x:Uid="TextUid" /></Button>
              <Button x:Name="BoundChild"><TextBlock Text="{x:Bind Title}" /></Button>
              <ComboBox x:Name="Combo" />
              <ComboBox x:Name="CombinedHeader" Header="Sort" />
            </Grid>
            """,
            LoadOptions.SetLineInfo);

        var flagged = InteractiveElements(root)
            .Where(element => !HasName(element, resources))
            .Select(element => element.Attribute(XamlNamespace + "Name")!.Value)
            .ToArray();

        CollectionAssert.AreEqual(new[] { "Bare", "IconOnly", "UnknownUid", "Combo" }, flagged);
    }

    [TestMethod]
    public void FocusVisualsAreKeptAndTabOrderFollowsDocumentOrder()
    {
        var offenders = new List<string>();
        foreach (var view in ScannedViews)
        {
            foreach (var element in LoadView(view).DescendantsAndSelf())
            {
                foreach (var attribute in element.Attributes())
                {
                    var name = attribute.Name.LocalName;
                    var value = attribute.Value.Trim();
                    var removesFocusVisual =
                        (name == "UseSystemFocusVisuals" && value == "False")
                        || ((name == "FocusVisualPrimaryThickness" || name == "FocusVisualSecondaryThickness")
                            && value is "0" or "0,0,0,0")
                        || (name == "FocusVisualPrimaryBrush" && value == "Transparent");
                    var reordersTabs = name == "TabIndex" && value != "0";
                    if (removesFocusVisual || reordersTabs)
                    {
                        offenders.Add($"{view} line {Line(element)}: {element.Name.LocalName} {name}=\"{value}\"");
                    }
                }
            }
        }

        Assert.AreEqual(
            0,
            offenders.Count,
            "Focus visuals must stay and tab order must follow document order:"
            + Environment.NewLine + string.Join(Environment.NewLine, offenders));
    }

    private static IEnumerable<XElement> InteractiveElements(XElement root) =>
        root.DescendantsAndSelf().Where(element => InteractiveControls.Contains(element.Name.LocalName));

    private static bool HasName(XElement element, HashSet<string> resources)
    {
        if (element.Attribute("AutomationProperties.LabeledBy") is not null
            || NameBearingProperties.Any(property => element.Attribute(property) is not null))
        {
            return true;
        }

        if (element.Attribute(XamlNamespace + "Uid")?.Value is { Length: > 0 } uid
            && (NameBearingProperties.Any(property => resources.Contains($"{uid}.{property}"))
                || resources.Contains($"{uid}.Text")))
        {
            return true;
        }

        return element.Descendants().Any(child =>
            child.Attribute("AutomationProperties.Name") is not null
            || (child.Name.LocalName == "TextBlock"
                && (child.Attribute("Text") is not null
                    || (child.Attribute(XamlNamespace + "Uid")?.Value is { Length: > 0 } childUid
                        && resources.Contains($"{childUid}.Text")))));
    }

    private static int Line(XElement element) =>
        ((IXmlLineInfo)element).HasLineInfo() ? ((IXmlLineInfo)element).LineNumber : 0;

    private static XElement LoadView(string fileName)
    {
        var path = Path.Combine(AppRoot(), "Views", fileName);
        Assert.IsTrue(File.Exists(path), $"Expected XAML at {path}.");
        return XDocument.Load(path, LoadOptions.SetLineInfo).Root!;
    }

    private static HashSet<string> EnglishResourceNames()
    {
        var path = Path.Combine(AppRoot(), "Strings", "en-US", "Resources.resw");
        Assert.IsTrue(File.Exists(path), $"Expected resources at {path}.");
        return XDocument.Load(path).Root!
            .Elements("data")
            .Select(data => data.Attribute("name")?.Value ?? string.Empty)
            .ToHashSet(StringComparer.Ordinal);
    }

    private static string AppRoot()
    {
        var starts = new[] { Environment.GetEnvironmentVariable("HISINGEN_REPO_ROOT"), AppContext.BaseDirectory };
        foreach (var start in starts)
        {
            var directory = start is null ? null : new DirectoryInfo(start);
            while (directory is not null)
            {
                var candidate = Path.Combine(directory.FullName, "Windows", "src", "Hisingen.App");
                if (Directory.Exists(candidate))
                {
                    return candidate;
                }

                directory = directory.Parent;
            }
        }

        throw new InvalidOperationException("Repository root not found from the test assembly.");
    }
}
