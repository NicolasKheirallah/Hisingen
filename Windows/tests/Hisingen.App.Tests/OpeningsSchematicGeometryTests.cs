using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Hisingen.App.Views;
using Hisingen.App.Views.Car;
using Hisingen.Domain;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.App.Tests;

/// <summary>
/// Agents 97/98: the Doors &amp; openings schematic must draw the macOS side profile, not the
/// placeholder rectangles it shipped with. macOS draws each model's own SVG silhouette with
/// panel contours over it (<c>VehicleOutline.swift</c>), choosing the spec with
/// <c>VehicleOutlineSpec.spec(for:)</c>: Polestar 3 and 4 own specs (absolute traced zones),
/// everything else the Polestar 2 fallback (frame contours). Both Windows schematics now
/// thread the selected car's model name to that same choice: the model's SVG body through
/// <c>CarArtwork</c>, its zones converted into the fixed 260x92 canvas, and its wheel
/// centres/radius ringing the drawn tires. These tests pin the port at the source/geometry
/// seam (no live WinUI host exists here) plus the Car section's zone visibility rules: a
/// zone answers for both sides of the car, draws only when a mapped panel was reported, and
/// fills only when one is open. Agent 104 refit the Polestar 2 hood, tailgate and sunroof
/// contour fractions to that asset's silhouette (Windows outlines every reported panel where
/// macOS shows only open zones) and added the content-box, asset-identity and wheel-centre
/// invariants pinning both schematics to the one drawn body. Agent 119 then pulled the
/// tailgate tip fraction further in, off the rear lamp's outer edge, with a scanline-bound
/// clearance assertion in the content-box test.
/// </summary>
[TestClass]
public sealed class OpeningsSchematicGeometryTests
{
    [TestMethod]
    public void NowSchematicPortsTheMacOsPolestar2Spec()
    {
        var schematic = Slice(
            AppSource("Views/NowPage.xaml.cs"),
            "private UIElement OpeningsSchematic",
            "private Border OpeningChip");

        // Body: the model's own SVG asset (the spec table carries the Polestar 2 fallback's
        // 1645x769 asset and its canonical CarArtwork name), contain-fit into the canvas by
        // the macOS maths for whichever spec the reported model selects.
        StringAssert.Contains(schematic, "new CarArtwork");
        StringAssert.Contains(schematic, "OpeningsSchematicSpecs.ForModel");
        StringAssert.Contains(schematic, "OpeningsSchematicSpecs.Fit(spec)");
        StringAssert.Contains(schematic, "artworkModelName");
        var page = AppSource("Views/NowPage.xaml.cs");
        StringAssert.Contains(page, "\"Polestar 2\"");
        StringAssert.Contains(page, "1645");
        StringAssert.Contains(page, "769");

        // Zone frames are the macOS spec's centre/size fractions, one per zone.
        foreach (var fraction in new[]
        {
            "0.8094", "0.1383", "0.5830", "0.3632",
            "0.5638", "0.3565", "0.4246", "0.2040"
        })
        {
            StringAssert.Contains(schematic, fraction);
        }

        // One profile answers for both sides; the combined Windows flap key takes the
        // charge-lid zone macOS splits into charge lid and fuel flap.
        StringAssert.Contains(schematic, "\"frontLeftDoor\", \"frontRightDoor\"");
        StringAssert.Contains(schematic, "\"rearLeftDoor\", \"rearRightDoor\"");
        StringAssert.Contains(schematic, "\"frontLeftWindow\", \"frontRightWindow\"");
        StringAssert.Contains(schematic, "\"rearLeftWindow\", \"rearRightWindow\"");
        StringAssert.Contains(schematic, "[\"tankLid\"]");

        // Wheels ring the drawn tires at the spec's centres and radius fraction.
        StringAssert.Contains(schematic, "0.8036");
        StringAssert.Contains(schematic, "0.2304");
        StringAssert.Contains(schematic, "0.13135");

        // The refit contour fractions and sunroof height (agent 104): the hood curve follows
        // the nose slope, the tailgate point and bottom edge stay on the bodywork and clear
        // the rear wheel, and the sunroof frame uses its traced height. The tailgate tip and
        // its lower control sit at 0.08 (agent 119): at 0.04 the point still landed on the
        // rear lamp's outer edge in the polestar_outline.svg scanlines.
        StringAssert.Contains(schematic, "height, 0.65, 0.25");
        StringAssert.Contains(schematic, "height, 1, 0.80");
        StringAssert.Contains(schematic, "height, 0.08, 0.80");
        StringAssert.Contains(schematic, "height, 0.08, 0.55");
        StringAssert.Contains(schematic, "height, 0.25, 0.23");
        StringAssert.Contains(schematic, "height, 0.75, 0.05");
        StringAssert.Contains(schematic, "Frame(0.4246, 0.1850, 0.3240, 0.0468)");
        Assert.IsFalse(schematic.Contains("height, 1, 0.58", StringComparison.Ordinal),
            "The pre-refit hood endpoint came back.");
        Assert.IsFalse(schematic.Contains("height, 0, 0.55", StringComparison.Ordinal),
            "The pre-refit tailgate point came back.");
        Assert.IsFalse(schematic.Contains("height, 0.04, 0.55", StringComparison.Ordinal),
            "The pre-119 tailgate tip came back.");
        Assert.IsFalse(schematic.Contains("height, 0.04, 0.80", StringComparison.Ordinal),
            "The pre-119 tailgate lower control came back.");

        // Semantics survive the port: only reported panels draw, only open ones fill, and
        // the container keeps its raw view, its joined name and the scaling Viewbox.
        StringAssert.Contains(schematic, "byKey.TryGetValue");
        StringAssert.Contains(schematic, "if (!anyReported)");
        StringAssert.Contains(schematic, "NowOpeningsPresentation.IsOpen");
        StringAssert.Contains(schematic, "AutomationProperties.SetName(view,");
        // Agent 134: the Viewbox stretches Uniform to the card width (no 340 cap), so the
        // fixed 260x92 canvas fills its card instead of sitting small inside it.
        StringAssert.Contains(schematic, "HorizontalAlignment = HorizontalAlignment.Stretch");
        Assert.IsFalse(schematic.Contains("MaxWidth = 340", StringComparison.Ordinal),
            "The schematic is capped below card width again.");
        StringAssert.Contains(schematic, "Width = 260");
        StringAssert.Contains(schematic, "Height = 92");

        // The placeholder geometry is gone from both the schematic and its old helper.
        Assert.IsFalse(page.Contains("CarSilhouetteGeometry", StringComparison.Ordinal),
            "The placeholder silhouette path came back.");
        Assert.IsFalse(schematic.Contains("Panel(\"hood\", 22, 20", StringComparison.Ordinal),
            "The placeholder rectangles came back.");
        Assert.IsFalse(schematic.Contains("Canvas.SetTop(wheel, 72)", StringComparison.Ordinal),
            "The wheels are detached below the body again.");
    }

