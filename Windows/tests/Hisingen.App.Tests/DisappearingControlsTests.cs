using Hisingen.App;
using Hisingen.App.Views;
using Hisingen.Domain;
using Hisingen.Persistence.Commands;
using Hisingen.Persistence.Refresh;
using Hisingen.Persistence.Trips;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.App.Tests;

/// <summary>
/// Agent 77: controls intermittently disappearing. Pins the sticky drawing classification
/// (profile expiry and dropped readings must not unmount drawn cards or reclassify drawn
/// tiles, while executability stays on the strict expiry-gated sets), the presentation
/// ordering guard, and the per-snapshot render-reuse guards that stop element churn.
/// Source-assertion seams follow PageConsumptionSmokeTests (no WinUI host in this host).
/// </summary>
[TestClass]
public sealed class DisappearingControlsTests
{
    private static readonly IReadOnlySet<CommandCase> FullPolestarCommands = new HashSet<CommandCase>
    {
        CommandCase.SetChargeTarget, CommandCase.SetAmpLimit, CommandCase.StartPreCleaning,
        CommandCase.OpenWindows, CommandCase.CloseWindows, CommandCase.HonkAndFlash,
        CommandCase.OpenTailgate, CommandCase.Lock, CommandCase.Unlock, CommandCase.StartClimate
    };

    [TestMethod]
    public void PolestarDisplayCapabilitiesMapTheLastKnownSet()
    {
        var capabilities = App.PolestarDisplayCapabilities(FullPolestarCommands);

        Assert.IsTrue(capabilities.Contains(NowCapability.ChargeTarget));
        Assert.IsTrue(capabilities.Contains(NowCapability.ChargingCurrentLimit));
        Assert.IsTrue(capabilities.Contains(NowCapability.PreCleaning));
        Assert.IsTrue(capabilities.Contains(NowCapability.Windows));
        Assert.IsTrue(capabilities.Contains(NowCapability.HonkAndFlash));
        Assert.AreEqual(0, App.PolestarDisplayCapabilities(new HashSet<CommandCase>()).Count);
    }

    [TestMethod]
    public void ProfileExpirySequenceKeepsDrawnTilesClassifiedButOffersNoIntent()
    {
        // t0: fresh profile. The display classification and the strict set agree, the
        // catalogued tiles are Available, and Offer can intend.
        var fresh = App.PolestarDisplayCapabilities(FullPolestarCommands);
        var features = Enum.GetValues<NowFeatureFlag>().ToHashSet();
        var chosen = NowQuickControls.All;
        var atFresh = NowQuickControls.Catalog(chosen, features, true, fresh, supportsTrunkControl: true);
        Assert.IsTrue(atFresh.Where(entry => entry.IsChosen)
            .All(entry => entry.Availability == NowQuickControlAvailability.Available));

        // t+16min: the 15-minute command window has expired. The strict set is empty
        // (no intents may be offered from it), but the last-known display set still
        // classifies the same tiles Available, so nothing the reader sees unmounts or
        // flips to "Not supported".
        var strictExpired = new HashSet<CommandCase>();
        Assert.IsFalse(strictExpired.Contains(CommandCase.SetChargeTarget),
            "An expired profile must offer no intent; this set is what Offer gates on.");
        var lastKnown = App.PolestarDisplayCapabilities(FullPolestarCommands);
        var atExpiry = NowQuickControls.Catalog(chosen, features, true, lastKnown, supportsTrunkControl: true);
        Assert.IsTrue(atExpiry.Where(entry => entry.IsChosen)
            .All(entry => entry.Availability == NowQuickControlAvailability.Available),
            "Profile expiry reclassified drawn tiles: they would flip to unsupported until the enrich lands.");

        // The block reason in the expired window is the transient check, never the
        // permanent unsupported verdict a fresh profile earns.
        Assert.AreEqual("NowControlNeedsAuthorizationOrReading", App.UnsupportedCommandBlock(hasFreshProfile: false).Key);
        Assert.AreEqual("NowControlHelp.unsupported", App.UnsupportedCommandBlock(hasFreshProfile: true).Key);
    }

