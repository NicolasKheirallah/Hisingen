using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Hisingen.Domain;
using Hisingen.Persistence.Providers;
using Hisingen.Persistence.Refresh;
using Hisingen.Persistence.Security;
using Hisingen.Persistence.Trips;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

/// <summary>
/// Wires the sanitized macOS fixtures from Tests/HisingenTests/Fixtures into the Windows
/// providers. Every payload is read from the checkout; the adapters and domain decoders do all
/// the interpreting, and a fake transport is the only outbound seam. No live call is made.
/// </summary>
[TestClass]
public sealed class ProviderFixtureTests
{
    private const string VolvoVehicles = "volvo-vehicles-list.json";
    private const string VolvoBev = "volvo-vehicle-details-bev.json";
    private const string VolvoPhev = "volvo-vehicle-details-phev.json";
    private const string VolvoIce = "volvo-vehicle-details-ice.json";
    private const string VolvoPartial = "volvo-vehicle-details-partial.json";
    private const string VolvoUnknownFields = "volvo-vehicle-details-unknown-fields.json";
    private const string VolvoEnergy = "volvo-energy-state.json";
    private const string VolvoCapabilities = "volvo-energy-capabilities.json";
    private const string VolvoOdometer = "volvo-odometer.json";
    private const string VolvoAccessibility = "volvo-command-accessibility.json";
    private const string VolvoEngineStatus = "volvo-engine-status.json";
    private const string PolestarVehicles = "polestar-portal-vehicles.json";
    private const string PolestarBattery = "polestar-portal-battery.json";
    private const string PolestarOdometer = "polestar-portal-odometer.json";
    private const string PolestarHealth = "polestar-portal-health.json";
    private const string PolestarExterior = "polestar-portal-exterior.json";
    private const string PolestarAvailability = "polestar-portal-availability.json";
    private const string PolestarLocation = "polestar-portal-location.json";
    private const string PolestarClimate = "polestar-portal-telemetry-parking-climatization.json";
    private const string PolestarCleaning = "polestar-portal-telemetry-pre-cleaning.json";
    private const string PolestarTargetSoc = "polestar-portal-charging-target-soc.json";
    private const string PolestarAmpLimit = "polestar-portal-charging-amp-limit.json";
    private const string PolestarChargeLocations = "polestar-portal-charging-charge-locations.json";
    private const string PolestarGlobalChargeTimer = "polestar-portal-charging-global-charge-timer.json";
    private const string PolestarChargeNow = "polestar-portal-charging-charge-now.json";
    private const string PolestarParkingClimateTimer = "polestar-portal-charging-parking-climate-timer.json";
    private const string PolestarConsumerCars = "account-cars-multi.json";
    private const string GraphQLError = "graphql-error.json";
    private const string TibberPrices = "home-assistant-tibber-prices.json";

    private const string Account = "fixture-account";
    private const string Vin = "YSMVSEDE6PL147228";
    private const string ConsumerVin = "LP5SVSEDEKML000001";
    private const string PortalOnlyVin = "YSMTEST0000000001";
    private static readonly DateTimeOffset Now = new(2026, 8, 15, 10, 0, 0, TimeSpan.Zero);
    private static readonly TripHistoryScope VehicleScope = new(PolestarProvider.ProviderName, Account, Vin);

    /// <summary>
    /// Declared before use: reading a fixture without one of these entries throws, so a test
    /// cannot quietly substitute inline JSON or skip a payload it meant to exercise.
    /// </summary>
    private static readonly (string File, string Expectation)[] Expectations =
    [
        (VolvoVehicles, "Source vehicle-list shape used as the base for Volvo discovery."),
        (VolvoBev, "Battery-electric Volvo detail: ELECTRIC, EX30, 64 kWh."),
        (VolvoPhev, "Plug-in Volvo detail: PETROL/ELECTRIC, XC60, 18.8 kWh."),
        (VolvoIce, "Combustion Volvo detail: DIESEL, XC90, no pack."),
        (VolvoPartial, "Partial Volvo detail: fuel only, no model or capability block."),
        (VolvoUnknownFields, "Unmodelled fields and unknown fuel type stay unavailable."),
        (VolvoEnergy, "Complete Volvo energy block with miles-free canonical units."),
        (VolvoCapabilities, "True/false capability flags and a nested getEnergyState container."),
        (VolvoOdometer, "Volvo status odometer reading."),
        (VolvoAccessibility, "String availability token UNAVAILABLE, not a JSON boolean."),
        (VolvoEngineStatus, "Status payload that deliberately omits odometer, fuel and speed."),
        (PolestarVehicles, "Portal VIN list with a consumer-only twin in the other fixture."),
        (PolestarBattery, "Flat portal battery document: SOC, range and charge power."),
        (PolestarOdometer, "Flat portal odometer document in metres."),
        (PolestarHealth, "Flat portal health document with service, warning and tyre fields."),
        (PolestarExterior, "Flat portal exterior document with lock, alarm and every opening."),
        (PolestarAvailability, "Flat portal availability document with usage mode."),
        (PolestarLocation, "Flat portal location document with coordinate, altitude and speed strings."),
        (PolestarClimate, "Portal parking-climatization document with status, seats and session window."),
        (PolestarCleaning, "Portal pre-cleaning document with measured air quality."),
        (PolestarTargetSoc, "Nested portal charge target with its setting mode."),
        (PolestarAmpLimit, "Nested portal charge-current limit."),
        (PolestarChargeLocations, "Portal saved charge locations with timers and departure times."),
        (PolestarGlobalChargeTimer, "Portal global charge timer with a pending acknowledgement."),
        (PolestarChargeNow, "Portal synced charge-now override."),
        (PolestarParkingClimateTimer, "Portal climate timers including a one-shot entry."),
        (PolestarConsumerCars, "Consumer getConsumerCarsV2 string/int fields."),
        (GraphQLError, "Root GraphQL authorisation error with data null."),
        (TibberPrices, "Home Assistant Tibber price service response; no Windows decoder yet.")
    ];

    [TestMethod]
    public void FixtureSetIsLocatedByWalkingUpFromTheTestAssemblyAndEveryExpectationHasAFile()
    {
        var directory = FixtureDirectory();
        Assert.IsTrue(Directory.Exists(directory), $"Fixture directory '{directory}' does not exist.");
        Assert.IsTrue(Directory.GetFiles(directory, "volvo-*.json").Length > 0, "No volvo-*.json fixtures were found.");
        Assert.IsTrue(Directory.GetFiles(directory, "polestar-portal-*.json").Length > 0,
            "No polestar-portal-*.json fixtures were found.");
        Assert.AreEqual(1, Directory.GetFiles(directory, "home-assistant-tibber-prices.json").Length,
            "The Tibber price fixture is missing or duplicated.");

        Assert.IsTrue(Expectations.Length > 0, "There are no fixture expectations to verify.");
        Assert.AreEqual(Expectations.Length,
            Expectations.Select(entry => entry.File).Distinct(StringComparer.Ordinal).Count(),
            "A fixture was declared twice; remove the duplicate expectation.");

        foreach (var (file, expectation) in Expectations)
        {
            Assert.IsFalse(string.IsNullOrWhiteSpace(expectation), $"Fixture '{file}' has an empty expectation.");
            using var document = ReadFixture(file);
            Assert.AreEqual(JsonValueKind.Object, document.RootElement.ValueKind,
                $"Fixture '{file}' is not the JSON object the provider expects.");
        }
    }