    [TestMethod]
    public void CarSchematicMirrorsTheSameMacOsGeometry()
    {
        var xaml = AppSource("Views/CarPage.xaml");
        var schematicStart = xaml.IndexOf("DoorsSchematicVisibility", StringComparison.Ordinal);
        Assert.IsTrue(schematicStart >= 0, "The doors schematic left the Car page.");
        var schematic = xaml[schematicStart..xaml.IndexOf("TyreSensorNote", schematicStart, StringComparison.Ordinal)];

        // Same body, same fitted image rect inside the same fixed canvas.
        StringAssert.Contains(schematic, "ModelName=\"Polestar 2\"");
        StringAssert.Contains(schematic, "Width=\"196.8\"");
        StringAssert.Contains(schematic, "Canvas.Left=\"31.6\"");
        StringAssert.Contains(schematic, "Width=\"260\"");
        StringAssert.Contains(schematic, "Height=\"92\"");

        // The converted contour data, spot-checked at the hood, front door and a wheel ring.
        // The hood and tailgate literals carry the refit fractions (see
        // EveryZoneAndWheelStaysInsideItsSpecsContentBox): the hood's top curve ends lower at
        // the nose, the tailgate's bottom edge stops above the rear tire, and its tip sits
        // inside the rear lamp's outer edge (agent 119).
        StringAssert.Contains(schematic, "M 167.58,33.26 Q 197.88,35.65 214.20,40.91");
        StringAssert.Contains(schematic, "M 79.13,20.02 L 79.13,48.77 L 46.63,48.77 Q 41.76,48.77 41.76,39.78");
        StringAssert.Contains(schematic, "M 85.43,14.87");
        StringAssert.Contains(schematic, "M 124.85,35.53 L 167.82,35.53 L 167.82,60.69");
        Assert.IsFalse(schematic.Contains("214.20,38.81", StringComparison.Ordinal),
            "The pre-refit hood curve came back.");
        Assert.IsFalse(schematic.Contains("79.13,55.95", StringComparison.Ordinal),
            "The pre-refit tailgate bottom edge came back.");
        Assert.IsFalse(schematic.Contains("Q 40.13,48.77 40.13,39.78", StringComparison.Ordinal),
            "The pre-119 tailgate tip came back.");
        StringAssert.Contains(schematic, "Canvas.Left=\"177.66\"");
        StringAssert.Contains(schematic, "Canvas.Top=\"49.65\"");
        StringAssert.Contains(schematic, "Width=\"24.17\"");

        // Zone outlines bind to reported, fills to open; windows joined the drawing.
        StringAssert.Contains(schematic, "FrontDoorReportedVisibility");
        StringAssert.Contains(schematic, "FrontDoorOpenVisibility");
        StringAssert.Contains(schematic, "RearDoorReportedVisibility");
        StringAssert.Contains(schematic, "FrontWindowReportedVisibility");
        StringAssert.Contains(schematic, "RearWindowReportedVisibility");
        StringAssert.Contains(schematic, "FuelFlapReportedVisibility");

        // The placeholder rectangles and detached wheels are gone.
        Assert.IsFalse(schematic.Contains("M 18,64 L 18,40 Q 18,28 32,26", StringComparison.Ordinal),
            "The placeholder silhouette path came back.");
        Assert.IsFalse(schematic.Contains("Canvas.Left=\"30\" Canvas.Top=\"34\"", StringComparison.Ordinal),
            "The placeholder door rectangles came back.");
        Assert.IsFalse(schematic.Contains("Canvas.Top=\"72\"", StringComparison.Ordinal),
            "The wheels are detached below the body again.");
    }