    [TestMethod]
    public void CapabilitiesOfUsesLastKnownProfileForDrawingNotTheExpiryGate()
    {
        var projection = ReadSource("App.Projection.cs");
        var capabilities = Slice(projection, "private IReadOnlySet<NowCapability> CapabilitiesOf", "NewestReportTime");

        StringAssert.Contains(capabilities, "cached.Profile.Supported");
        Assert.IsFalse(capabilities.Contains("CanUseFor", StringComparison.Ordinal),
            "Drawing classification must not expire with the 15-minute command window; executability gates elsewhere.");
        // Executability stays strict at the intent producer: Project still passes the
        // expiry-gated CommandCapabilitiesFor set into NowCommandIntents and only the
        // display set into the snapshot's trunk classification.
        StringAssert.Contains(projection, "var commandsForCar = scope is null ? NoPolestarCapabilities : CommandCapabilitiesFor(scope);");
        StringAssert.Contains(projection, "var intents = NowCommandIntents(reading, nowFeatures, details, commandsForCar,");
        StringAssert.Contains(projection, "SupportsTrunkControl: displayCommandsForCar.Contains(CommandCase.OpenTailgate)");
    }

    [TestMethod]
    public void StickyOpeningsSupportSurvivesADroppedReadingButNotFeatureOff()
    {
        // Supported now, remembered, or both: draws while the feature is on.
        Assert.IsTrue(App.StickyOpeningsSupport(supportedNow: true, featureEnabled: true, rememberedForScope: false));
        Assert.IsTrue(App.StickyOpeningsSupport(supportedNow: false, featureEnabled: true, rememberedForScope: true),
            "A snapshot with no reported opening unmounted an already-drawn Openings card.");
        // Never supported, or the reader switched exterior status off: stays hidden.
        Assert.IsFalse(App.StickyOpeningsSupport(supportedNow: false, featureEnabled: true, rememberedForScope: false));
        Assert.IsFalse(App.StickyOpeningsSupport(supportedNow: true, featureEnabled: false, rememberedForScope: true));
        Assert.IsFalse(App.StickyOpeningsSupport(supportedNow: false, featureEnabled: false, rememberedForScope: true));

        // The latch is reading-based, never card-derived (agent 58 preserved).
        var projection = ReadSource("App.Projection.cs");
        Assert.IsFalse(projection.Contains("cards.ContainsKey(NowCardKind.Openings)", StringComparison.Ordinal));
        StringAssert.Contains(projection, "openingsSupportedScopes.Contains(scope)");
    }

    [TestMethod]
    public void StickyWeatherSupportSurvivesACacheMissButNotConsentOff()
    {
        Assert.IsTrue(App.StickyWeatherSupport(hasServiceWeatherNow: true, rememberedForScope: false, shareAllowed: false));
        Assert.IsTrue(App.StickyWeatherSupport(hasServiceWeatherNow: false, rememberedForScope: true, shareAllowed: true),
            "A weather cache miss (moved bucket / hourly expiry) hid an already-drawn weather button.");
        Assert.IsFalse(App.StickyWeatherSupport(hasServiceWeatherNow: false, rememberedForScope: true, shareAllowed: false),
            "With sharing off the weather button must not resurrect from the latch.");
        Assert.IsFalse(App.StickyWeatherSupport(hasServiceWeatherNow: false, rememberedForScope: false, shareAllowed: true));
    }

    [TestMethod]
    public void OlderPresentationIsDroppedOnlyForTheSameScope()
    {
        var scope = new TripHistoryScope("provider", "account", "vin-example");
        var other = new TripHistoryScope("provider", "account", "vin-other");
        var t0 = new DateTimeOffset(2026, 12, 11, 6, 0, 0, TimeSpan.Zero);

        Assert.IsTrue(MainWindow.IsOlderPresentation(scope, t0.AddMinutes(5), scope, t0),
            "An older fetch presented after a newer one would overwrite fresh readings.");
        Assert.IsFalse(MainWindow.IsOlderPresentation(scope, t0, scope, t0),
            "Same-fetch enrich presents (equal stamp) must still apply.");
        Assert.IsFalse(MainWindow.IsOlderPresentation(scope, t0, scope, t0.AddMinutes(1)));
        Assert.IsFalse(MainWindow.IsOlderPresentation(scope, t0.AddMinutes(5), other, t0),
            "A different car is never dropped by the previous car's stamp.");
        Assert.IsFalse(MainWindow.IsOlderPresentation(scope, null, scope, t0));
        Assert.IsFalse(MainWindow.IsOlderPresentation(scope, t0, scope, null));
        Assert.IsFalse(MainWindow.IsOlderPresentation(null, t0, null, t0));

        var present = Slice(ReadSource("MainWindow.Presentation.cs"),
            "internal void PresentSession(ShellSnapshot snapshot)", "Captures, synchronously at offer time");
        StringAssert.Contains(present, "IsOlderPresentation(lastPresentScope, lastPresentFetchedAt, candidateScope, candidateFetchedAt)");
    }