    [TestMethod]
    public async Task VolvoDiscoveryFromSanitizedFixtureShapesFindsBevPhevIceAndUnknownWithoutFabricatingFields()
    {
        string[] details = [VolvoBev, VolvoPhev, VolvoIce, VolvoPartial, VolvoUnknownFields];
        var provider = NewVolvoProvider(out var transport);
        transport.Set(VolvoProvider.VehiclesPath, Ok(VolvoListFromDetails(details)));
        foreach (var detail in details)
        {
            var vin = DataObject(detail)["vin"]?.GetValue<string>();
            Assert.IsFalse(string.IsNullOrEmpty(vin), $"Fixture '{detail}' has no VIN.");
            transport.Set($"{VolvoProvider.VehiclesPath}/{vin}", Ok(Text(detail)));
        }

        var vehicles = await provider.DiscoverAsync(new VolvoRequestScope(Account));

        Assert.AreEqual(details.Length, vehicles.Count,
            "Every detail fixture must produce exactly one vehicle.");
        Assert.AreEqual(VolvoDrivetrainKind.Bev, vehicles[0].Drivetrain.Kind);
        Assert.AreEqual("EX30", vehicles[0].Model);
        Assert.AreEqual(2024, vehicles[0].ModelYear);
        Assert.AreEqual(64d, vehicles[0].ReportedBatteryCapacityKwh);
        Assert.AreEqual(VolvoDiscoveredVehicle.UnknownLabel, vehicles[0].BrandOrUnknown);
        Assert.IsFalse(vehicles[0].Drivetrain.HasFuelRange);
        // The BEV detail fixture has no capabilities block: absence is unknown, not unsupported.
        Assert.AreEqual(VolvoCapabilityStatus.Unknown, vehicles[0].CapabilityStatus("batteryChargeLevel"));

        Assert.AreEqual(VolvoDrivetrainKind.Phev, vehicles[1].Drivetrain.Kind);
        Assert.AreEqual("XC60", vehicles[1].Model);
        Assert.AreEqual(2023, vehicles[1].ModelYear);
        Assert.IsTrue(vehicles[1].Drivetrain.HasElectricRange);
        Assert.IsTrue(vehicles[1].Drivetrain.HasFuelRange);
        var phevBattery = vehicles[1].Drivetrain.PhevBattery;
        Assert.IsTrue(phevBattery.HasValue);
        Assert.IsNotNull(phevBattery);
        Assert.AreEqual(18.8d, phevBattery!.Value.NominalKwh, 1e-9);
        Assert.AreEqual(14.9d, phevBattery!.Value.UsableKwh, 1e-9);

        Assert.AreEqual(VolvoDrivetrainKind.Ice, vehicles[2].Drivetrain.Kind);
        Assert.AreEqual("XC90", vehicles[2].Model);
        Assert.AreEqual(2019, vehicles[2].ModelYear);
        Assert.IsNull(vehicles[2].ReportedBatteryCapacityKwh, "A combustion car has no pack in the fixture.");
        Assert.IsFalse(vehicles[2].Drivetrain.HasElectricRange);
        Assert.IsTrue(vehicles[2].Drivetrain.HasFuelRange);

        Assert.AreEqual(VolvoDrivetrainKind.MildHybrid, vehicles[3].Drivetrain.Kind);
        Assert.AreEqual(2025, vehicles[3].ModelYear);
        Assert.IsNull(vehicles[3].Model, "A fuel-only fixture must not gain a model name.");
        Assert.AreEqual(VolvoDiscoveredVehicle.UnknownLabel, vehicles[3].BrandOrUnknown);

        Assert.AreEqual(VolvoDrivetrainKind.Unknown, vehicles[4].Drivetrain.Kind);
        Assert.AreEqual("Concept Recharge X", vehicles[4].Model);
        Assert.AreEqual(2027, vehicles[4].ModelYear);
        Assert.IsNull(vehicles[4].ReportedBatteryCapacityKwh);
        Assert.AreEqual(VolvoCapabilityStatus.Unknown, vehicles[4].CapabilityStatus("chargingStatus"));

        Assert.AreEqual(details.Length,
            transport.Calls.Count(call => call.Path.StartsWith($"{VolvoProvider.VehiclesPath}/", StringComparison.Ordinal)),
            "No detail fixture was silently skipped.");
    }

    [TestMethod]
    public void VolvoCapabilityFixtureDistinguishesSupportedUnsupportedAndAbsentFlags()
    {
        var provider = NewVolvoProvider(out var transport);
        var detail = DataObject(VolvoBev);
        detail["capabilities"] = DataObject(VolvoCapabilities).DeepClone();
        // A key removed from the real payload must read as unknown, never as false.
        ((JsonObject)detail["capabilities"]!["getEnergyState"]!).Remove("chargingType");
        var vin = detail["vin"]!.GetValue<string>();
        transport.Set(VolvoProvider.VehiclesPath, Ok(SingleVolvoList(vin)));
        transport.Set($"{VolvoProvider.VehiclesPath}/{vin}", Ok(new JsonObject { ["data"] = detail }.ToJsonString()));

        var vehicles = provider.DiscoverAsync(new VolvoRequestScope(Account)).GetAwaiter().GetResult();

        Assert.AreEqual(1, vehicles.Count);
        Assert.AreEqual(VolvoDrivetrainKind.Bev, vehicles[0].Drivetrain.Kind);
        Assert.AreEqual(VolvoCapabilityStatus.Supported, vehicles[0].CapabilityStatus("batteryChargeLevel"));
        Assert.AreEqual(VolvoCapabilityStatus.Supported, vehicles[0].CapabilityStatus("electricRange"));
        Assert.AreEqual(VolvoCapabilityStatus.Unavailable, vehicles[0].CapabilityStatus("targetBatteryChargeLevel"));
        Assert.AreEqual(VolvoCapabilityStatus.Unknown, vehicles[0].CapabilityStatus("chargingType"));
    }

    [TestMethod]
    public async Task VolvoTelemetryUsesTheSanitizedEnergyAndStatusFixturesAndKeepsUnreportedReadingsNull()
    {
        var provider = NewVolvoProvider(out var transport);
        transport.Set(VolvoProvider.EnergyPath, Ok(Text(VolvoEnergy)));
        // The fixtures cover odometer and availability; the status fixture set has no fuel-percent
        // or speed reading, so those keys must stay missing instead of turning into zero.
        transport.Set(VolvoProvider.StatusPath, Ok(MergeData(VolvoOdometer, VolvoAccessibility)));

        var read = await provider.ReadTelemetryDetailedAsync(new VolvoRequestScope(Account, Vin));
        var values = read.Snapshot.Values;

        Assert.AreEqual(VolvoTelemetryCompleteness.Partial, read.Completeness);
        Assert.AreEqual(68d, values[VolvoProvider.BatteryChargeLevelKey]);
        Assert.AreEqual(210d, values[VolvoProvider.ElectricRangeKey]);
        Assert.AreEqual(7400d, values[VolvoProvider.ChargingPowerKey]);
        Assert.AreEqual(16d, values[VolvoProvider.ChargingCurrentLimitKey]);
        Assert.AreEqual(90d, values[VolvoProvider.TargetChargeLevelKey]);
        Assert.AreEqual(95d, values[VolvoProvider.EstimatedChargingTimeKey]);
        Assert.AreEqual(42317d, values[VolvoProvider.OdometerKey]);
        Assert.IsNull(values[VolvoProvider.FuelLevelKey]);
        Assert.IsNull(values[VolvoProvider.SpeedKey]);
        CollectionAssert.Contains(read.Snapshot.Missing.ToArray(), VolvoProvider.FuelLevelKey);
        CollectionAssert.Contains(read.Snapshot.Missing.ToArray(), VolvoProvider.SpeedKey);
        // The availability flag is a reported false (the car is unavailable), not a missing
        // numeric reading turned into zero, so it is the one zero this snapshot may carry.
        Assert.IsFalse(values
            .Where(pair => pair.Key != NowTelemetry.VehicleAvailable)
            .Select(pair => pair.Value)
            .Any(value => value == 0d), "A missing reading must never become zero.");
        Assert.AreEqual(0d, values[NowTelemetry.VehicleAvailable]);
        Assert.AreEqual("POWER_SAVING_MODE", read.AvailabilityReason);
        Assert.AreEqual(VolvoChargingStateKind.Charging, read.ChargingState.Kind);
        Assert.AreEqual(false, read.Availability, "The UNAVAILABLE string token decodes to false.");
        Assert.AreEqual(Now, read.Snapshot.FetchedAt);
        Assert.AreEqual(2, transport.Calls.Count);
        Assert.AreEqual(Vin, transport.Calls[0].Headers["vin"]);
    }