    [TestMethod]
    public void SpecSelectionMirrorsMacOsSpecFor()
    {
        // macOS VehicleOutlineSpec.spec(for:): .polestar3 -> .polestar3, .polestar4 ->
        // .polestar4, default -> .polestar2 (Polestar 1/5/6, every Volvo, unrecognised).
        foreach (var (model, expected) in new[]
        {
            ("Polestar 2", OpeningsSchematicSpec.Polestar2),
            ("Polestar 2 Portal", OpeningsSchematicSpec.Polestar2),
            ("Polestar 3", OpeningsSchematicSpec.Polestar3),
            ("Polestar 3 Consumer", OpeningsSchematicSpec.Polestar3),
            ("POLESTAR 3", OpeningsSchematicSpec.Polestar3),
            ("Polestar 4", OpeningsSchematicSpec.Polestar4),
            ("Polestar 4 Long range", OpeningsSchematicSpec.Polestar4),
            ("Polestar 5", OpeningsSchematicSpec.Polestar2),
            ("Polestar 20", OpeningsSchematicSpec.Polestar2),
            ("Volvo EX30", OpeningsSchematicSpec.Polestar2),
            ("EX30", OpeningsSchematicSpec.Polestar2),
            ("Some other car", OpeningsSchematicSpec.Polestar2),
            ("", OpeningsSchematicSpec.Polestar2),
            (null!, OpeningsSchematicSpec.Polestar2)
        })
        {
            Assert.AreEqual(expected, OpeningsSchematicSpecs.ForModel(model),
                $"Model '{model}' selected the wrong spec.");
        }
    }

    [TestMethod]
    public void SpecGeometryMatchesTheMacOsSpecs()
    {
        // Asset natural sizes, content-box heights and canonical artwork names, as pinned
        // in VehicleOutline.swift's three specs (cross-checked below against that file).
        Assert.AreEqual((1645d, 769d, 0.6738, "Polestar 2"),
            OpeningsSchematicSpecs.Geometry(OpeningsSchematicSpec.Polestar2));
        Assert.AreEqual((2172d, 724d, 0.9266, "Polestar 3"),
            OpeningsSchematicSpecs.Geometry(OpeningsSchematicSpec.Polestar3));
        Assert.AreEqual((2103d, 748d, 0.8250, "Polestar 4"),
            OpeningsSchematicSpecs.Geometry(OpeningsSchematicSpec.Polestar4));

        // Contain-fit into 260x92 with contentScale = min(1, 0.6738 / contentHeight),
        // centred (macOS OutlineGeometry). P2 fits by height at scale 1; P3 fits by width
        // (aspect 3.0) then shrinks; P4 fits by height then shrinks.
        var p2 = OpeningsSchematicSpecs.Fit(OpeningsSchematicSpec.Polestar2);
        Assert.AreEqual(196.8010, p2.ImageWidth, 0.0001);
        Assert.AreEqual(92d, p2.ImageHeight, 0.0001);
        Assert.AreEqual(31.5995, p2.OriginX, 0.0001);
        Assert.AreEqual(0d, p2.OriginY, 0.0001);

        var p3 = OpeningsSchematicSpecs.Fit(OpeningsSchematicSpec.Polestar3);
        Assert.AreEqual(189.0654, p3.ImageWidth, 0.0001);
        Assert.AreEqual(63.0218, p3.ImageHeight, 0.0001);
        Assert.AreEqual(35.4673, p3.OriginX, 0.0001);
        Assert.AreEqual(14.4891, p3.OriginY, 0.0001);

        var p4 = OpeningsSchematicSpecs.Fit(OpeningsSchematicSpec.Polestar4);
        Assert.AreEqual(211.2528, p4.ImageWidth, 0.0001);
        Assert.AreEqual(75.1389, p4.ImageHeight, 0.0001);
        Assert.AreEqual(24.3736, p4.OriginX, 0.0001);
        Assert.AreEqual(8.4305, p4.OriginY, 0.0001);

        // The same constants in the macOS spec table this port mirrors.
        var macOs = File.ReadAllText(Path.Combine(
            RepositoryRoot(), "Sources", "Hisingen", "UI", "Vehicle", "VehicleOutline.swift"));
        foreach (var constant in new[]
        {
            "polestar_outline", "1645", "769", "0.6738",
            "Polestar3silhouette", "2172", "724", "0.9266",
            "Polestar4silhouette", "2103", "748", "0.8250",
            "0.24167", "0.20211", "0.13135"
        })
        {
            StringAssert.Contains(macOs, constant);
        }
    }