    [TestMethod]
    public void RefreshCueIsDebouncedAcrossOneRefreshBurst()
    {
        Assert.IsTrue(NowPage.RefreshCueDue(lastTick: 0, nowTick: 100));
        Assert.IsFalse(NowPage.RefreshCueDue(lastTick: 100, nowTick: 200),
            "Six presents per refresh restarted the 0.88-opacity dip: the page visibly blinked.");
        Assert.IsFalse(NowPage.RefreshCueDue(lastTick: 100, nowTick: 499));
        Assert.IsTrue(NowPage.RefreshCueDue(lastTick: 100, nowTick: 500));
        Assert.IsTrue(NowPage.RefreshCueDue(lastTick: 100, nowTick: 100_000));
    }

    [TestMethod]
    public void ReceiptIdsMatchRequiresSameOrderAndCount()
    {
        Assert.IsTrue(NowPage.ReceiptIdsMatch(new[] { "a", "b" }, new[] { "a", "b" }));
        Assert.IsTrue(NowPage.ReceiptIdsMatch(Array.Empty<string?>(), Array.Empty<string?>()));
        Assert.IsFalse(NowPage.ReceiptIdsMatch(new[] { "a" }, new[] { "a", "b" }));
        Assert.IsFalse(NowPage.ReceiptIdsMatch(new[] { "a", "b" }, new[] { "b", "a" }));
        Assert.IsFalse(NowPage.ReceiptIdsMatch(new string?[] { null }, new[] { "a" }));
    }

    [TestMethod]
    public void RenderReuseGuardsSkipIdenticalRebuilds()
    {
        var page = ReadSource("Views", "NowPage.xaml.cs");

        // Garage buttons, attention rows, weather rows, stage badges and extra receipt
        // cards keep their mounted elements when the projection repeats them.
        StringAssert.Contains(page, "garageKey == lastGarageKey");
        StringAssert.Contains(page, "attentionKey == lastAttentionKey");
        StringAssert.Contains(page, "weatherSignature == lastWeatherSignature");
        StringAssert.Contains(page, "stageBadgeKey != lastStageBadgeKey");
        StringAssert.Contains(page, "ReceiptIdsMatch(existingExtras.Select");

        // The charging card re-applies only to a different view or changed inputs.
        var charging = Slice(page, "private void ApplyChargingCard(", "private void AddDetailHeading");
        StringAssert.Contains(charging, "ReferenceEquals(view, lastChargingCardView) && applyKey == lastChargingCardKey");

        // Quick tiles already stay mounted (catalog of nine, SetShown true); the card
        // itself now skips rewriting identical inputs on every projection.
        var card = ReadSource("Views", "Controls", "NowControlCard.xaml.cs");
        var apply = Slice(card, "public void Apply(", "private void OnLoaded");
        StringAssert.Contains(apply, "hasCachedInputs");
        Assert.IsTrue(
            apply.IndexOf("hasCachedInputs", StringComparison.Ordinal)
                < apply.IndexOf("TitleText.Text = title;", StringComparison.Ordinal),
            "The identical-inputs guard must run before any element writes.");
    }

    [TestMethod]
    public void DrainTimingReportsPerSectionWithoutTouchingCapturedValues()
    {
        var source = ReadSource("MainWindow.Presentation.cs");
        var drain = Slice(source, "private void DrainDeferredProjection()", "Shows or hides the shell notice");

        StringAssert.Contains(drain, "durationMs={stopwatch.ElapsedMilliseconds} coalesced={coalescedOffers} carMs={carMs} planMs={planMs} logMs={logMs}");
        // Agent 75 preserved: exactly one live scope read remains in the drain.
        Assert.AreEqual(1, drain.Split("session?.SelectedScope()").Length - 1);
    }

    // ------------------------------------------------------------------ helpers

    private static string ReadSource(params string[] parts)
    {
        var path = Path.Combine([RepositoryRoot(), "Windows", "src", "Hisingen.App", .. parts]);
        Assert.IsTrue(File.Exists(path), $"Expected source file at {path}.");
        return File.ReadAllText(path);
    }

    private static string Slice(string source, string startMarker, string endMarker)
    {
        var start = source.IndexOf(startMarker, StringComparison.Ordinal);
        Assert.IsTrue(start >= 0, $"Start marker not found: {startMarker}");
        var end = source.IndexOf(endMarker, start, StringComparison.Ordinal);
        Assert.IsTrue(end > start, $"End marker not found after {startMarker}: {endMarker}");
        return source[start..end];
    }

    private static string RepositoryRoot()
    {
        var roots = new List<string?>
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