    [TestMethod]
    public async Task VolvoErroredFixtureFieldIsUnavailableThroughTheDecoderAndLeavesTheRestPartial()
    {
        var energy = DataObject(VolvoEnergy);
        var battery = (JsonObject)energy["batteryChargeLevel"]!;
        battery["status"] = "ERROR";
        Assert.IsNull(VolvoTelemetry.ReadNumber(
            battery["value"]!.GetValue<double>(), battery["status"]!.GetValue<string>()));

        var provider = NewVolvoProvider(out var transport);
        transport.Set(VolvoProvider.EnergyPath, Ok(new JsonObject { ["data"] = energy }.ToJsonString()));
        transport.Set(VolvoProvider.StatusPath, Ok(Text(VolvoOdometer)));

        var read = await provider.ReadTelemetryDetailedAsync(new VolvoRequestScope(Account, Vin));

        Assert.AreEqual(VolvoTelemetryCompleteness.Partial, read.Completeness);
        Assert.IsNull(read.Snapshot.Values[VolvoProvider.BatteryChargeLevelKey]);
        CollectionAssert.Contains(read.Snapshot.Missing.ToArray(), VolvoProvider.BatteryChargeLevelKey);
        Assert.AreEqual(210d, read.Snapshot.Values[VolvoProvider.ElectricRangeKey]);
        Assert.AreEqual(42317d, read.Snapshot.Values[VolvoProvider.OdometerKey]);
        Assert.IsNull(read.Availability, "The engine-status fixture reports no availability token.");
        Assert.IsFalse(read.Snapshot.Values.Values.Any(value => value == 0d));
    }

    [TestMethod]
    public async Task VolvoRateLimitedStatusRetainsEnergyFixtureReadingsAndCarriesRetryAfter()
    {
        var provider = NewVolvoProvider(out var transport);
        transport.Set(VolvoProvider.EnergyPath, Ok(Text(VolvoEnergy)));
        transport.Set(VolvoProvider.StatusPath,
            new VolvoHttpResponse(429, null, TimeSpan.FromSeconds(30), "rate_limited"));

        var read = await provider.ReadTelemetryDetailedAsync(new VolvoRequestScope(Account, Vin));

        Assert.AreEqual(VolvoTelemetryCompleteness.Partial, read.Completeness);
        Assert.AreEqual(ReadingAcquisition.Degraded, read.Snapshot.Acquisition);
        Assert.AreEqual(TimeSpan.FromSeconds(30), read.RetryAfter);
        Assert.AreEqual("rate_limited", read.ErrorCode);
        Assert.AreEqual(210d, read.Snapshot.Values[VolvoProvider.ElectricRangeKey]);
        Assert.IsNull(read.Snapshot.Values[VolvoProvider.OdometerKey]);
    }

    [TestMethod]
    public void PolestarConsumerCarsFixtureDecodesThroughTheSharedFieldDecoder()
    {
        using var document = ReadFixture(PolestarConsumerCars);
        var decoder = PolestarTelemetry.Decoder(
            PolestarTelemetryMode.Augmented, TelemetryChannel.ConsumerGraphQL);

        var cars = PolestarTelemetry.DecodeConsumerCars(document.RootElement, decoder);

        Assert.AreEqual(2, cars.Count);
        Assert.AreEqual(ConsumerVin, cars[0].Vin.Value);
        Assert.AreEqual("Polestar 4", cars[0].ModelName.Value);
        Assert.AreEqual("2024", cars[0].ModelYear.Value, "The StringOrInt wire shape stays text.");
        Assert.AreEqual(ReadingProvenance.Cached, cars[0].ModelName.Provenance);
        Assert.AreEqual("2024W22", cars[0].StructureWeek.Value);

        var stripped = JsonNode.Parse(document.RootElement.GetRawText())!.AsObject();
        ((JsonArray)stripped["data"]!["getConsumerCarsV2"]!)[0]!.AsObject().Remove("pno34");
        using var strippedDocument = JsonDocument.Parse(stripped.ToJsonString());
        var withoutPno = PolestarTelemetry.DecodeConsumerCars(strippedDocument.RootElement, decoder);
        Assert.IsFalse(withoutPno[0].Pno34.IsAvailable, "A removed field stays unavailable, not empty.");
        Assert.IsNull(withoutPno[0].Pno34.Value);
    }

    [TestMethod]
    public async Task PolestarAugmentedDiscoveryMergesPortalAndConsumerFixtureCarsWithTheRightProvenance()
    {
        var transport = new FakePolestarTransport((uri, _) =>
        {
            if (uri.AbsolutePath.EndsWith("/v1/vehicles", StringComparison.Ordinal))
            {
                return PolestarHttpResponse.Json(200, Text(PolestarVehicles));
            }

            if (uri.AbsolutePath.Contains("mystar-v2", StringComparison.Ordinal))
            {
                return PolestarHttpResponse.Json(200, Text(PolestarConsumerCars));
            }

            throw new InvalidOperationException($"No fixture route for '{uri}'.");
        });
        var provider = NewPolestarProvider(transport, PolestarMode.Augmented);

        var discovery = await provider.DiscoverAsync(VehicleScope);

        Assert.AreEqual(4, discovery.Cars.Count);
        Assert.AreEqual(ReadingProvenance.Observed, discovery.Provenance[Vin]);
        Assert.AreEqual(ReadingProvenance.Observed, discovery.Provenance[PortalOnlyVin]);
        Assert.AreEqual(ReadingProvenance.Cached, discovery.Provenance[ConsumerVin]);
        Assert.AreEqual(ReadingProvenance.Cached, discovery.Provenance["LP2SVSEDEKML000002"]);

        var consumerCar = discovery.Cars.Single(car => car.Vin.Value == ConsumerVin);
        Assert.AreEqual("Polestar 4", consumerCar.ModelName.Value);
        Assert.AreEqual(ReadingProvenance.Cached, consumerCar.ModelName.Provenance);
        var portalOnly = discovery.Cars.Single(car => car.Vin.Value == PortalOnlyVin);
        Assert.IsFalse(portalOnly.ModelName.IsAvailable, "The portal fixture carries only a VIN.");
        Assert.AreEqual(0, discovery.Warnings.Count);
    }