    [TestMethod]
    public void EveryZoneAndWheelStaysInsideItsSpecsContentBox()
    {
        // Content boxes from macOS VehicleOutlineSpec (VehicleOutline.swift), in asset space.
        // Every zone's bounds and every wheel centre must lie inside its model's box: a zone
        // outside it is drawn over empty canvas, past the bodywork the asset actually draws.
        // The Polestar 2 sunroof height is the refit traced height (agent 104); every other
        // number here is the macOS spec's own.
        var polestar2Content = (MinX: 0.0267, MinY: 0.1619, MaxX: 0.0267 + 0.9411, MaxY: 0.1619 + 0.6738);
        var polestar2Frames = new[]
        {
            (0.8094, 0.4135, 0.2369, 0.1040), // hood
            (0.1383, 0.4129, 0.2064, 0.3906), // tailgate
            (0.5830, 0.5416, 0.2183, 0.3108), // front door
            (0.3632, 0.5299, 0.2075, 0.3181), // rear door
            (0.5638, 0.2900, 0.2401, 0.1820), // front window
            (0.3565, 0.2776, 0.2097, 0.1599), // rear window
            (0.4246, 0.1850, 0.3240, 0.0468), // sunroof
            (0.2040, 0.3979, 0.0553, 0.0650)  // charge lid
        };
        foreach (var (centreU, centreV, widthFraction, heightFraction) in polestar2Frames)
        {
            AssertZoneInside(
                centreU - widthFraction / 2, centreV - heightFraction / 2,
                centreU + widthFraction / 2, centreV + heightFraction / 2,
                polestar2Content, "Polestar 2 frame zone");
        }

        // Polestar 2 wheels ring the drawn tires: centres and radius fraction of the image
        // height, the u radius following from the 1645/769 fitted aspect. Full circles fit.
        var polestar2RadiusU = 0.13135 * 769d / 1645d;
        foreach (var (wheelU, wheelV) in new[] { (0.8036, 0.6710), (0.2304, 0.6710) })
        {
            AssertZoneInside(
                wheelU - polestar2RadiusU, wheelV - 0.13135,
                wheelU + polestar2RadiusU, wheelV + 0.13135,
                polestar2Content, "Polestar 2 wheel");
        }

        // Agent 119 on-car check for the Polestar 2 tailgate tip, against raster bounds from
        // polestar_outline.svg ink scanlines (1645x769 asset): the leftmost ink at the tip
        // row (y~333, v~0.4324) is x70.0 (u~0.0426, the rear lamp's outer edge) and at the
        // lower curve's worst band (y~368, v~0.479) it is x77.0 (u~0.0468). The refit tip
        // fraction 0.08 puts the point at u = 0.0351 + 0.08*0.2064 = 0.0516, and the lower
        // quadratic (fractions 0.20 -> 0.08 -> 0.08 across, 0.80 -> 0.80 -> 0.55 down) sampled
        // at t=0.75 puts its worst band point at u~0.0532. Both must clear their scanline
        // bound by at least a canvas unit (u >= 1/196.801), so the 1pt stroke cannot graze
        // the lamp edge; the pre-119 fraction 0.04 cleared the tip by only ~0.16 canvas
        // units and sat ~0.19 units outside the band bound.
        var tailgateLeftU = 0.1383 - 0.2064 / 2;
        var tailgateTopV = 0.4129 - 0.3906 / 2;
        var tailgateTipU = tailgateLeftU + 0.08 * 0.2064;
        var tailgateTipV = tailgateTopV + 0.55 * 0.3906;
        Assert.AreEqual(0.4324, tailgateTipV, 0.0001, "The tailgate tip row drifted.");
        Assert.IsTrue(tailgateTipU - 0.0426 >= 0.0076,
            $"Tailgate tip u={tailgateTipU:F4} is within 1.5 canvas units of the rear lamp scanline bound u=0.0426.");
        var lowerBandT = 0.75;
        var lowerBandFractionX = (1 - lowerBandT) * (1 - lowerBandT) * 0.20
            + 2 * lowerBandT * (1 - lowerBandT) * 0.08 + lowerBandT * lowerBandT * 0.08;
        var lowerBandU = tailgateLeftU + lowerBandFractionX * 0.2064;
        Assert.IsTrue(lowerBandU - 0.0468 >= 0.0051,
            $"Tailgate lower curve at u={lowerBandU:F4} is within 1 canvas unit of the rear scanline bound u=0.0468.");

        // Polestar 3/4 traced bounds (endpoints and controls, read off VehicleOutline.swift)
        // and their charge-lid frames, against each model's own content box. Wheel centres
        // are asserted, not full circles: the Polestar 3 tire bottom sits 0.005 past its
        // declared box bottom, inside macOS's own 0.01 ink tolerance for that box.
        var polestar3Content = (MinX: 0.0344, MinY: 0.0267, MaxX: 0.0344 + 0.9245, MaxY: 0.0267 + 0.9266);
        foreach (var (minU, maxU, minV, maxV) in new[]
        {
            (0.6822, 0.9506, 0.3067, 0.4733), // hood
            (0.0389, 0.1506, 0.0950, 0.4617), // tailgate
            (0.4722, 0.6956, 0.3083, 0.6917), // front door
            (0.2528, 0.4678, 0.2900, 0.6917), // rear door
            (0.4544, 0.6294, 0.0800, 0.2967), // front window
            (0.1833, 0.4417, 0.0733, 0.2933), // rear window
            (0.2600, 0.5750, 0.0407, 0.1260)  // sunroof
        })
        {
            AssertZoneInside(minU, minV, maxU, maxV, polestar3Content, "Polestar 3 traced zone");
        }

        AssertZoneInside(0.1791 - 0.0491 / 2, 0.3593 - 0.0715 / 2,
            0.1791 + 0.0491 / 2, 0.3593 + 0.0715 / 2, polestar3Content, "Polestar 3 charge lid");
        foreach (var (wheelU, wheelV) in new[] { (0.8178, 0.7167), (0.2089, 0.7167) })
        {
            AssertZoneInside(wheelU, wheelV, wheelU, wheelV, polestar3Content, "Polestar 3 wheel centre");
        }

        var polestar4Content = (MinX: 0.0289, MinY: 0.0719, MaxX: 0.0289 + 0.9533, MaxY: 0.0719 + 0.8250);
        foreach (var (minU, maxU, minV, maxV) in new[]
        {
            (0.7175, 0.9237, 0.3111, 0.4200), // hood
            (0.0338, 0.1319, 0.2953, 0.5202), // tailgate
            (0.4881, 0.7238, 0.3163, 0.7575), // front door
            (0.2531, 0.4925, 0.2689, 0.7575), // rear door
            (0.4894, 0.6994, 0.1142, 0.3023), // front window
            (0.2169, 0.4612, 0.1002, 0.3005), // rear window
            (0.2500, 0.6000, 0.0877, 0.1797)  // sunroof
        })
        {
            AssertZoneInside(minU, minV, maxU, maxV, polestar4Content, "Polestar 4 traced zone");
        }

        AssertZoneInside(0.1714 - 0.0519 / 2, 0.3670 - 0.0822 / 2,
            0.1714 + 0.0519 / 2, 0.3670 + 0.0822 / 2, polestar4Content, "Polestar 4 charge lid");
        foreach (var (wheelU, wheelV) in new[] { (0.8400, 0.6819), (0.2019, 0.6819) })
        {
            AssertZoneInside(wheelU, wheelV, wheelU, wheelV, polestar4Content, "Polestar 4 wheel centre");
        }

        // The refit keeps the macOS contour command shapes on both pipelines: hood
        // move-quad-line-line-close, tailgate move-line-line-quad-quad-close. The Now
        // geometries' segment counts and the Car literals' command letters must agree.
        var nowPage = AppSource("Views/NowPage.xaml.cs");
        var hoodContour = Slice(nowPage, "HoodContourGeometry(double left", "TailgateContourGeometry(double left");
        Assert.AreEqual(3, CountOccurrences(hoodContour, "Segments.Add"),
            "The hood contour changed shape.");
        var tailgateContour = Slice(nowPage, "TailgateContourGeometry(double left", "FrontDoorContourGeometry(double left");
        Assert.AreEqual(4, CountOccurrences(tailgateContour, "Segments.Add"),
            "The tailgate contour changed shape.");

        var xaml = AppSource("Views/CarPage.xaml");
        Assert.AreEqual("MQLLZ", PathCommands(xaml, "M 167.58,33.26"), "The Car hood path changed shape.");
        Assert.AreEqual("MLLQQZ", PathCommands(xaml, "M 79.13,20.02"), "The Car tailgate path changed shape.");
    }

