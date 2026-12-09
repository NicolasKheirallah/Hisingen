using Hisingen.Domain;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Domain.Tests;

/// <summary>
/// Checks that every glyph the resolver can produce has its own tray icon file with the small
/// frame sizes the shell asks for. The assets are read from the app source tree, so no shell
/// handle or app process is involved.
/// </summary>
[TestClass]
public sealed class TrayIconAssetTests
{
    private static readonly int[] RequiredFrameSizes = [16, 20, 24, 32];

    public static IEnumerable<string> IconSets { get; } = ["", "Light"];

    [TestMethod]
    [DynamicData(nameof(IconSets))]
    public void EveryGlyphKeyHasItsOwnIconFile(string set)
    {
        var trayDirectory = Path.Combine(FindTrayAssetDirectory(), set);
        var files = TrayGlyphKey.All.Select(key => Path.Combine(trayDirectory, key + ".ico")).ToArray();

        foreach (var file in files)
        {
            Assert.IsTrue(File.Exists(file), $"Missing tray icon: {file}");
        }

        Assert.AreEqual(
            TrayGlyphKey.All.Count,
            TrayGlyphKey.All.Distinct(StringComparer.Ordinal).Count(),
            "Glyph keys must be distinct so each state can show its own icon.");

        var contents = files.Select(file => File.ReadAllBytes(file)).ToArray();
        for (var index = 0; index < contents.Length; index++)
        {
            for (var other = index + 1; other < contents.Length; other++)
            {
                CollectionAssert.AreNotEqual(
                    contents[index],
                    contents[other],
                    $"{TrayGlyphKey.All[index]} and {TrayGlyphKey.All[other]} share the same artwork.");
            }
        }
    }

    [TestMethod]
    [DynamicData(nameof(IconSets))]
    public void EveryGlyphIconContainsTheSmallFrameSizes(string set)
    {
        var trayDirectory = Path.Combine(FindTrayAssetDirectory(), set);

        foreach (var key in TrayGlyphKey.All)
        {
            var sizes = ReadFrameSizes(Path.Combine(trayDirectory, key + ".ico"));
            CollectionAssert.AreEquivalent(RequiredFrameSizes, sizes, $"{key}.ico frame sizes");
        }
    }

    private static int[] ReadFrameSizes(string path)
    {
        using var stream = File.OpenRead(path);
        using var reader = new BinaryReader(stream);

        Assert.AreEqual<ushort>(0, reader.ReadUInt16(), "ICO reserved field");
        Assert.AreEqual<ushort>(1, reader.ReadUInt16(), "ICO resource type");
        var count = reader.ReadUInt16();

        var sizes = new int[count];
        for (var index = 0; index < count; index++)
        {
            var width = reader.ReadByte();
            _ = reader.ReadByte();
            _ = reader.ReadBytes(6);
            // A zero width byte means 256 pixels; no tray frame uses that size.
            sizes[index] = width == 0 ? 256 : width;
            _ = reader.ReadBytes(8);
        }

        return sizes;
    }

    private static string FindTrayAssetDirectory()
    {
        if (Environment.GetEnvironmentVariable("HISINGEN_REPO_ROOT") is { Length: > 0 } root)
        {
            var rooted = Path.Combine(root, "Windows", "src", "Hisingen.App", "Assets", "Tray");
            if (Directory.Exists(rooted))
            {
                return rooted;
            }
        }

        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var candidate = Path.Combine(directory.FullName, "src", "Hisingen.App", "Assets", "Tray");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }

            directory = directory.Parent;
        }

        Assert.Fail("Could not locate Windows/src/Hisingen.App/Assets/Tray from the test output directory.");
        return string.Empty;
    }
}
