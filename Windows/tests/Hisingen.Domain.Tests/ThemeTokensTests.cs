using Hisingen.Domain;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Domain.Tests;

/// <summary>Checks the deterministic theme and contrast contracts shared with the Swift app.</summary>
[TestClass]
public sealed class ThemeTokensTests
{
    [TestMethod]
    public void ShippedThemeIdsMatchSourceContracts()
    {
        var expected = new[]
        {
            "hisingen",
            "monochrome-precision",
            "heritage-blue",
            "nordic-night",
            "aurora-borealis",
            "charcoal-gold",
            "circuit-blue",
            "gothenburg-forest",
            "sand-dune"
        };

        Assert.AreEqual(9, ThemeCatalog.All.Count);
        var actual = ThemeCatalog.All.Select(ThemeCatalog.Id).ToArray();
        CollectionAssert.AreEqual(expected, actual);

        foreach (var theme in ThemeCatalog.All)
        {
            var id = ThemeCatalog.Id(theme);
            Assert.IsTrue(ThemeCatalog.Resolve(id) is { } resolved && resolved == theme, id);
        }
    }

    [TestMethod]
    public void LegacyThemeAliasesResolveToCurrentIds()
    {
        Assert.IsTrue(ThemeCatalog.Resolve("swedishGold") is { } gold && gold == ThemeId.CharcoalGold);
        Assert.IsTrue(ThemeCatalog.Resolve("cyanRacing") is { } racing && racing == ThemeId.CircuitBlue);
        Assert.IsFalse(ThemeCatalog.Resolve("not-a-theme").HasValue);
        Assert.IsFalse(ThemeCatalog.Resolve(string.Empty).HasValue);
        Assert.IsFalse(ThemeCatalog.Resolve(null).HasValue);
    }

    [TestMethod]
    public void SourceThemeRawValuesMigrateToTheSameNineThemes()
    {
        foreach (var theme in Enum.GetValues<ThemeId>())
        {
            Assert.AreEqual(theme, ThemeCatalog.Resolve(ThemeCatalog.SourceId(theme)));
        }
    }

    [TestMethod]
    public void ShippedTokensCarryDocumentedRoleColours()
    {
        var tokens = ThemeTokens.Shipped;

        Assert.AreEqual(ThemeRgb.FromHex("#FFFFFF"), tokens.CanvasLight);
        Assert.AreEqual(ThemeRgb.FromHex("#000000"), tokens.CanvasDark);
        Assert.AreEqual(ThemeRgb.FromHex("#000000"), tokens.InkLight);
        Assert.AreEqual(ThemeRgb.FromHex("#FFFFFF"), tokens.InkDark);
        Assert.AreEqual(ThemeRgb.FromHex("#EFEFEF"), tokens.StudioLight);
        Assert.AreEqual(ThemeRgb.FromHex("#1A1A1A"), tokens.StudioDark);
        Assert.AreEqual(ThemeRgb.FromHex("#B5770F"), tokens.LiveLight);
        Assert.AreEqual(ThemeRgb.FromHex("#E8A93A"), tokens.LiveDark);
        Assert.AreEqual(ShippedPalettes.MonochromePrecision.Light.Chart, tokens.ChartLight);
        Assert.AreEqual(ShippedPalettes.MonochromePrecision.Dark.Chart, tokens.ChartDark);
    }

    [TestMethod]
    public void RgbChannelsClampAndScaleFromBytes()
    {
        var clamped = new ThemeRgb(-0.5, 2, 0.25);
        Assert.AreEqual(0, clamped.R, 1e-12);
        Assert.AreEqual(1, clamped.G, 1e-12);
        Assert.AreEqual(0.25, clamped.B, 1e-12);

        var fromBytes = new ThemeRgb((byte)255, (byte)0, (byte)128);
        Assert.AreEqual(1, fromBytes.R, 1e-12);
        Assert.AreEqual(0, fromBytes.G, 1e-12);
        Assert.AreEqual(128 / 255.0, fromBytes.B, 1e-12);

        Assert.AreEqual(0, ThemeRgb.Black.Luminance, 1e-12);
        Assert.AreEqual(1, ThemeRgb.White.Luminance, 1e-12);
    }