    [TestMethod]
    public void SchematicBodyAssetAndFitMatchEachMacOsSpec()
    {
        // Which file each spec draws: macOS VehicleOutlineSpec.assetName, resolved through the
        // same PolestarOutlines rule CarArtwork uses, shipped from Sources/Hisingen/Resources.
        // The schematic body and its zones share this one asset; no hero render sits under them.
        foreach (var (spec, file) in new[]
        {
            (OpeningsSchematicSpec.Polestar2, "polestar_outline.svg"),
            (OpeningsSchematicSpec.Polestar3, "Polestar3silhouette.svg"),
            (OpeningsSchematicSpec.Polestar4, "Polestar4silhouette.svg")
        })
        {
            var (naturalWidth, naturalHeight, contentHeight, artworkName) =
                OpeningsSchematicSpecs.Geometry(spec);
            Assert.AreEqual(file, PolestarOutlines.AssetFor(artworkName),
                $"Spec {spec} artwork name '{artworkName}' resolved to the wrong asset.");

            var svgPath = Path.Combine(RepositoryRoot(), "Sources", "Hisingen", "Resources", file);
            Assert.IsTrue(File.Exists(svgPath), $"Shipped outline asset missing: {file}");
            var viewBox = Regex.Match(File.ReadAllText(svgPath), @"viewBox\s*=\s*""[^""]*""").Value;
            var numbers = Regex.Matches(viewBox, @"-?[\d.]+")
                .Select(match => double.Parse(match.Value, CultureInfo.InvariantCulture))
                .ToArray();
            Assert.AreEqual(4, numbers.Length, $"{file} declares no four-number viewBox.");
            Assert.AreEqual(naturalWidth, numbers[2], 0.001, $"{file} viewBox width drifted from the spec.");
            Assert.AreEqual(naturalHeight, numbers[3], 0.001, $"{file} viewBox height drifted from the spec.");

            // Undistorted, centred contain-fit (macOS OutlineGeometry), and every model's ink
            // presenting at the reference height through its contentScale.
            var fit = OpeningsSchematicSpecs.Fit(spec);
            Assert.AreEqual(naturalWidth / naturalHeight, fit.ImageWidth / fit.ImageHeight, 0.0001,
                $"Spec {spec} would stretch its asset.");
            Assert.AreEqual((260d - fit.ImageWidth) / 2, fit.OriginX, 0.0001,
                $"Spec {spec} image is not centred horizontally.");
            Assert.AreEqual((92d - fit.ImageHeight) / 2, fit.OriginY, 0.0001,
                $"Spec {spec} image is not centred vertically.");
            var contentScale = Math.Min(1, OpeningsSchematicSpecs.ReferenceContentHeight / contentHeight);
            Assert.AreEqual(OpeningsSchematicSpecs.ReferenceContentHeight, contentHeight * contentScale, 0.001,
                $"Spec {spec} ink presents at a different height from the others.");
        }

        // Wheel centres are the asset tire centres: Polestar 3/4 spec fractions are their
        // interactive-overlay coordinates over the overlay size (1800x600 and 1600x569),
        // Polestar 2's are its spec centres. The Now wheel tuples carry those same numbers.
        foreach (var (overlayFraction, specValue) in new[]
        {
            ("1472/1800", 0.8178), ("430/600", 0.7167), ("376/1800", 0.2089), ("145/600", 0.24167),
            ("1344/1600", 0.8400), ("388/569", 0.6819), ("323/1600", 0.2019), ("115/569", 0.20211)
        })
        {
            var parts = overlayFraction.Split('/');
            var overlayValue = double.Parse(parts[0], CultureInfo.InvariantCulture)
                / double.Parse(parts[1], CultureInfo.InvariantCulture);
            Assert.AreEqual(specValue, overlayValue, 0.0001,
                $"Overlay fraction {overlayFraction} is not the spec value {specValue}.");
        }

        var nowPage = AppSource("Views/NowPage.xaml.cs");
        StringAssert.Contains(nowPage, "(0.8036, 0.6710, 0.2304, 0.13135)");
        StringAssert.Contains(nowPage, "(0.8178, 0.7167, 0.2089, 0.24167)");
        StringAssert.Contains(nowPage, "(0.8400, 0.6819, 0.2019, 0.20211)");
        var macOs = File.ReadAllText(Path.Combine(
            RepositoryRoot(), "Sources", "Hisingen", "UI", "Vehicle", "VehicleOutline.swift"));
        foreach (var constant in new[] { "0.8036", "0.2304", "0.6710", "0.13135" })
        {
            StringAssert.Contains(macOs, constant);
        }
    }