    [TestMethod]
    public async Task PolestarPortalTelemetryUsesFixtureDomainsAsObservedAndLeavesTargetSocMissing()
    {
        var transport = PortalFixtureTransport();
        var provider = NewPolestarProvider(transport, PolestarMode.DataPortal);

        var result = await provider.ReadTelemetryAsync(VehicleScope);

        Assert.AreEqual(78.5d, result.Values["battery"]);
        Assert.AreEqual(340d, result.Values["range"]);
        Assert.AreEqual(48_500d, result.Values["chargingPowerWatts"]);
        Assert.AreEqual(42_150.8d, result.Values["odometer"].GetValueOrDefault(), 1e-6);
        Assert.IsNull(result.Values["targetSoc"]);
        CollectionAssert.Contains(result.Missing.ToArray(), "targetSoc");
        Assert.AreEqual(ReadingProvenance.Observed, result.Provenance["battery"]);
        Assert.AreEqual(ReadingProvenance.Observed, result.Provenance["odometer"]);
        Assert.AreEqual(ReadingProvenance.Unavailable, result.Provenance["targetSoc"]);
        Assert.IsFalse(result.QuotaExhausted);
        Assert.AreEqual(0, result.Warnings.Count);
        // The charging flag is a reported yes or no, so its zero is not a stand-in for a reading.
        // `chargerConnection` is an enum whose Connected value is also zero; it is the only other
        // reported zero this fixture may carry.
        Assert.IsFalse(result.Values.Any(pair => pair.Key != "isCharging"
            && pair.Key != NowTelemetry.ChargerConnection && pair.Value == 0d));
        Assert.AreEqual(2, transport.Calls.Count);
    }

    [TestMethod]
    public async Task PolestarPortalChargingDomainsUseChargingPathsAndDecodeEverySetting()
    {
        var transport = new FakePolestarTransport((uri, _) => PortalFixtureResponse(uri));
        var provider = NewPolestarProvider(transport, PolestarMode.DataPortal);
        var features = new HashSet<string>
        {
            AppFeatures.Id(AppFeature.ChargingDetails),
            AppFeatures.Id(AppFeature.TripMeters),
            AppFeatures.Id(AppFeature.VehicleHealth),
            AppFeatures.Id(AppFeature.ExteriorStatus),
            AppFeatures.Id(AppFeature.VehicleAvailability),
            AppFeatures.Id(AppFeature.VehicleLocation),
            AppFeatures.Id(AppFeature.ClimateStatus),
            AppFeatures.Id(AppFeature.AirQuality)
        };

        var result = await provider.ReadTelemetryAsync(VehicleScope, default, features);

        // Battery and odometer keep arriving through the telemetry segment.
        Assert.AreEqual(78.5d, result.Values["battery"]);
        Assert.AreEqual(340d, result.Values["range"]);
        Assert.AreEqual(48_500d, result.Values["chargingPowerWatts"]);
        Assert.AreEqual(42_150.8d, result.Values["odometer"].GetValueOrDefault(), 1e-6);
        Assert.AreEqual((double)(int)DomainChargingState.Charging,
            result.Values[VehicleReadouts.ChargingStateKey]);

        // Charging settings decode from their nested portal shapes.
        Assert.AreEqual(80d, result.Values["targetSoc"]);
        Assert.AreEqual(1d, result.Values["chargeTargetSettingMode"]);
        Assert.AreEqual(16d, result.Values[VolvoProvider.ChargingCurrentLimitKey]);
        Assert.AreEqual(16d, result.Values["chargeLocationAmpLimitAmps"]);
        Assert.AreEqual(90d, result.Values["chargeLocationMinimumSocPercent"]);
        Assert.AreEqual(1d, result.Values["chargeLocationsCount"]);
        Assert.AreEqual(1d, result.Values["chargeLocationChargeTimerCount"]);
        Assert.AreEqual(1d, result.Values["chargeLocationDepartureTimerCount"]);
        Assert.AreEqual(1d, result.Values["globalChargeTimerCount"]);
        Assert.AreEqual(1d, result.Values["globalChargeTimerActive"]);
        Assert.AreEqual(23d, result.Values["globalChargeTimerStartHour"]);
        Assert.AreEqual(0d, result.Values["globalChargeTimerStartMinute"]);
        Assert.AreEqual(6d, result.Values["globalChargeTimerEndHour"]);
        Assert.AreEqual(0d, result.Values["globalChargeTimerEndMinute"]);
        Assert.AreEqual(1d, result.Values["globalChargeTimerSyncPending"]);
        Assert.AreEqual(2d, result.Values["climateTimersCount"]);
        Assert.AreEqual(2d, result.Values["climateTimerActiveCount"]);
        Assert.AreEqual(1d, result.Values["climateTimerOneShotCount"]);
        Assert.AreEqual(7d, result.Values["climateTimerStartHour"]);
        Assert.AreEqual(30d, result.Values["climateTimerStartMinute"]);
        Assert.AreEqual(1d, result.Values[NowTelemetry.ChargingOverride]);

        // Flat health fields, including the NORMAL no-warning tokens and tyres.
        Assert.AreEqual(180d, result.Values["daysToService"]);
        Assert.AreEqual(15_400d, result.Values["distanceToServiceKm"]);
        Assert.AreEqual(320d, result.Values["engineHoursToService"]);
        Assert.AreEqual(0d, result.Values["serviceWarning"]);
        Assert.AreEqual(0d, result.Values["lowVoltageBatteryWarning"]);
        Assert.AreEqual(0d, result.Values["exteriorLightWarning"]);
        Assert.AreEqual(280d, result.Values[NowTelemetry.TyrePressure("frontLeft")]);
        Assert.AreEqual(290d, result.Values[NowTelemetry.TyrePressure("rearLeft")]);
        Assert.AreEqual((double)NowTyreWarning.None,
            result.Values[NowTelemetry.TyreWarning("frontLeft")]);

        // Exterior, availability, location, climate and pre-cleaning shapes.
        Assert.AreEqual(1d, result.Values[NowTelemetry.Locked]);
        Assert.AreEqual(0d, result.Values[TraySignals.AlarmTriggeredKey]);
        Assert.AreEqual(2d, result.Values["frontLeftDoor"]);
        Assert.AreEqual(1d, result.Values["tailgateLocked"]);
        Assert.AreEqual(1d, result.Values[NowTelemetry.VehicleAvailable]);
        Assert.AreEqual(57.70887d, result.Values["latitude"].GetValueOrDefault(), 1e-9);
        Assert.AreEqual(11.97456d, result.Values["longitude"].GetValueOrDefault(), 1e-9);
        Assert.AreEqual(24.5d, result.Values[CarTelemetry.AltitudeKey]);
        Assert.AreEqual(180d, result.Values[CarTelemetry.HeadingKey]);
        Assert.AreEqual(1d, result.Values[TraySignals.ClimateActiveKey]);
        Assert.AreEqual(18d, result.Values[NowTelemetry.ClimateMinutes]);
        Assert.AreEqual(16.5d, result.Values["interiorTemperatureCelsius"]);
        Assert.AreEqual(21d, result.Values[NowTelemetry.ClimateRequestedTemperature]);
        Assert.AreEqual(2d, result.Values[NowTelemetry.DriverSeatHeating]);
        Assert.AreEqual(1d, result.Values[NowTelemetry.SteeringWheelHeating]);
        Assert.AreEqual(2d, result.Values["climateVentilation"]);
        Assert.AreEqual(1_716_299_980d, result.Values["climateSessionStartedAtUnixSeconds"]);
        Assert.AreEqual(1d, result.Values[NowTelemetry.MainClimateState]);
        Assert.AreEqual(0d, result.Values[NowTelemetry.Cleaning]);
        Assert.AreEqual(25d, result.Values["airQualityIndex"]);
        Assert.AreEqual(8d, result.Values["particulateMatter25"]);

        // The portal breakdown uses the same Wh keys the diagnostics card reads.
        Assert.AreEqual(1_022_760d, result.Values["energyManualTripDrivingWh"]);
        Assert.AreEqual(25_900d, result.Values["energySinceChargeDrivingWh"]);
        Assert.IsFalse(result.Values.ContainsKey("energyManualTripDriving"));
        Assert.AreEqual("INACTIVE", provider.CarData(VehicleScope)?.Connectivity?.UsageMode);

        var paths = transport.Calls.Select(uri => uri.AbsolutePath).ToArray();
        string[] chargingDomains =
        [
            "target-soc", "amp-limit", "charge-locations", "global-charge-timer",
            "parking-climate-timer", "charge-now"
        ];
        foreach (var domain in chargingDomains)
        {
            Assert.IsTrue(paths.Any(path => path.EndsWith(
                    $"/v1/vehicles/{Vin}/charging/{domain}", StringComparison.Ordinal)),
                $"Charging domain '{domain}' must use the /charging/ segment.");
            Assert.IsFalse(paths.Any(path => path.EndsWith(
                    $"/telemetry/{domain}", StringComparison.Ordinal)),
                $"Charging domain '{domain}' must not use /telemetry/.");
        }

        string[] telemetryDomains =
        [
            "battery", "odometer", "health", "exterior", "availability", "location",
            "parking-climatization", "pre-cleaning"
        ];
        foreach (var domain in telemetryDomains)
        {
            Assert.IsTrue(paths.Any(path => path.EndsWith(
                    $"/v1/vehicles/{Vin}/telemetry/{domain}", StringComparison.Ordinal)),
                $"Telemetry domain '{domain}' must use the /telemetry/ segment.");
            Assert.IsFalse(paths.Any(path => path.EndsWith(
                    $"/charging/{domain}", StringComparison.Ordinal)),
                $"Telemetry domain '{domain}' must not use /charging/.");
        }

        Assert.AreEqual(0, result.FailedDomains.Count);
        Assert.AreEqual(0, result.AbsentDomains.Count);
    }