    [TestMethod]
    public void BlackOnWhiteContrastIsTwentyOne()
    {
        Assert.AreEqual(21.0, ThemeContrast.Ratio(ThemeRgb.Black, ThemeRgb.White), 1e-9);
        Assert.AreEqual(21.0, ThemeContrast.Ratio(ThemeRgb.White, ThemeRgb.Black), 1e-9);
    }

    [TestMethod]
    public void TwoToOnePairingFailsReaderFloor()
    {
        var lowContrastInk = ThemeRgb.FromHex("#B7B7B7");

        Assert.AreEqual(2.0, ThemeContrast.Ratio(lowContrastInk, ThemeRgb.White), 0.01);
        Assert.IsFalse(ThemeContrast.IsReadable(lowContrastInk, ThemeRgb.White));
        Assert.IsFalse((ThemeTokens.Shipped with { InkLight = lowContrastInk }).HasValidReaderContrast());
    }

    [TestMethod]
    public void ShippedTokensPassReaderContrastFloor()
    {
        var tokens = ThemeTokens.Shipped;

        Assert.IsTrue(ThemeContrast.Ratio(tokens.InkLight, tokens.CanvasLight) >= ThemeContrast.TextFloor);
        Assert.IsTrue(ThemeContrast.Ratio(tokens.InkDark, tokens.CanvasDark) >= ThemeContrast.TextFloor);
        Assert.IsTrue(ThemeContrast.Ratio(tokens.InkLight, tokens.StudioLight) >= ThemeContrast.TextFloor);
        Assert.IsTrue(ThemeContrast.Ratio(tokens.InkDark, tokens.StudioDark) >= ThemeContrast.TextFloor);
        Assert.AreEqual(ThemeRgb.Black, ThemeContrast.ReadableOn(tokens.LiveLight));
        Assert.AreEqual(ThemeRgb.Black, ThemeContrast.ReadableOn(tokens.LiveDark));
        Assert.IsTrue(tokens.HasValidReaderContrast());
    }

    [TestMethod]
    public void ThemeResolutionPrefersVinThenBrandThenGlobalThenDefault()
    {
        const string vin = "YS2E1234567890123";
        var selection = new ThemeResolutionInput(
            vin, "aurora-borealis", "heritage-blue", "nordic-night", ThemeId.Hisingen);

        Assert.AreEqual(ThemeId.AuroraBorealis, ThemeResolver.Resolve(selection));
        Assert.AreEqual(ThemeId.HeritageBlue, ThemeResolver.Resolve(selection with { VinThemeId = null }));
        Assert.AreEqual(ThemeId.NordicNight, ThemeResolver.Resolve(selection with
        {
            VinThemeId = null,
            BrandThemeId = null
        }));
        Assert.AreEqual(ThemeId.Hisingen, ThemeResolver.Resolve(selection with
        {
            VinThemeId = null,
            BrandThemeId = null,
            GlobalThemeId = null
        }));
    }

    [TestMethod]
    public void ThemeResolutionSkipsUnusableOverrides()
    {
        const string vin = "YS2E1234567890123";

        Assert.AreEqual(ThemeId.CharcoalGold, ThemeResolver.Resolve(
            new ThemeResolutionInput(vin, "swedishGold", null, null, ThemeId.Hisingen)));
        Assert.AreEqual(ThemeId.CircuitBlue, ThemeResolver.Resolve(
            new ThemeResolutionInput(vin, "cyanRacing", null, null, ThemeId.Hisingen)));

        var branded = new ThemeResolutionInput(vin, "aurora-borealis", "heritage-blue", null, ThemeId.Hisingen);
        Assert.AreEqual(ThemeId.HeritageBlue, ThemeResolver.Resolve(branded with { Vin = string.Empty }));
        Assert.AreEqual(ThemeId.HeritageBlue, ThemeResolver.Resolve(branded with { Vin = null }));

        Assert.AreEqual(ThemeId.SandDune, ThemeResolver.Resolve(
            new ThemeResolutionInput(vin, "unknown", "unknown", "sand-dune", ThemeId.Hisingen)));
    }