    private static void AssertZoneInside(
        double minU, double minV, double maxU, double maxV,
        (double MinX, double MinY, double MaxX, double MaxY) contentBox, string label)
    {
        const double tolerance = 0.001;
        Assert.IsTrue(
            minU >= contentBox.MinX - tolerance && maxU <= contentBox.MaxX + tolerance
            && minV >= contentBox.MinY - tolerance && maxV <= contentBox.MaxY + tolerance,
            $"{label} bounds ({minU:F4},{minV:F4})-({maxU:F4},{maxV:F4}) leave the content box " +
            $"({contentBox.MinX:F4},{contentBox.MinY:F4})-({contentBox.MaxX:F4},{contentBox.MaxY:F4}).");
    }

    /// <summary>The command letters of the first Car path whose data starts with <paramrefparamref name="pathStart"/>.</summary>
    private static string PathCommands(string xaml, string pathStart)
    {
        var start = xaml.IndexOf($"Data=\"{pathStart}", StringComparison.Ordinal);
        Assert.IsTrue(start >= 0, $"Car path starting '{pathStart}' not found.");
        var end = xaml.IndexOf('"', start + 6);
        var data = xaml[(start + 6)..end];
        return string.Concat(data.Split(' ')
            .Where(token => token is "M" or "L" or "Q" or "C" or "Z"));
    }

    [TestMethod]
    public void NowSchematicPortsThePolestar3And4TracedSpecs()
    {
        var schematic = Slice(
            AppSource("Views/NowPage.xaml.cs"),
            "private UIElement OpeningsSchematic",
            "private Border OpeningChip");

        // Absolute traced zones in the macOS OutlinePath command form, spot-checked at the
        // hood of each model and at the Polestar 3 rear window's second subpath.
        StringAssert.Contains(schematic, "Mv(0.7106, 0.3067)");
        StringAssert.Contains(schematic, "Mv(0.3106, 0.0867)");
        StringAssert.Contains(schematic, "Mv(0.7175, 0.3146)");
        StringAssert.Contains(schematic, "TracedGeometry(imageOriginX, imageOriginY, imageWidth, imageHeight,");
        StringAssert.Contains(schematic, "BezierSegment");
        StringAssert.Contains(schematic, "Mv(0.4767, 0.3083)");
        StringAssert.Contains(schematic, "Mv(0.4881, 0.3234)");

        // The charge lid stays a frame zone on both models (its macOS .frame placements).
        StringAssert.Contains(schematic, "Frame(0.1791, 0.3593, 0.0491, 0.0715)");
        StringAssert.Contains(schematic, "Frame(0.1714, 0.367, 0.0519, 0.0822)");

        // Each spec's own wheels: centres and radius fractions of the image height.
        StringAssert.Contains(schematic, "0.8178");
        StringAssert.Contains(schematic, "0.2089");
        StringAssert.Contains(schematic, "0.7167");
        StringAssert.Contains(schematic, "0.24167");
        StringAssert.Contains(schematic, "0.8400");
        StringAssert.Contains(schematic, "0.2019");
        StringAssert.Contains(schematic, "0.6819");
        StringAssert.Contains(schematic, "0.20211");

        // The spec table carries each asset's natural size and content height.
        var page = AppSource("Views/NowPage.xaml.cs");
        foreach (var constant in new[] { "2172", "724", "0.9266", "2103", "748", "0.8250" })
        {
            StringAssert.Contains(page, constant);
        }

        // Zone mapping and semantics are the Polestar 2 branch's, shared by all specs:
        // both-sides door/window keys, the tankLid flap zone, draw-only-when-reported.
        Assert.AreEqual(3, CountOccurrences(schematic, "\"frontLeftDoor\", \"frontRightDoor\""));
        Assert.AreEqual(3, CountOccurrences(schematic, "[\"tankLid\"]"));
        StringAssert.Contains(schematic, "if (!anyReported)");
        StringAssert.Contains(schematic, "NowOpeningsPresentation.IsOpen");
    }

