using System.Xml.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Domain.Tests;

[TestClass]
public sealed class PackageLanguageTests
{
    [TestMethod]
    public void ManifestDeclaresEveryShippedResourceLanguage()
    {
        var root = Environment.GetEnvironmentVariable("HISINGEN_REPO_ROOT");
        var windowsRoot = root is { Length: > 0 } ? Path.Combine(root, "Windows") : null;
        var directory = windowsRoot is not null
            && File.Exists(Path.Combine(windowsRoot, "packaging", "AppxManifest.xml"))
                ? new DirectoryInfo(windowsRoot)
                : new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "packaging", "AppxManifest.xml")))
        {
            directory = directory.Parent;
        }

        Assert.IsNotNull(directory, "Could not locate the Windows package manifest.");
        var manifest = XDocument.Load(Path.Combine(directory.FullName, "packaging", "AppxManifest.xml"));
        XNamespace ns = "http://schemas.microsoft.com/appx/manifest/foundation/windows10";
        var declared = manifest.Root!.Element(ns + "Resources")!.Elements(ns + "Resource")
            .Select(element => (string?)element.Attribute("Language"))
            .Where(language => language is not null).Cast<string>().ToArray();
        var shipped = Directory.GetDirectories(Path.Combine(directory.FullName, "src", "Hisingen.App", "Strings"))
            .Where(path => File.Exists(Path.Combine(path, "Resources.resw")))
            .Select(Path.GetFileName).Cast<string>().ToArray();

        CollectionAssert.AreEquivalent(shipped, declared);
    }
}