    [TestMethod]
    public async Task PolestarPortalGoldenSnapshotCoversEveryDecodedDomainAtOnce()
    {
        var transport = new FakePolestarTransport((uri, _) => PortalFixtureResponse(uri));
        var provider = NewPolestarProvider(transport, PolestarMode.DataPortal);
        var features = new HashSet<string>
        {
            AppFeatures.Id(AppFeature.ChargingDetails),
            AppFeatures.Id(AppFeature.RemoteCharging),
            AppFeatures.Id(AppFeature.TripMeters),
            AppFeatures.Id(AppFeature.VehicleHealth),
            AppFeatures.Id(AppFeature.ExteriorStatus),
            AppFeatures.Id(AppFeature.VehicleAvailability),
            AppFeatures.Id(AppFeature.VehicleLocation),
            AppFeatures.Id(AppFeature.ClimateStatus),
            AppFeatures.Id(AppFeature.AirQuality),
            AppFeatures.Id(AppFeature.ChargeLocations),
            AppFeatures.Id(AppFeature.ChargingSchedule)
        };

        var result = await provider.ReadTelemetryAsync(VehicleScope, default, features);

        var expected = new Dictionary<string, double?>(StringComparer.Ordinal)
        {
            ["battery"] = 78.5,
            ["range"] = 340,
            ["chargingPowerWatts"] = 48_500,
            ["odometer"] = 42_150.8,
            [VehicleReadouts.ChargingStateKey] = (int)DomainChargingState.Charging,
            ["targetSoc"] = 80,
            ["chargeTargetSettingMode"] = 1,
            [VolvoProvider.ChargingCurrentLimitKey] = 16,
            ["chargeLocationsCount"] = 1,
            ["chargeLocationAmpLimitAmps"] = 16,
            ["chargeLocationMinimumSocPercent"] = 90,
            ["chargeLocationChargeTimerCount"] = 1,
            ["chargeLocationDepartureTimerCount"] = 1,
            ["globalChargeTimerCount"] = 1,
            ["globalChargeTimerStartHour"] = 23,
            ["globalChargeTimerEndHour"] = 6,
            ["climateTimersCount"] = 2,
            ["climateTimerOneShotCount"] = 1,
            ["daysToService"] = 180,
            ["distanceToServiceKm"] = 15_400,
            ["engineHoursToService"] = 320,
            [NowTelemetry.Locked] = 1,
            [TraySignals.AlarmTriggeredKey] = 0,
            [NowTelemetry.VehicleAvailable] = 1,
            ["latitude"] = 57.70887,
            ["longitude"] = 11.97456,
            [CarTelemetry.AltitudeKey] = 24.5,
            [TraySignals.ClimateActiveKey] = 1,
            [NowTelemetry.ClimateMinutes] = 18,
            [NowTelemetry.ClimateRequestedTemperature] = 21,
            [NowTelemetry.Cleaning] = 0,
            ["airQualityIndex"] = 25,
            ["particulateMatter25"] = 8,
            ["energyManualTripDrivingWh"] = 1_022_760,
            ["energySinceChargeDrivingWh"] = 25_900
        };

        foreach (var (key, value) in expected)
        {
            Assert.AreEqual(value!.Value, result.Values[key]!.Value, 1e-6,
                $"Golden value for '{key}' changed.");
            Assert.AreEqual(ReadingProvenance.Observed, result.Provenance.GetValueOrDefault(key),
                $"Golden reading '{key}' must stay observed.");
        }

        Assert.AreEqual(0, result.FailedDomains.Count);
        Assert.AreEqual(0, result.AbsentDomains.Count);
        Assert.AreEqual("INACTIVE", provider.CarData(VehicleScope)?.Connectivity?.UsageMode);
    }