    [TestMethod]
    public void CarSchematicPortsThePolestar3And4Specs()
    {
        var xaml = AppSource("Views/CarPage.xaml");
        var schematicStart = xaml.IndexOf("DoorsSchematicVisibility", StringComparison.Ordinal);
        Assert.IsTrue(schematicStart >= 0, "The doors schematic left the Car page.");
        var schematic = xaml[schematicStart..xaml.IndexOf("TyreSensorNote", schematicStart, StringComparison.Ordinal)];

        // One drawing per spec, selected by the section's model name.
        StringAssert.Contains(schematic, "Polestar2SchematicVisibility");
        StringAssert.Contains(schematic, "Polestar3SchematicVisibility");
        StringAssert.Contains(schematic, "Polestar4SchematicVisibility");

        // Each model's own SVG body at the spec's fitted image rect (2dp conversions).
        StringAssert.Contains(schematic, "ModelName=\"Polestar 3\"");
        StringAssert.Contains(schematic, "Width=\"189.07\"");
        StringAssert.Contains(schematic, "Canvas.Left=\"35.47\"");
        StringAssert.Contains(schematic, "Canvas.Top=\"14.49\"");
        StringAssert.Contains(schematic, "ModelName=\"Polestar 4\"");
        StringAssert.Contains(schematic, "Width=\"211.25\"");
        StringAssert.Contains(schematic, "Canvas.Left=\"24.37\"");
        StringAssert.Contains(schematic, "Canvas.Top=\"8.43\"");

        // Converted traced zone data, spot-checked at each hood.
        StringAssert.Contains(schematic, "M 169.82,33.82 C 179.48,34.34 188.61,35.18 196.59,36.65");
        StringAssert.Contains(schematic, "M 175.95,32.07 Q 189.28,31.81 200.50,33.52");

        // Each spec's own wheel rings.
        StringAssert.Contains(schematic, "Canvas.Left=\"174.85\"");
        StringAssert.Contains(schematic, "Width=\"30.46\"");
        StringAssert.Contains(schematic, "Canvas.Left=\"186.64\"");
        StringAssert.Contains(schematic, "Width=\"30.37\"");

        // Every drawing keeps the reported/open bindings: three specs and the utility body, one semantics.
        Assert.AreEqual(4, CountOccurrences(schematic, "HoodReportedVisibility"));
        Assert.AreEqual(4, CountOccurrences(schematic, "FrontDoorOpenVisibility"));
        Assert.AreEqual(4, CountOccurrences(schematic, "FuelFlapReportedVisibility"));
    }

    [TestMethod]
    public void CarSchematicViewboxPreservesCanvasAspectAtAnyHostWidth()
    {
        // Live136: the Car schematic distorted at every size after agent 134 wrapped it in
        // a Uniform Viewbox. The default StretchDirection (DownOnly) caps the measure-time
        // scale at 1, so inside a card wider than the 260 canvas the arranged slot and the
        // canvas disagree in aspect. With StretchDirection=Both the Uniform scale is the
        // host width over the canvas width in both directions, so the drawn aspect equals
        // the canvas aspect at narrow (restored) and wide (maximized) hosts alike. No live
        // WinUI host exists here, so this pins the arithmetic the Viewbox contract gives
        // plus the XAML that selects it, mirroring UiPolishRegressionTests.
        var xaml = AppSource("Views/CarPage.xaml");
        var schematicStart = xaml.IndexOf("DoorsSchematicVisibility", StringComparison.Ordinal);
        Assert.IsTrue(schematicStart >= 0, "The doors schematic left the Car page.");
        var schematic = xaml[schematicStart..xaml.IndexOf("TyreSensorNote", schematicStart, StringComparison.Ordinal)];
        Assert.AreEqual(4, CountOccurrences(schematic, "StretchDirection=\"Both\""),
            "Every Car schematic Viewbox must scale in both directions.");

        const double canvasWidth = 260d;
        const double canvasHeight = 92d;
        foreach (var hostWidth in new[] { 200d, 440d, 900d })
        {
            var scale = hostWidth / canvasWidth;
            var drawnWidth = canvasWidth * scale;
            var drawnHeight = canvasHeight * scale;
            Assert.AreEqual(canvasWidth / canvasHeight, drawnWidth / drawnHeight, 1e-9,
                $"Host width {hostWidth}: Uniform scaling changed the canvas aspect.");
            Assert.AreEqual(hostWidth, drawnWidth, 1e-9,
                $"Host width {hostWidth}: the drawing does not fill the host width.");
        }
    }

    [TestMethod]
    public void ModelNameThreadingSelectsTheSpecOnBothPipelines()
    {
        // Now: the producer sets the selected car's model on the detail, and the card hands
        // it to the schematic, which selects through the shared spec rule.
        var producer = AppSource("App.Now.cs");
        StringAssert.Contains(producer, "providers?.Fleet.Selected");
        StringAssert.Contains(producer, "Build?.ModelName");
        StringAssert.Contains(producer, "ModelName = openingsModelName");
        var nowPage = AppSource("Views/NowPage.xaml.cs");
        StringAssert.Contains(nowPage, "OpeningsSchematic(reported, detail.ModelName)");
        StringAssert.Contains(nowPage,
            "OpeningsSchematic(IReadOnlyList<NowOpeningReading> reported, string? modelName)");

        // A detail built without a model keeps the macOS Polestar 2 fallback.
        var unmodelled = new NowOpeningsDetail([], Locked: true, TailgateLocked: true);
        Assert.IsNull(unmodelled.ModelName);
        Assert.AreEqual(OpeningsSchematicSpec.Polestar2,
            OpeningsSchematicSpecs.ForModel(unmodelled.ModelName));

        // Car: the builder carries the factory build's model name onto the openings section,
        // and the section's per-spec visibility follows it (absent stays Polestar 2; upright-tailed
        // Volvos keep that spec but draw their own body).
        var polestar3 = OpeningsSection(new FactoryBuild("VIN", ModelName: "Polestar 3"));
        Assert.AreEqual("Polestar 3", polestar3.ModelName);
        Assert.AreEqual(OpeningsSchematicSpec.Polestar3, polestar3.SchematicSpec);
        Assert.AreEqual(Microsoft.UI.Xaml.Visibility.Visible, polestar3.Polestar3SchematicVisibility);
        Assert.AreEqual(Microsoft.UI.Xaml.Visibility.Collapsed, polestar3.Polestar2SchematicVisibility);
        Assert.AreEqual(Microsoft.UI.Xaml.Visibility.Collapsed, polestar3.Polestar4SchematicVisibility);

        var unmodelledSection = OpeningsSection(null);
        Assert.IsNull(unmodelledSection.ModelName);
        Assert.AreEqual(Microsoft.UI.Xaml.Visibility.Visible, unmodelledSection.Polestar2SchematicVisibility);

        var volvo = OpeningsSection(new FactoryBuild("VIN", ModelName: "Volvo EX30"));
        Assert.AreEqual(OpeningsSchematicSpec.Polestar2, volvo.SchematicSpec);
        Assert.AreEqual(Microsoft.UI.Xaml.Visibility.Collapsed, volvo.Polestar2SchematicVisibility);
        Assert.AreEqual(Microsoft.UI.Xaml.Visibility.Visible, volvo.UtilitySchematicVisibility);
    }