    [TestMethod]
    public void CustomThemeIdsParseAsAResolvableThemeScope()
    {
        var custom = ThemeCatalog.ResolveSelection("custom:my-theme");
        Assert.IsTrue(custom.HasValue);
        Assert.IsTrue(custom.Value.IsCustom);
        Assert.AreEqual("my-theme", custom.Value.CustomId);
        Assert.AreEqual("custom:my-theme", custom.Value.RawId);
        Assert.AreEqual(ThemeSelection.ForCustom("my-theme"), custom.Value);

        Assert.IsNull(ThemeCatalog.ResolveSelection("custom:"));
        Assert.IsNull(ThemeCatalog.ResolveSelection(null));
        Assert.IsNull(ThemeCatalog.ResolveSelection("  "));
        Assert.IsNull(ThemeCatalog.ResolveSelection("not-a-theme"));
        Assert.AreEqual("custom:inner", ThemeCatalog.ResolveSelection("custom:custom:inner")?.CustomId);

        Assert.AreEqual(ThemeSelection.ForShipped(ThemeId.CharcoalGold),
            ThemeCatalog.ResolveSelection("swedishGold"));
        // The shipped-only resolver keeps its original contract.
        Assert.IsNull(ThemeCatalog.Resolve("custom:my-theme"));
    }

    [TestMethod]
    public void CustomThemesResolveAtVehicleBrandAndGlobalScopes()
    {
        const string vin = "YS2E1234567890123";
        var selection = new ThemeResolutionInput(
            vin, "custom:car", "custom:brand", "custom:global", ThemeId.Hisingen);

        Assert.AreEqual("car", ThemeResolver.ResolveSelection(selection).CustomId);
        Assert.AreEqual("brand", ThemeResolver.ResolveSelection(selection with { VinThemeId = null }).CustomId);
        Assert.AreEqual("brand", ThemeResolver.ResolveSelection(selection with { Vin = string.Empty }).CustomId);
        Assert.AreEqual("global", ThemeResolver.ResolveSelection(selection with
        {
            VinThemeId = null,
            BrandThemeId = null
        }).CustomId);
        Assert.AreEqual(ThemeSelection.ForShipped(ThemeId.Hisingen), ThemeResolver.ResolveSelection(selection with
        {
            VinThemeId = null,
            BrandThemeId = null,
            GlobalThemeId = null
        }));

        // An empty custom id is not a scope; resolution falls through to the global choice.
        Assert.AreEqual("global", ThemeResolver.ResolveSelection(selection with
        {
            VinThemeId = "custom:",
            BrandThemeId = null
        }).CustomId);
    }

    [TestMethod]
    public void CustomThemeResolutionStepsBackgroundsAccentAndMutedText()
    {
        var colors = CustomThemeColors.Resolve(new CustomThemeDefinition(
            "id", "Grey", "#FFFFFF", "#808080", "#808080"));

        Assert.IsTrue(colors.Adjusted);
        Assert.AreEqual("#E9E9E9", colors.CanvasLight.Hex);
        Assert.AreEqual("#2F2F2F", colors.CanvasDark.Hex);
        Assert.AreEqual("#666666", colors.MutedLight.Hex);
        Assert.AreEqual("#C9C9C9", colors.MutedDark.Hex);
        Assert.AreEqual("#565656", colors.AccentLight.Hex);
        Assert.AreEqual("#FFFFFF", colors.AccentDark.Hex);
        Assert.IsTrue(colors.CanvasLight.Luminance >= 0.80);
        Assert.IsTrue(colors.CanvasDark.Luminance <= 0.03);
        Assert.IsTrue(ThemeContrast.Ratio(colors.AccentLight, colors.CanvasLight) >= CustomThemeColors.TextFloor);
        Assert.IsTrue(ThemeContrast.Ratio(colors.AccentDark, colors.CanvasDark) >= CustomThemeColors.TextFloor);
        Assert.IsTrue(colors.ToTokens().HasValidReaderContrast());
    }