    [TestMethod]
    public async Task PolestarPortalOptionalDomainErrorsKeepSiblingReadingsAndStayExplicit()
    {
        var failOptional = false;
        var forbidOptional = false;
        var odometerMeters = 42_150_800L;
        var transport = new FakePolestarTransport((uri, _) =>
        {
            var path = uri.AbsolutePath;
            if (path.EndsWith("/telemetry/battery", StringComparison.Ordinal))
            {
                return PolestarHttpResponse.Json(200, Text(PolestarBattery));
            }

            if (path.EndsWith("/telemetry/odometer", StringComparison.Ordinal))
            {
                return PolestarHttpResponse.Json(200, new JsonObject
                {
                    ["data"] = new JsonObject
                    {
                        ["vin"] = Vin,
                        ["odometerMeters"] = odometerMeters
                    }
                }.ToJsonString());
            }

            if (path.EndsWith("/charging/target-soc", StringComparison.Ordinal))
            {
                return forbidOptional
                    ? PolestarHttpResponse.Json(403, """{"error":"forbidden"}""")
                    : failOptional
                        ? PolestarHttpResponse.Json(404, """{"error":"missing"}""")
                        : PolestarHttpResponse.Json(200, Text(PolestarTargetSoc));
            }

            if (path.EndsWith("/charging/amp-limit", StringComparison.Ordinal))
            {
                return forbidOptional
                    ? PolestarHttpResponse.Json(403, """{"error":"forbidden"}""")
                    : failOptional
                        ? PolestarHttpResponse.Json(500, """{"error":"server"}""")
                        : PolestarHttpResponse.Json(200, Text(PolestarAmpLimit));
            }

            if (path.EndsWith("/charging/charge-locations", StringComparison.Ordinal))
            {
                return failOptional
                    ? PolestarHttpResponse.Json(200, """{"data":""")
                    : PolestarHttpResponse.Json(200, Text(PolestarChargeLocations));
            }

            if (path.EndsWith("/charging/global-charge-timer", StringComparison.Ordinal))
            {
                return PolestarHttpResponse.Json(200, Text(PolestarGlobalChargeTimer));
            }

            if (path.EndsWith("/charging/charge-now", StringComparison.Ordinal))
            {
                return failOptional
                    ? PolestarHttpResponse.Json(404, """{"error":{"code":"DATA_NOT_AVAILABLE"}}""")
                    : PolestarHttpResponse.Json(200, Text(PolestarChargeNow));
            }

            throw new InvalidOperationException($"No fixture route for '{uri}'.");
        });
        var provider = NewPolestarProvider(transport, PolestarMode.DataPortal);
        var features = new HashSet<string>
        {
            AppFeatures.Id(AppFeature.ChargingDetails),
            AppFeatures.Id(AppFeature.TripMeters)
        };

        var first = await provider.ReadTelemetryAsync(VehicleScope, default, features);
        Assert.AreEqual(78.5d, first.Values["battery"]);
        Assert.AreEqual(80d, first.Values["targetSoc"]);
        Assert.AreEqual(16d, first.Values[VolvoProvider.ChargingCurrentLimitKey]);
        Assert.AreEqual(1d, first.Values["chargeLocationsCount"]);
        Assert.AreEqual(1d, first.Values[NowTelemetry.ChargingOverride]);
        Assert.AreEqual(0, first.FailedDomains.Count);
        Assert.AreEqual(0, first.AbsentDomains.Count);

        failOptional = true;
        odometerMeters = 42_200_000;
        var second = await provider.ReadTelemetryAsync(VehicleScope, default, features);

        // Sibling domains still decode and apply; the failed settings keep their last reading
        // instead of turning into zero or blanking the refresh.
        Assert.AreEqual(78.5d, second.Values["battery"]);
        Assert.AreEqual(42_200d, second.Values["odometer"]);
        Assert.AreEqual(80d, second.Values["targetSoc"]);
        Assert.AreEqual(16d, second.Values[VolvoProvider.ChargingCurrentLimitKey]);
        Assert.AreEqual(1d, second.Values["chargeLocationsCount"]);
        Assert.AreEqual(1d, second.Values[NowTelemetry.ChargingOverride]);
        Assert.AreEqual(1d, second.Values["globalChargeTimerActive"]);

        CollectionAssert.Contains(second.FailedDomains.ToArray(), "target-soc");
        CollectionAssert.Contains(second.FailedDomains.ToArray(), "amp-limit");
        CollectionAssert.Contains(second.FailedDomains.ToArray(), "charge-locations");
        CollectionAssert.Contains(second.AbsentDomains.ToArray(), "charge-now");
        Assert.IsFalse(second.FailedDomains.Contains("battery", StringComparer.Ordinal));
        Assert.IsFalse(second.FailedDomains.Contains("odometer", StringComparer.Ordinal));
        Assert.IsFalse(second.FailedDomains.Contains("global-charge-timer", StringComparer.Ordinal));
        Assert.IsTrue(second.Warnings.Any(warning =>
            warning.StartsWith("domain-unavailable:target-soc", StringComparison.Ordinal)));
        Assert.IsTrue(second.Warnings.Any(warning =>
            warning.StartsWith("domain-unreadable:charge-locations", StringComparison.Ordinal)));

        // A fresh provider has no previous reading to retain, so the failed domains stay absent
        // rather than being published as zeros.
        var fresh = await NewPolestarProvider(transport, PolestarMode.DataPortal)
            .ReadTelemetryAsync(VehicleScope, default, features);
        Assert.AreEqual(78.5d, fresh.Values["battery"]);
        Assert.AreEqual(42_200d, fresh.Values["odometer"]);
        Assert.IsNull(fresh.Values["targetSoc"]);
        Assert.IsFalse(fresh.Values.ContainsKey(VolvoProvider.ChargingCurrentLimitKey));
        Assert.IsFalse(fresh.Values.ContainsKey("chargeLocationsCount"));
        Assert.IsFalse(fresh.Values.ContainsKey(NowTelemetry.ChargingOverride));

        // A domain-scoped 403 is a permission on that endpoint, not a dead VIN bearer: the
        // sibling battery and odometer still decode in the same refresh.
        forbidOptional = true;
        var forbidden = await NewPolestarProvider(transport, PolestarMode.DataPortal)
            .ReadTelemetryAsync(VehicleScope, default, features);
        Assert.AreEqual(78.5d, forbidden.Values["battery"]);
        Assert.AreEqual(42_200d, forbidden.Values["odometer"]);
        CollectionAssert.Contains(forbidden.FailedDomains.ToArray(), "target-soc");
        CollectionAssert.Contains(forbidden.FailedDomains.ToArray(), "amp-limit");
        Assert.IsTrue(forbidden.Warnings.Any(warning =>
            warning.StartsWith("domain-forbidden:target-soc", StringComparison.Ordinal)));
    }

    [TestMethod]
    public async Task PolestarPortalBareTargetSocDocumentAcceptsTheNestedValueShape()
    {
        var transport = new FakePolestarTransport((uri, _) =>
        {
            var path = uri.AbsolutePath;
            if (path.EndsWith("/telemetry/battery", StringComparison.Ordinal))
            {
                return PolestarHttpResponse.Json(200, Text(PolestarBattery));
            }

            if (path.EndsWith("/telemetry/odometer", StringComparison.Ordinal))
            {
                return PolestarHttpResponse.Json(200, Text(PolestarOdometer));
            }

            if (path.EndsWith("/charging/target-soc", StringComparison.Ordinal))
            {
                // The portal also serves the domain as a bare document, and some payloads
                // wrap the percentage in `value` rather than `batteryChargeTargetLevel`.
                return PolestarHttpResponse.Json(200,
                    """{"vin":"YSMVSEDE6PL147228","targetSoc":{"value":80}}""");
            }

            return PolestarHttpResponse.Json(404, """{"error":{"code":"DATA_NOT_AVAILABLE"}}""");
        });
        var provider = NewPolestarProvider(transport, PolestarMode.DataPortal);
        var features = new HashSet<string>
        {
            AppFeatures.Id(AppFeature.ChargingDetails),
            AppFeatures.Id(AppFeature.TripMeters)
        };

        var result = await provider.ReadTelemetryAsync(VehicleScope, default, features);

        Assert.AreEqual(80d, result.Values["targetSoc"]);
        Assert.AreEqual(78.5d, result.Values["battery"]);
        Assert.AreEqual(42_150.8d, result.Values["odometer"].GetValueOrDefault(), 1e-6);
        CollectionAssert.Contains(result.AbsentDomains.ToArray(), "amp-limit");
        CollectionAssert.DoesNotContain(result.FailedDomains.ToArray(), "target-soc");
    }