    private static CarInfoSection OpeningsSection(FactoryBuild? build)
    {
        var details = new CarInfoDetails
        {
            Cards = new[]
            {
                new CarInfoCard("openings", "Doors & openings", "Access",
                    new[]
                    {
                        new CarInfoReading("Front left door", "Closed",
                            key: "frontLeftDoor", openingState: DomainOpeningState.Closed)
                    })
            }
        };
        var sections = CarInfoBuilder.Build(
            null, build, details,
            signedIn: true,
            enabledFeatures: new HashSet<AppFeature> { AppFeature.ExteriorStatus },
            capabilitySupported: true,
            supportedCategories: null,
            vehicleSleeping: false,
            locationConsent: true,
            redact: false,
            now: new DateTimeOffset(2026, 12, 9, 12, 0, 0, TimeSpan.Zero),
            format: new FormatPolicy(LocaleCatalog.Fallback),
            age: (reported, now) => string.Empty,
            text: (key, fallback) => fallback);
        return sections.Single(section => section.AnchorId == "openings");
    }

    private static int CountOccurrences(string source, string needle)
    {
        var count = 0;
        var index = 0;
        int match;
        while ((match = source.IndexOf(needle, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index = match + needle.Length;
        }

        return count;
    }

    [TestMethod]
    public void CarDoorZoneAnswersForBothSidesAndDrawsOnlyWhenReported()
    {
        var section = new CarInfoSection("openings", "Doors & openings", "Access", new[]
        {
            new CarInfoReading("Front right door", "Open", key: "frontRightDoor",
                openingState: DomainOpeningState.Open),
            new CarInfoReading("Rear left door", "Closed", key: "rearLeftDoor",
                openingState: DomainOpeningState.Closed)
        });

        // The right door alone lights the one front-door zone, as macOS groups the pair,
        // while the per-key binding keeps its single-side meaning.
        Assert.AreEqual(Microsoft.UI.Xaml.Visibility.Visible, section.FrontDoorOpenVisibility);
        Assert.AreEqual(Microsoft.UI.Xaml.Visibility.Visible, section.FrontDoorReportedVisibility);
        Assert.AreEqual(Microsoft.UI.Xaml.Visibility.Collapsed, section.FrontLeftDoorOpenVisibility);

        // A reported closed door draws its zone without the warning fill.
        Assert.AreEqual(Microsoft.UI.Xaml.Visibility.Visible, section.RearDoorReportedVisibility);
        Assert.AreEqual(Microsoft.UI.Xaml.Visibility.Collapsed, section.RearDoorOpenVisibility);

        // Nothing reported, nothing drawn: an unknown panel never reads as closed.
        Assert.AreEqual(Microsoft.UI.Xaml.Visibility.Collapsed, section.FrontWindowReportedVisibility);
        Assert.AreEqual(Microsoft.UI.Xaml.Visibility.Collapsed, section.RearWindowReportedVisibility);
        Assert.AreEqual(Microsoft.UI.Xaml.Visibility.Collapsed, section.HoodReportedVisibility);
        Assert.AreEqual(Microsoft.UI.Xaml.Visibility.Collapsed, section.FuelFlapReportedVisibility);
    }

    private static string Slice(string source, string startMarker, string endMarker)
    {
        var start = source.IndexOf(startMarker, StringComparison.Ordinal);
        Assert.IsTrue(start >= 0, $"Start marker not found: {startMarker}");
        var end = source.IndexOf(endMarker, start, StringComparison.Ordinal);
        Assert.IsTrue(end > start, $"End marker not found after {startMarker}: {endMarker}");
        return source[start..end];
    }

    private static string AppSource(string relativePath) =>
        File.ReadAllText(Path.Combine(
            RepositoryRoot(), "Windows", "src", "Hisingen.App",
            relativePath.Replace('/', Path.DirectorySeparatorChar)));

    private static string RepositoryRoot()
    {
        var roots = new System.Collections.Generic.List<string?>
        {
            Environment.GetEnvironmentVariable("HISINGEN_REPO_ROOT"),
            AppContext.BaseDirectory
        };
        foreach (var start in roots)
        {
            var directory = start is null ? null : new DirectoryInfo(start);
            while (directory is not null)
            {
                if (Directory.Exists(Path.Combine(
                        directory.FullName, "Windows", "src", "Hisingen.App")))
                {
                    return directory.FullName;
                }

                directory = directory.Parent;
            }
        }

        throw new InvalidOperationException("Repository root not found from the test assembly.");
    }
}