    [TestMethod]
    public void CustomThemeResolutionRefusesLowContrastPicks()
    {
        var washedOut = CustomThemeColors.Resolve(new CustomThemeDefinition(
            "id", "Wash", "#FFFFFF", "#FFFFFF", "#000000"));
        Assert.IsTrue(washedOut.Adjusted);
        Assert.AreNotEqual(ThemeRgb.White, washedOut.AccentLight);
        Assert.AreEqual("#666666", washedOut.AccentLight.Hex);
        Assert.IsTrue(ThemeContrast.Ratio(washedOut.AccentLight, washedOut.CanvasLight)
            >= CustomThemeColors.TextFloor);
        Assert.IsTrue(ThemeContrast.IsReadable(washedOut.InkLight, washedOut.CanvasLight));
        Assert.IsTrue(ThemeContrast.IsReadable(washedOut.InkDark, washedOut.CanvasDark));
        Assert.IsTrue(washedOut.ToTokens().HasValidReaderContrast());

        var blank = CustomThemeColors.Resolve(CustomThemeDefinition.Blank("Mine"));
        Assert.IsTrue(blank.Adjusted);
        Assert.AreEqual("#FFFFFF", blank.CanvasLight.Hex);
        Assert.AreEqual("#000000", blank.CanvasDark.Hex);
        Assert.AreEqual("#676767", blank.MutedLight.Hex);
        Assert.AreEqual("#929292", blank.MutedDark.Hex);
        Assert.AreEqual("#8D5D0C", blank.AccentLight.Hex);
        Assert.AreEqual("#C08C34", blank.AccentDark.Hex);
    }

    [TestMethod]
    public void CustomThemeDefinitionFallsBackOnUnparseableColours()
    {
        var colors = CustomThemeColors.Resolve(new CustomThemeDefinition(
            "id", "Bad", "not-a-colour", "oops", "nope"));

        Assert.AreEqual("#FFFFFF", colors.CanvasLight.Hex);
        Assert.AreEqual("#000000", colors.CanvasDark.Hex);
        Assert.IsTrue(colors.Adjusted);
        Assert.IsTrue(ThemeContrast.Ratio(colors.AccentLight, colors.CanvasLight)
            >= CustomThemeColors.TextFloor);
        Assert.IsFalse(ThemeRgb.TryFromHex("#12345", out _));
        Assert.IsTrue(ThemeRgb.TryFromHex(" b5770f ", out var parsed));
        Assert.AreEqual(ThemeRgb.FromHex("#B5770F"), parsed);
    }

    [TestMethod]
    public void UnsetAppearanceFollowsTheSystemColourMode()
    {
        Assert.IsTrue(AppearanceResolver.ResolveAppearance(null, systemDark: true, highContrast: false));
        Assert.IsFalse(AppearanceResolver.ResolveAppearance(null, systemDark: false, highContrast: false));
        Assert.IsTrue(AppearanceResolver.ResolveAppearance(
            AppearancePreference.Unset, systemDark: true, highContrast: false));
    }

    [TestMethod]
    public void ExplicitThemeOverridesTheSystemColourMode()
    {
        Assert.IsTrue(AppearanceResolver.ResolveAppearance(
            AppearancePreference.Dark, systemDark: false, highContrast: false));
        Assert.IsFalse(AppearanceResolver.ResolveAppearance(
            AppearancePreference.Light, systemDark: true, highContrast: false));
    }

    [TestMethod]
    public void HighContrastWinsOverAnExplicitTheme()
    {
        Assert.IsFalse(AppearanceResolver.ResolveAppearance(
            AppearancePreference.Dark, systemDark: false, highContrast: true));
        Assert.IsTrue(AppearanceResolver.ResolveAppearance(
            AppearancePreference.Light, systemDark: true, highContrast: true));
        Assert.IsTrue(AppearanceResolver.ResolveAppearance(null, systemDark: true, highContrast: true));
    }

    [TestMethod]
    public void NullRequestedAppearanceIsSafe()
    {
        Assert.IsFalse(AppearanceResolver.ResolveAppearance(null, systemDark: false, highContrast: false));
        Assert.IsFalse(AppearanceResolver.ResolveAppearance(null, systemDark: false, highContrast: true));
    }
}