    [TestMethod]
    public async Task PolestarQuotaExhaustionOnOneFixtureDomainKeepsObservedValuesAndAppliesTheOther()
    {
        var throttleBattery = false;
        var odometerMeters = 42_150_800L;
        var transport = new FakePolestarTransport((uri, _) =>
        {
            if (uri.AbsolutePath.EndsWith("/telemetry/battery", StringComparison.Ordinal))
            {
                return throttleBattery
                    ? PolestarHttpResponse.Json(429, """{"error":"quota"}""", 30)
                    : PolestarHttpResponse.Json(200, Text(PolestarBattery));
            }

            if (uri.AbsolutePath.EndsWith("/telemetry/odometer", StringComparison.Ordinal))
            {
                var data = DataObject(PolestarOdometer);
                data["odometerMeters"] = odometerMeters;
                return PolestarHttpResponse.Json(200, new JsonObject { ["data"] = data }.ToJsonString());
            }

            throw new InvalidOperationException($"No fixture route for '{uri}'.");
        });
        var provider = NewPolestarProvider(transport, PolestarMode.DataPortal);

        var first = await provider.ReadTelemetryAsync(VehicleScope);
        Assert.AreEqual(78.5d, first.Values["battery"]);
        Assert.AreEqual(42_150.8d, first.Values["odometer"].GetValueOrDefault(), 1e-6);

        throttleBattery = true;
        odometerMeters = 42_200_000L;
        var second = await provider.ReadTelemetryAsync(VehicleScope);

        Assert.IsTrue(second.QuotaExhausted);
        Assert.AreEqual(78.5d, second.Values["battery"], "A blocked domain keeps its prior reading.");
        Assert.AreEqual(ReadingProvenance.Observed, second.Provenance["battery"]);
        Assert.AreEqual(42_200d, second.Values["odometer"], "The answering domain still applies.");
        Assert.AreEqual(first.FetchedAt, second.FetchedAt);
        Assert.IsNotNull(provider.Quota.RetryAfterUntil);
    }

    [TestMethod]
    public async Task PolestarGraphQLErrorFixtureFailsClosedWithoutPublishingAFabricatedValue()
    {
        var transport = new FakePolestarTransport((uri, _) =>
            uri.AbsolutePath.Contains("mystar-v2", StringComparison.Ordinal)
                ? PolestarHttpResponse.Json(200, Text(GraphQLError))
                : throw new InvalidOperationException($"No fixture route for '{uri}'."));
        var provider = NewPolestarProvider(transport, PolestarMode.Consumer);

        using var document = ReadFixture(GraphQLError);
        var summary = GraphQLResponseInspector.Inspect(document.RootElement);
        Assert.AreEqual(GraphQLErrorClass.Fatal, summary.Class);
        Assert.AreEqual(1, summary.Summaries.Count);
        StringAssert.Contains(summary.Summaries[0], "carTelematicsV2");
        Assert.IsFalse(summary.Summaries[0].Contains("Not authorized", StringComparison.Ordinal),
            "The backend's free-text message must never leave the decoder.");

        var failure = await Assert.ThrowsExactlyAsync<PolestarProviderException>(
            async () => await provider.ReadTelemetryAsync(VehicleScope));
        StringAssert.Contains(failure.Message, "carTelematicsV2");
    }

    [TestMethod]
    public void HomeAssistantTibberFixtureIsParsedButHasNoWindowsPriceDecoder()
    {
        using var document = ReadFixture(TibberPrices);
        var prices = document.RootElement
            .GetProperty("service_response").GetProperty("prices").GetProperty("Home");

        Assert.AreEqual(4, prices.GetArrayLength());
        var starts = new DateTimeOffset[prices.GetArrayLength()];
        var index = 0;
        foreach (var slot in prices.EnumerateArray())
        {
            var value = slot.GetProperty("price");
            Assert.AreEqual(JsonValueKind.Number, value.ValueKind);
            Assert.IsTrue(double.IsFinite(value.GetDouble()));
            starts[index++] = DateTimeOffset.Parse(
                slot.GetProperty("start_time").GetString()!, CultureInfo.InvariantCulture);
        }

        Assert.AreEqual(0.62d, prices[0].GetProperty("price").GetDouble(), 1e-9);
        Assert.AreEqual(0.39d, prices[3].GetProperty("price").GetDouble(), 1e-9);
        Assert.AreEqual(TimeSpan.FromMinutes(15), starts[1] - starts[0]);
        Assert.AreEqual(TimeSpan.FromMinutes(15), starts[3] - starts[2]);
        // The Windows port only detects the tibber component today; it has no price endpoint or
        // decoder to feed this payload into, so the fixture is parsed but not adapter-wired.
    }

    private static string FixtureDirectory()
    {
        // An isolated --artifacts-path run copies the sanitized fixtures beside the test
        // assembly; a normal checkout run still finds the source tree by walking up.
        var copied = Path.Combine(AppContext.BaseDirectory, "Fixtures");
        if (Directory.Exists(copied))
        {
            return copied;
        }

        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var candidate = Path.Combine(directory.FullName, "Tests", "HisingenTests", "Fixtures");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }

            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException(
            $"Could not find Tests/HisingenTests/Fixtures by walking up from '{AppContext.BaseDirectory}'.");
    }

    private static JsonDocument ReadFixture(string file)
    {
        if (!Expectations.Any(entry => string.Equals(entry.File, file, StringComparison.Ordinal)))
        {
            throw new InvalidOperationException(
                $"Fixture '{file}' is used without a declared expectation; add it to {nameof(Expectations)}.");
        }

        var path = Path.Combine(FixtureDirectory(), file);
        if (!File.Exists(path))
        {
            throw new FileNotFoundException($"Sanitized fixture '{file}' is missing from '{FixtureDirectory()}'.", path);
        }

        try
        {
            return JsonDocument.Parse(File.ReadAllText(path));
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException($"Sanitized fixture '{file}' is not valid JSON.", exception);
        }
    }

    private static string Text(string file)
    {
        using var document = ReadFixture(file);
        return document.RootElement.GetRawText();
    }

    private static JsonObject DataObject(string file)
    {
        // The source envelope is optional: the partial-detail fixture is a bare root object.
        // Return a detached clone so a test can reparent it into a composed payload.
        var root = JsonNode.Parse(Text(file))!.AsObject();
        var data = root["data"] as JsonObject ?? root;
        return (JsonObject)data.DeepClone()!;
    }

    private static string MergeData(params string[] files)
    {
        var merged = new JsonObject();
        foreach (var file in files)
        {
            foreach (var field in DataObject(file))
            {
                merged[field.Key] = field.Value?.DeepClone();
            }
        }

        return new JsonObject { ["data"] = merged }.ToJsonString();
    }

    private static string VolvoListFromDetails(string[] detailFiles)
    {
        using var list = ReadFixture(VolvoVehicles);
        var root = JsonNode.Parse(list.RootElement.GetRawText())!.AsObject();
        var entries = root["data"]!.AsArray();
        Assert.AreEqual(2, entries.Count, "The source list fixture must keep its two VINs.");

        var detailVins = new List<string>(detailFiles.Length);
        foreach (var file in detailFiles)
        {
            var vin = DataObject(file)["vin"]?.GetValue<string>();
            Assert.IsFalse(string.IsNullOrEmpty(vin), $"Fixture '{file}' has no VIN.");
            detailVins.Add(vin!);
        }

        // The list fixture's two VINs are the BEV and PHEV detail fixtures themselves. Discovery
        // reads one detail per list entry, so appending those VINs again would fabricate two
        // duplicate vehicles. Keep every VIN exactly once, in detail-fixture order; assert the
        // source entries are all covered so no fixture is silently dropped instead.
        var declared = new HashSet<string>(detailVins, StringComparer.Ordinal);
        Assert.AreEqual(detailVins.Count, declared.Count, "Two detail fixtures declare the same VIN.");
        var sourceVins = entries.Select(entry => entry?["vin"]?.GetValue<string>()).ToArray();
        Assert.IsTrue(sourceVins.All(vin => !string.IsNullOrEmpty(vin) && declared.Contains(vin!)),
            "A source-list VIN has no matching detail fixture; discovery would fabricate a vehicle.");
        entries.Clear();
        foreach (var vin in detailVins)
        {
            entries.Add(new JsonObject { ["vin"] = vin });
        }

        Assert.AreEqual(detailFiles.Length, entries.Count,
            "Every detail fixture must map to exactly one vehicle-list entry.");
        return root.ToJsonString();
    }

    private static string SingleVolvoList(string vin) =>
        new JsonObject { ["data"] = new JsonArray { new JsonObject { ["vin"] = vin } } }.ToJsonString();

    private static VolvoProvider NewVolvoProvider(out FakeVolvoTransport transport)
    {
        transport = new FakeVolvoTransport();
        return new VolvoProvider(
            transport, new InMemoryCredentialStore(),
            new TokenLifecycle(new TokenLifecycle.Policy(_ => 300, TimeSpan.Zero)),
            () => Now, fixtureMode: true);
    }

    private static PolestarProvider NewPolestarProvider(
        IPolestarTransport transport, PolestarMode mode)
    {
        var tokens = new TokenLifecycle(new TokenLifecycle.Policy(_ => 60, TimeSpan.Zero));
        tokens.Adopt(new TokenLifecycle.Grant("fixture-access-token", null, 3600), Now);
        return new PolestarProvider(
            transport, new InMemoryCredentialStore(), tokens, () => Now, mode);
    }

    [TestMethod]
    public async Task PolestarPortalKeepsUndecodedBatteryFieldsForTheDiagnosticsCard()
    {
        var battery = JsonNode.Parse(Text(PolestarBattery))!.AsObject();
        battery["data"]!.AsObject()["futureBatteryField"] = 12.5;
        var transport = new FakePolestarTransport((uri, _) =>
            uri.AbsolutePath.EndsWith("/telemetry/battery", StringComparison.Ordinal)
                ? PolestarHttpResponse.Json(200, battery.ToJsonString())
                : PolestarHttpResponse.Json(200, Text(PolestarOdometer)));
        var provider = NewPolestarProvider(transport, PolestarMode.DataPortal);

        await provider.ReadTelemetryAsync(VehicleScope);

        CollectionAssert.Contains(
            provider.CarData(VehicleScope)!.BatteryRawFields!.ToArray(),
            "futureBatteryField: 12.5");
    }

    private static FakePolestarTransport PortalFixtureTransport()
    {
        var transport = new FakePolestarTransport((uri, _) =>
        {
            if (uri.AbsolutePath.EndsWith("/telemetry/battery", StringComparison.Ordinal))
            {
                return PolestarHttpResponse.Json(200, Text(PolestarBattery));
            }

            if (uri.AbsolutePath.EndsWith("/telemetry/odometer", StringComparison.Ordinal))
            {
                return PolestarHttpResponse.Json(200, Text(PolestarOdometer));
            }

            throw new InvalidOperationException($"No fixture route for '{uri}'.");
        });
        return transport;
    }

    private static PolestarHttpResponse PortalFixtureResponse(Uri uri)
    {
        var path = uri.AbsolutePath;
        if (path.EndsWith("/telemetry/battery", StringComparison.Ordinal))
        {
            return PolestarHttpResponse.Json(200, Text(PolestarBattery));
        }

        if (path.EndsWith("/telemetry/odometer", StringComparison.Ordinal))
        {
            return PolestarHttpResponse.Json(200, Text(PolestarOdometer));
        }

        if (path.EndsWith("/telemetry/health", StringComparison.Ordinal))
        {
            return PolestarHttpResponse.Json(200, Text(PolestarHealth));
        }

        if (path.EndsWith("/telemetry/exterior", StringComparison.Ordinal))
        {
            return PolestarHttpResponse.Json(200, Text(PolestarExterior));
        }

        if (path.EndsWith("/telemetry/availability", StringComparison.Ordinal))
        {
            return PolestarHttpResponse.Json(200, Text(PolestarAvailability));
        }

        if (path.EndsWith("/telemetry/location", StringComparison.Ordinal))
        {
            return PolestarHttpResponse.Json(200, Text(PolestarLocation));
        }

        if (path.EndsWith("/telemetry/parking-climatization", StringComparison.Ordinal))
        {
            return PolestarHttpResponse.Json(200, Text(PolestarClimate));
        }

        if (path.EndsWith("/telemetry/pre-cleaning", StringComparison.Ordinal))
        {
            return PolestarHttpResponse.Json(200, Text(PolestarCleaning));
        }

        if (path.EndsWith("/charging/target-soc", StringComparison.Ordinal))
        {
            return PolestarHttpResponse.Json(200, Text(PolestarTargetSoc));
        }

        if (path.EndsWith("/charging/amp-limit", StringComparison.Ordinal))
        {
            return PolestarHttpResponse.Json(200, Text(PolestarAmpLimit));
        }

        if (path.EndsWith("/charging/charge-locations", StringComparison.Ordinal))
        {
            return PolestarHttpResponse.Json(200, Text(PolestarChargeLocations));
        }

        if (path.EndsWith("/charging/global-charge-timer", StringComparison.Ordinal))
        {
            return PolestarHttpResponse.Json(200, Text(PolestarGlobalChargeTimer));
        }

        if (path.EndsWith("/charging/parking-climate-timer", StringComparison.Ordinal))
        {
            return PolestarHttpResponse.Json(200, Text(PolestarParkingClimateTimer));
        }

        if (path.EndsWith("/charging/charge-now", StringComparison.Ordinal))
        {
            return PolestarHttpResponse.Json(200, Text(PolestarChargeNow));
        }

        throw new InvalidOperationException($"No fixture route for '{uri}'.");
    }

    private static VolvoHttpResponse Ok(string json) => new(200, json);

    private sealed class FakeVolvoTransport : IVolvoTransport
    {
        private readonly Dictionary<string, VolvoHttpResponse> responses = new(StringComparer.Ordinal);

        public List<Call> Calls { get; } = [];

        public void Set(string path, VolvoHttpResponse response) => responses[path] = response;

        public Task<VolvoHttpResponse> SendAsync(
            string path, IReadOnlyDictionary<string, string> headers, string? body,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Calls.Add(new Call(path, new Dictionary<string, string>(headers)));
            if (!responses.TryGetValue(path, out var response))
            {
                throw new InvalidOperationException($"No fixture response registered for Volvo path '{path}'.");
            }

            return Task.FromResult(response);
        }

        public readonly record struct Call(string Path, IReadOnlyDictionary<string, string> Headers);
    }

    private sealed class FakePolestarTransport : IPolestarTransport
    {
        private readonly Func<Uri, string?, PolestarHttpResponse> respond;

        public FakePolestarTransport(Func<Uri, string?, PolestarHttpResponse> respond)
        {
            this.respond = respond ?? throw new ArgumentNullException(nameof(respond));
        }

        public List<Uri> Calls { get; } = [];

        public Task<PolestarHttpResponse> SendAsync(
            Uri uri, IReadOnlyDictionary<string, string> headers, string? body,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Calls.Add(uri);
            return Task.FromResult(respond(uri, body));
        }
    }
}
