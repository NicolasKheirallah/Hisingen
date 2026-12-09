using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Hisingen.Domain;

namespace Hisingen.App.Views.Car;

/// <summary>
/// Turns only host-supplied domain data into the ordered Info sections. Every field that is not
/// reported becomes an explicit "Not reported by this vehicle" or "Unavailable" row with a reason;
/// no number or date is invented to fill a section.
/// </summary>
public static class CarInfoBuilder
{
    public static IReadOnlyList<CarInfoSection> Build(
        VehicleSpecifications? specifications,
        FactoryBuild? build,
        CarInfoDetails? details,
        bool signedIn,
        bool featuresEnabled,
        bool capabilitySupported,
        IReadOnlySet<SpecificationCategory>? supportedCategories,
        bool vehicleSleeping,
        bool locationConsent,
        bool redact,
        DateTimeOffset now,
        FormatPolicy format,
        Func<DateTimeOffset, DateTimeOffset, string> age,
        Func<string, string, string> text)
    {
        var sections = new List<CarInfoSection>();
        var number = CultureInfo.CurrentCulture;
        string Format(string key, string fallback, params object?[] arguments) =>
            string.Format(number, text(key, fallback), arguments);

        // The provider's capability set is presented on its own card. A category that merely
        // arrived in the reading is not a capability claim, so it never gates another section.
        _ = supportedCategories;

        bool BuildOrCardReports(SpecificationCategory category) => category switch
        {
            SpecificationCategory.Identity => build is { HasIdentity: true },
            SpecificationCategory.Powertrain => build?.DriveType is not null
                || build?.EnginePowerKw is not null
                || build?.GrossWeightKg is not null
                || details?.Card("powertrain") is { Rows.Count: > 0 },
            SpecificationCategory.Exterior => !string.IsNullOrWhiteSpace(build?.ExteriorColour)
                || details?.Card("exterior") is { Rows.Count: > 0 },
            SpecificationCategory.Interior => !string.IsNullOrWhiteSpace(build?.Upholstery)
                || build?.NumberOfSeats is not null
                || details?.Card("interior") is { Rows.Count: > 0 },
            SpecificationCategory.Parking => details?.Card("parking") is { Rows.Count: > 0 },
            SpecificationCategory.Openings => details?.Card("openings") is { Rows.Count: > 0 },
            SpecificationCategory.Tyres => details?.Card("tyres") is { Rows.Count: > 0 },
            SpecificationCategory.Fluids => details?.Card("fluids") is { Rows.Count: > 0 },
            SpecificationCategory.Lighting => details?.Card("lighting") is { Rows.Count: > 0 },
            SpecificationCategory.Connectivity => details?.Card("connectivity") is { Rows.Count: > 0 },
            SpecificationCategory.Service => details?.Service is not null,
            SpecificationCategory.Warranty => details?.Warranty is not null,
            SpecificationCategory.Ota => !string.IsNullOrWhiteSpace(build?.SoftwareVersion)
                || details?.Card("software") is { Rows.Count: > 0 }
                || details?.ReleaseNotes is not null,
            _ => false
        };

        SpecificationAvailabilityVerdict Verdict(SpecificationCategory category)
        {
            var observed = specifications?.Observation(category) is not null || BuildOrCardReports(category);
            var cached = specifications?.IsCached ?? false;
            return FunctionalUxPresentation.EvaluateCarSpecification(
                category,
                featuresEnabled,
                observed,
                cached,
                signedIn,
                capabilitySupported,
                null);
        }

        CarInfoProvenance Provenance(SpecificationCategory category)
        {
            if (specifications?.TimestampDetails(category, now) is not { } stamp)
            {
                return details?.Provenance ?? CarInfoProvenance.None;
            }

            var source = specifications.SourceFor(category);
            var sourceWord = string.IsNullOrEmpty(stamp.SourceWord)
                ? source.DisplayName()
                : source.DisplayName() + " · " + stamp.SourceWord;
            return new CarInfoProvenance(stamp.ProvenanceLabel + " · " + sourceWord, stamp.ReportedAt);
        }

        CarInfoReading Reading(
            string label,
            string? value,
            SpecificationCategory category,
            string? reason = null,
            bool isPrivate = false,
            string? sourceOverride = null,
            DateTimeOffset? reportedOverride = null)
        {
            var provenance = Provenance(category);
            return new CarInfoReading(
                label, value, sourceOverride ?? provenance.Source,
                reportedOverride ?? provenance.ReportedAt, reason, isPrivate);
        }

        CarInfoSection AddCategory(
            SpecificationCategory category,
            string group,
            Func<List<CarInfoReading>> values,
            string missingReason)
        {
            var section = SpecificationCatalog.For(category);
            var verdict = Verdict(category);
            if (category == SpecificationCategory.Identity && !verdict.IsRenderable)
            {
                return new CarInfoSection(
                    section?.AnchorId ?? category.ToString().ToLowerInvariant(),
                    section?.Title ?? category.ToString(), group, []);
            }

            var rows = FunctionalUxPresentation.AdmitCarIdentityRows(
                    verdict,
                    verdict.IsRenderable ? values() : new List<CarInfoReading>(),
                    row => row.IsPrivate,
                    category == SpecificationCategory.Identity && redact)
                .ToList();
            if (rows.Count == 0)
            {
                var reason = verdict.IsRenderable
                    ? missingReason
                    : UnavailableReason(verdict.Code, text);
                rows.Add(Reading(section?.Title ?? category.ToString(), null, category, reason));
            }

            var added = new CarInfoSection(section?.AnchorId ?? category.ToString().ToLowerInvariant(),
                section?.Title ?? category.ToString(), group, rows);
            sections.Add(added);
            return added;
        }

        // Rows the host supplies for a category beyond what the factory build record carries.
        void AddCardRows(List<CarInfoReading> rows, string id)
        {
            if (details?.Card(id) is not { } card)
            {
                return;
            }

            rows.AddRange(card.Rows.Select(row => new CarInfoReading(row.Label, row.Value,
                row.Source ?? card.Provenance.Source, row.ReportedAt ?? card.Provenance.ReportedAt,
                row.Reason, row.IsPrivate, key: row.Key)));
        }

        void AddCard(string id, string anchor, string title, string group, string missingReason)
        {
            var card = details?.Card(id);
            var state = string.Equals(id, "activity", StringComparison.Ordinal) && details is not null
                ? details.ActivityState
                : card?.State ?? CarInfoState.NotSupplied;
            if (card is not null && state == CarInfoState.Ready && card.Rows.Count > 0)
            {
                var rows = card.Rows
                    .Where(row => !redact || !row.IsPrivate)
                    .Select(row => new CarInfoReading(row.Label, row.Value,
                        row.Source ?? card.Provenance.Source,
                        row.ReportedAt ?? card.Provenance.ReportedAt,
                        row.Reason, row.IsPrivate, key: row.Key))
                    .ToArray();
                sections.Add(new CarInfoSection(anchor, card.Title, card.Group,
                    rows.Length > 0 ? rows : new CarInfoReading[]
                    {
                        new(title, null, reason: missingReason, valueMissingMeansNotReported: false)
                    }));
                return;
            }

            var stateReason = state switch
            {
                CarInfoState.Loading => CarPage.Text(
                    "Car.Info.State.Loading",
                    "Loading — the provider has not finished reading this section"),
                CarInfoState.Unreadable => card?.Reason ?? CarPage.Text(
                    "Car.Info.State.Unreadable", "This section could not be read"),
                CarInfoState.Empty => CarPage.Text(
                    "Car.Info.State.Empty", "No entries reported for this vehicle"),
                _ => card?.Reason ?? missingReason
            };
            sections.Add(new CarInfoSection(anchor, title, group,
                new CarInfoReading[]
                {
                    new(title, null, reason: stateReason, valueMissingMeansNotReported: false)
                }));
        }

        // Specifications ---------------------------------------------------------------
        AddCategory(SpecificationCategory.Identity, "Specifications", () =>
        {
            var rows = new List<CarInfoReading>();
            if (build is not null)
            {
                void Add(string label, string? value, bool isPrivate = false) =>
                    rows.Add(Reading(label, value, SpecificationCategory.Identity, isPrivate: isPrivate));

                Add(text("CarSpecRegistration", "Registration number"), build.RegistrationNumber, true);
                Add(text("CarSpecInternalId", "Internal identifier"), build.InternalVehicleIdentifier, true);
                Add(text("CarSpecFactoryCode", "Factory specification"), build.FactorySpecificationCode);
                Add(text("CarSpecBuildWeek", "Build week"), build.BuildWeekLabel);
                Add(text("CarSpecBuildDate", "Build date"), build.BuildDate?.ToString("d", number));
                Add(text("CarSpecMarket", "Market"), build.Market);
                if (vehicleSleeping)
                {
                    rows.Add(Reading(text("Car.Provenance.Sleeping", "Vehicle asleep"),
                        null, SpecificationCategory.Identity,
                        text("Car.Provenance.Sleeping", "Vehicle asleep — showing last known readings")));
                }
            }

            return rows;
        }, text("Car.Info.IdentityMissing",
            "The factory build record did not report identity fields for this category."));

        var identityVerdict = Verdict(SpecificationCategory.Identity);
        var factoryCandidates = new List<CarInfoReading>();
        if (identityVerdict.IsRenderable && build is not null)
        {
            factoryCandidates.Add(Reading(text("Car.Info.FactoryModel", "Model"),
                string.IsNullOrWhiteSpace(build.ModelYear) ? build.ModelName : $"{build.ModelName} {build.ModelYear}",
                SpecificationCategory.Identity));
            factoryCandidates.Add(Reading(text("Car.Info.Vin", "VIN"), build.Vin, SpecificationCategory.Identity, isPrivate: true));
            factoryCandidates.Add(Reading(text("CarSpecRegistration", "Registration number"),
                build.RegistrationNumber, SpecificationCategory.Identity, isPrivate: true));
            factoryCandidates.Add(Reading(text("CarSpecInternalId", "Internal identifier"),
                build.InternalVehicleIdentifier, SpecificationCategory.Identity, isPrivate: true));
            factoryCandidates.Add(Reading(text("CarSpecFactoryCode", "Factory specification"),
                build.FactorySpecificationCode, SpecificationCategory.Identity));
            factoryCandidates.Add(Reading(text("CarSpecBuildWeek", "Build week"),
                build.BuildWeekLabel, SpecificationCategory.Identity));
            factoryCandidates.Add(Reading(text("CarSpecBuildDate", "Build date"),
                build.BuildDate?.ToString("d", number), SpecificationCategory.Identity));
            factoryCandidates.Add(Reading(text("CarSpecMarket", "Market"),
                build.Market, SpecificationCategory.Identity));
            factoryCandidates.Add(Reading(text("CarSpecColour", "Exterior colour"),
                build.ExteriorColour, SpecificationCategory.Identity));
            factoryCandidates.Add(Reading(text("CarSpecUpholstery", "Upholstery"),
                build.Upholstery, SpecificationCategory.Identity));
            factoryCandidates.Add(Reading(text("Car.Info.Version", "Version"),
                build.SoftwareVersion, SpecificationCategory.Identity));
            if (build.AgeDaysAt(now) is { } days)
            {
                factoryCandidates.Add(Reading(text("Car.Info.AgeDays", "Age since build"),
                    Format("Car.Info.AgeDaysValue", "{0:N0} d", days), SpecificationCategory.Identity,
                    sourceOverride: build.BuildDate.HasValue
                        ? text("Car.Info.BuildDateSource", "Derived from the reported build date")
                        : null));
            }
        }

        var factoryRows = FunctionalUxPresentation.AdmitCarIdentityRows(
            identityVerdict,
            factoryCandidates,
            row => row.IsPrivate,
            redact);
        if (identityVerdict.IsRenderable)
        {
            sections.Add(new CarInfoSection(
                FunctionalUxSectionIds.FactoryPassport,
                text("Car.Info.FactoryPassport", "Factory Passport"), "Specifications",
                factoryRows.Count > 0 ? factoryRows :
                new CarInfoReading[]
                {
                    new(text("Car.Info.FactoryPassport", "Factory Passport"), null,
                        reason: text("Car.Info.FactoryPassportMissing", "No factory build record was supplied"), valueMissingMeansNotReported: false)
                }));
        }

        AddCard("awards", "award-passport",
            text("Car.Info.AwardPassport", "Award Passport"), "Specifications",
            text("Car.Info.AwardMissing", "No award or recognition record was supplied by the provider."));

        AddCategory(SpecificationCategory.Powertrain, "Specifications", () =>
        {
            var rows = new List<CarInfoReading>();
            if (build is not null)
            {
                void Add(string label, string? value) =>
                    rows.Add(Reading(label, value, SpecificationCategory.Powertrain));

                Add(text("CarSpecDriveType", "Drive type"), build.DriveType);
                Add(text("CarSpecEnginePower", "Engine power"),
                    build.EnginePowerKw is { } power ? power.ToString("0.#", number) + " kW" : null);
                Add(text("CarSpecGearbox", "Gearbox"), build.Gearbox);
                Add(text("CarSpecGrossWeight", "Gross weight"),
                    build.GrossWeightKg is { } weight ? weight.ToString("N0", number) + " kg" : null);
                Add(text("Car.Info.CapacityReference", "Capacity reference"),
                    details?.HealthState?.ReportedBatteryCapacityKwh is { } capacity
                        ? string.Format(number, "{0:0.#} kWh", capacity)
                        : null);
                Add(text("Car.Info.WltpReference", "WLTP note"),
                    details?.HealthState?.ReferenceElectricWltpRangeKm is { } wltp
                        ? Format("Car.Info.WltpReferenceValue", "{0} electric WLTP reference",
                            format.FormatDistance(wltp, decimals: 0))
                        : null);
            }

            AddCardRows(rows, "powertrain");
            return rows;
        }, text("Car.Info.PowertrainMissing",
            "The factory build did not report powertrain fields for this category."));

        AddCategory(SpecificationCategory.Exterior, "Specifications", () =>
        {
            var rows = new List<CarInfoReading>();
            if (build is not null && !string.IsNullOrWhiteSpace(build.ExteriorColour))
            {
                rows.Add(Reading(text("CarSpecColour", "Exterior colour"),
                    build.ExteriorColour, SpecificationCategory.Exterior));
            }

            AddCardRows(rows, "exterior");
            return rows;
        }, text("Car.Info.ExteriorMissing", "No exterior colour or styling was reported."));

        AddCategory(SpecificationCategory.Interior, "Specifications", () =>
        {
            var rows = new List<CarInfoReading>();
            if (build is not null)
            {
                void Add(string label, string? value) =>
                    rows.Add(Reading(label, value, SpecificationCategory.Interior));

                Add(text("CarSpecUpholstery", "Upholstery"), build.Upholstery);
                Add(text("CarSpecSeats", "Seats"), build.NumberOfSeats?.ToString(number));
            }

            AddCardRows(rows, "interior");
            return rows;
        }, text("Car.Info.InteriorMissing", "No upholstery, seat count or thermal matrix was reported."));

        var tripRows = new List<CarInfoReading>();
        if (details?.Warranty?.OdometerKm is { } odometer)
        {
            tripRows.Add(new CarInfoReading(text("Car.Info.Odometer", "Odometer"),
                format.FormatDistance(odometer, decimals: 0),
                details.Provenance.Source, details.Provenance.ReportedAt));
        }

        var tripCard = details?.Card("trip-computer");
        if (tripCard is not null)
        {
            tripRows.AddRange(tripCard.Rows.Select(row => new CarInfoReading(row.Label, row.Value,
                row.Source ?? tripCard.Provenance.Source, row.ReportedAt ?? tripCard.Provenance.ReportedAt,
                row.Reason, row.IsPrivate)));
        }

        sections.Add(new CarInfoSection("trip-computer",
            text("Car.Info.TripComputer", "Trip Computer & Odometer"), "Specifications",
            tripRows.Count > 0 ? tripRows :
            new CarInfoReading[]
            {
                new(text("Car.Info.TripComputer", "Trip Computer & Odometer"), null,
                    reason: text("Car.Info.TripMissing",
                        "No odometer, regen or precise-distance reading was supplied"))
            }));

        AddCategory(SpecificationCategory.Fluids, "Specifications", () =>
            details?.Card("fluids")?.Rows.Select(row => new CarInfoReading(row.Label, row.Value,
                row.Source ?? details.Card("fluids")!.Provenance.Source,
                row.ReportedAt ?? details.Card("fluids")!.Provenance.ReportedAt,
                row.Reason, row.IsPrivate)).ToList() ?? new List<CarInfoReading>(),
            text("Car.Info.FluidsMissing", "No fuel, coolant, brake or washer-fluid reading was supplied."));

        AddCategory(SpecificationCategory.Lighting, "Specifications", () =>
            details?.Card("lighting")?.Rows.Select(row => new CarInfoReading(row.Label, row.Value,
                row.Source ?? details.Card("lighting")!.Provenance.Source,
                row.ReportedAt ?? details.Card("lighting")!.Provenance.ReportedAt,
                row.Reason, row.IsPrivate)).ToList() ?? new List<CarInfoReading>(),
            text("Car.Info.LightingMissing", "No lighting diagnosis was supplied by the provider."));

        // Access -----------------------------------------------------------------------
        var tyreSection = AddCategory(SpecificationCategory.Tyres, "Access", () =>
            details?.Card("tyres")?.Rows.Select(row => new CarInfoReading(row.Label, row.Value,
                row.Source ?? details.Card("tyres")!.Provenance.Source,
                row.ReportedAt ?? details.Card("tyres")!.Provenance.ReportedAt,
                row.Reason, row.IsPrivate, key: row.Key)).ToList() ?? new List<CarInfoReading>(),
            text("Car.Info.TyresMissing", "No tyre pressure or wear reading was supplied."));
        if (tyreSection.Rows.Any(row => row.HasValue))
        {
            tyreSection.SummaryText = TyreSummary(tyreSection.Rows);
        }

        AddCategory(SpecificationCategory.Parking, "Access", () =>
        {
            var card = details?.Card("parking");
            var rows = card?.Rows.Select(row => new CarInfoReading(row.Label, row.Value,
                row.Source ?? card.Provenance.Source, row.ReportedAt ?? card.Provenance.ReportedAt,
                row.Reason, row.IsPrivate, key: row.Key)).ToList() ?? new List<CarInfoReading>();
            if (rows.Count == 0)
            {
                rows.Add(new CarInfoReading(text("Car.Info.Parked", "Parked"), null,
                    reason: CarPage.Text(
                        "Car.Info.ParkingMissing",
                        "The provider did not report a parking location"),
                    valueMissingMeansNotReported: false));
            }

            return rows;
        }, text("Car.Info.ParkingMissing", "The provider did not report a parking location."));

        // Doors and openings keep their own section: an all-clear summary, one row per reported
        // panel, and the wire key each row needs for the side-profile drawing.
        var openingsSection = AddCategory(SpecificationCategory.Openings, "Access", () =>
        {
            var card = details?.Card("openings");
            return card?.Rows.Select(row => new CarInfoReading(row.Label, row.Value,
                row.Source ?? card.Provenance.Source, row.ReportedAt ?? card.Provenance.ReportedAt,
                row.Reason, row.IsPrivate, key: row.Key)).ToList() ?? new List<CarInfoReading>();
        }, text("Car.Info.OpeningsMissing", "The provider did not report door, window or tailgate state."));
        if (openingsSection.Rows.Any(row => row.HasValue))
        {
            openingsSection.SummaryText = OpeningsSummary(openingsSection.Rows);
        }

        if (details?.Card("climate") is not null)
        {
            AddCard("climate", "climate",
                text("Car.Info.CabinClimate", "Cabin Climate"), "Specifications",
                text("Car.Info.ClimateMissing", "The provider did not report cabin climate state."));
        }

        if (details?.Card("weather") is not null)
        {
            AddCard("weather", "weather",
                text("Car.Info.AmbientConditions", "Ambient Conditions"), "Access",
                text("Car.Info.WeatherMissing", "The provider did not report ambient conditions for the vehicle."));
        }

        if (details?.Card("brakes") is not null)
        {
            AddCard("brakes", "brakes",
                text("Car.Info.BrakePads", "Brake Pads"), "Specifications",
                text("Car.Info.BrakesMissing", "The provider did not report brake-pad wear."));
        }

        AddCard("saved-charge-locations", "saved-charge-locations",
            text("Car.Info.SavedLocations", "Saved Charge Locations"), "Access",
            text("Car.Info.SavedLocationsMissing", "No saved charge locations were supplied by the provider."));

        AddCategory(SpecificationCategory.Connectivity, "Access", () =>
            details?.Card("connectivity")?.Rows.Select(row => new CarInfoReading(row.Label, row.Value,
                row.Source ?? details.Card("connectivity")!.Provenance.Source,
                row.ReportedAt ?? details.Card("connectivity")!.Provenance.ReportedAt,
                row.Reason, row.IsPrivate)).ToList() ?? new List<CarInfoReading>(),
            text("Car.Info.ConnectivityMissing",
                "No signal, wake reason or connectivity history was supplied."));

        AddCard("air-quality", "air-quality",
            text("Car.Info.AirQuality", "CleanZone Air Quality"), "Access",
            text("Car.Info.AirQualityMissing", "No AQI, particulate or HEPA-life reading was supplied."));

        // Service ----------------------------------------------------------------------
        AddCategory(SpecificationCategory.Service, "Service", () =>
        {
            var rows = new List<CarInfoReading>();
            var service = details?.Service;
            var provenance = details?.Provenance ?? CarInfoProvenance.None;
            void Add(string label, string? value, string? reason = null, string? sourceNote = null) =>
                rows.Add(new CarInfoReading(label, value, sourceNote ?? provenance.Source,
                    provenance.ReportedAt, reason));

            // The three figures the page leads with, then the rest of what the car reported.
            Add(text("Car.Info.NextService", "Next service"),
                service?.DistanceToServiceKm is { } km
                    ? Format("Car.Info.ServiceIn", "in {0}", format.FormatDistance(km, decimals: 0))
                    : null,
                text("Car.Info.ServiceDistanceMissing", "The vehicle did not report a distance to service"));
            Add(text("Car.Info.OrBy", "Or by"),
                service?.DueDateFromDays(now)?.ToString("d", number),
                text("Car.Info.ServiceDateMissing", "The vehicle did not report a day countdown"));
            var washer = details?.Card("fluids")?.Rows
                .FirstOrDefault(row => row.Label.Equals(
                    text("Car.Info.WasherFluid", "Washer fluid"), StringComparison.CurrentCultureIgnoreCase)
                    || row.Label.Contains("washer", StringComparison.OrdinalIgnoreCase));
            Add(text("Car.Info.WasherFluid", "Washer fluid"), washer?.Value,
                washer?.Reason ?? text("Car.Info.WasherMissing", "The car did not report washer fluid"),
                washer?.Source);

            if (service is not null)
            {
                Add(text("Car.Info.DaysToService", "Days to service"),
                    service.DaysToService is { } days ? days.ToString(number) : null);
                Add(text("Car.Info.EngineHoursToService", "Engine hours to service"),
                    service.EngineHoursToService?.ToString(number));
                Add(text("Car.Info.Workshop", "Preferred workshop"), service.PreferredWorkshopName);
                Add(text("Car.Info.ServiceTrigger", "Service trigger"), service.Trigger);
            }

            if (service is not null && details is not null)
            {
                var forecast = service.Forecast(
                    details.ServiceSamples ?? Array.Empty<ServiceOdometerSample>(), now);
                Add(text("Car.Info.ServiceForecast", "Service forecast"),
                    forecast is { } estimate ? estimate.DueDate.ToString("d", number) : null,
                    forecast is null
                        ? text("Car.Info.ServiceForecastMissing",
                            "A forecast needs a positive distance remaining and at least two odometer samples seven days apart")
                        : null);
                if (forecast is { } found)
                {
                    Add(text("Car.Info.ForecastBasis", "Forecast basis"),
                        Format("Car.Info.ForecastBasisValue", "{0} per day over the last 30 days",
                            format.FormatDistance(found.KilometresPerDay, decimals: 1)),
                        sourceNote: text("Car.Info.ForecastBasisSource",
                            "Derived from reported odometer samples"));
                }
            }

            return rows;
        }, text("Car.Info.ServiceMissing", "No service countdown or workshop was reported."));

        AddCategory(SpecificationCategory.Warranty, "Service", () =>
        {
            var rows = new List<CarInfoReading>();
            if (details?.Warranty is { } warranty)
            {
                void Add(string label, string? value, string? reason = null, string? sourceNote = null) =>
                    rows.Add(new CarInfoReading(label, value, sourceNote ?? details.Provenance.Source,
                        details.Provenance.ReportedAt, reason));

                void Coverage(string label, WarrantyCoverage coverage, DateTimeOffset? until)
                {
                    // A missing end date is unknown cover, not an expired or covered claim. The row
                    // simply stays out; the in-service date and plan are the records that exist.
                    if (coverage == WarrantyCoverage.Unknown || until is not { } date)
                    {
                        return;
                    }

                    Add(label, coverage == WarrantyCoverage.Covered
                        ? Format("Car.Info.WarrantyCoveredUntil", "Covered until {0:d}", date)
                        : Format("Car.Info.WarrantyExpiredOn", "Expired on {0:d}", date));
                }

                if (!string.IsNullOrWhiteSpace(warranty.PlanName))
                {
                    Add(text("Car.Info.WarrantyPlan", "Plan"), warranty.PlanName);
                }

                if (!string.IsNullOrWhiteSpace(warranty.Status))
                {
                    Add(text("Car.Info.WarrantyStatus", "Status"), warranty.Status);
                }

                if (warranty.InServiceDate is { } inService)
                {
                    Add(text("Car.Info.InServiceDate", "In-service date"),
                        inService.ToLocalTime().ToString("d", number),
                        sourceNote: text("Car.Info.InServiceSource",
                            "Entered by the reader; the vehicle API does not report this date"));
                }

                Coverage(text("Car.Info.FactoryCover", "Factory cover"), warranty.FactoryCoverage(now), warranty.FactoryValidUntil);
                Coverage(text("Car.Info.BatteryCover", "Battery cover"), warranty.BatteryCoverage(now), warranty.BatteryValidUntil);
                Coverage(text("Car.Info.RoadsideCover", "Roadside cover"), warranty.RoadsideCoverage(now), warranty.RoadsideValidUntil);
                Coverage(text("Car.Info.CorrosionCover", "Corrosion cover"), warranty.CorrosionCoverage(now), warranty.CorrosionValidUntil);
                Coverage(text("Car.Info.DigitalServicesCover", "Digital services"), warranty.DigitalServicesCoverage(now), warranty.DigitalServicesValidUntil);
                if (warranty.BatteryLimitKm is { } limit)
                {
                    Add(text("Car.Info.BatteryLimit", "Battery distance limit"),
                        format.FormatDistance(limit, decimals: 0));
                }

                if (warranty.BatteryKilometresRemaining is { } remaining)
                {
                    Add(text("Car.Info.BatteryRemaining", "Battery cover remaining"),
                        format.FormatDistance(remaining, decimals: 0));
                }
                else if (warranty.BatteryLimitKm is not null)
                {
                    Add(text("Car.Info.BatteryRemaining", "Battery cover remaining"), null,
                        text("Car.Info.WarrantyRemainingMissing",
                            "Both the distance limit and an odometer reading are needed"));
                }

                if (warranty.IncludedMaintenance is { } included)
                {
                    Add(text("Car.Info.Maintenance", "Maintenance included"),
                        included
                            ? text("Car.Info.WarrantyIncluded", "Included")
                            : text("Car.Info.WarrantyNotIncluded", "Not included"));
                }

                if (!string.IsNullOrWhiteSpace(warranty.AssistanceContact))
                {
                    Add(text("Car.Info.Assistance", "Assistance contact"), warranty.AssistanceContact);
                }
            }

            return rows;
        }, text("Car.Info.WarrantyMissing", "No warranty or protection record was reported."));

        AddCategory(SpecificationCategory.Ota, "Service", () =>
        {
            var rows = new List<CarInfoReading>();
            rows.Add(Reading(text("Car.Info.Version", "Version"),
                build is not null && !string.IsNullOrWhiteSpace(build.SoftwareVersion) ? build.SoftwareVersion : null,
                SpecificationCategory.Ota,
                text("Car.Info.SoftwareVersionMissing", "The factory build did not report a software version")));

            var card = details?.Card("software");
            if (card is not null)
            {
                rows.AddRange(card.Rows.Select(row => new CarInfoReading(row.Label, row.Value,
                    row.Source ?? card.Provenance.Source, row.ReportedAt ?? card.Provenance.ReportedAt,
                    row.Reason, row.IsPrivate)));
            }
            else
            {
                rows.Add(new CarInfoReading(text("Car.Info.Update", "Update"), null,
                    reason: text("Car.Info.UpdateMissing", "The provider did not report an update state"),
                    valueMissingMeansNotReported: false));
                rows.Add(new CarInfoReading(text("Car.Info.LastChecked", "Last checked"), null,
                    reason: text("Car.Info.LastCheckedMissing",
                        "The provider did not report when software was last checked"),
                    valueMissingMeansNotReported: false));
            }

            rows.Add(new CarInfoReading(text("Car.Info.ReleaseNotes", "Release notes"),
                details?.ReleaseNotes, details?.Provenance.Source,
                details?.Provenance.ReportedAt,
                details?.ReleaseNotes is null
                    ? text("Car.Info.ReleaseNotesMissing", "Release notes are not available for this build")
                    : null));
            return rows;
        }, text("Car.Info.SoftwareMissing", "No software build or update state was reported."));

        AddCard("activity", "activity-history",
            text("Car.Info.Activity", "Activity History"), "Service",
            text("Car.Info.ActivityMissing", "No activity history was supplied by the host"));

        // Battery ----------------------------------------------------------------------
        var batteryRows = new List<CarInfoReading>();
        if (details?.BatteryHealth is { } health)
        {
            var source = details.Provenance.Source;
            var reported = details.Provenance.ReportedAt ?? health.RecordedAt;
            void Add(string label, string? value, string? reason = null, string? sourceNote = null) =>
                batteryRows.Add(new CarInfoReading(label, value, sourceNote ?? source, reported, reason));

            Add(text("Car.Info.StateOfHealth", "State of health"),
                health.StateOfHealthPercent.ToString("0.#", number) + " %");
            Add(text("Car.Info.Degradation", "Degradation"),
                health.DegradationPercent.ToString("0.#", number) + " %");
            Add(text("Car.Info.UsableCapacity", "Estimated usable capacity"),
                Format("Car.Info.UsableCapacityValue", "{0} kWh of {1} kWh reference",
                    health.EstimatedUsableCapacityKwh.ToString("0.#", number),
                    health.ReferenceUsableCapacityKwh.ToString("0.#", number)));
            Add(text("Car.Info.RawStateOfHealth", "Raw estimate"),
                health.RawStateOfHealthPercent.ToString("0.#", number) + " %",
                sourceNote: text("Car.Info.BatteryHealthSource",
                    "Diagnostic figure behind the capped display value"));
            Add(text("Car.Info.Method", "Method"), health.Method);
            Add(text("Car.Info.Methodology", "Methodology"),
                text("Car.Info.MethodologySummary", BatteryHealthEstimate.MethodologySummary),
                sourceNote: text("Car.Info.BatteryMethodSource",
                    "Estimate definition, not a vehicle reading"));
            Add(text("Car.Info.FullChargeRange", "Full-charge range"),
                health.FullChargeRangeKm is { } range ? format.FormatDistance(range, decimals: 0) : null);
            Add(text("Car.Info.Remembered", "Remembered estimate"),
                health.IsRemembered
                    ? text("Car.Info.BatteryRememberedStored", "Stored from an earlier full charge")
                    : text("Car.Info.BatteryRememberedComputed", "Computed from the current reading"));

            if (details.BatteryHistory is { Count: > 0 })
            {
                foreach (var milestone in details.BatteryHistory.Take(3))
                {
                    Add(milestone.Timestamp.ToString("d", number),
                        milestone.StateOfHealthPct.ToString("0.#", number) + " %",
                        sourceNote: milestone.MeasurementSource
                            ?? text("Car.Info.BatteryMilestoneSource", "Stored health milestone"));
                }
            }
        }
        else if (details?.HealthState is { } state)
        {
            batteryRows.Add(new CarInfoReading(text("Car.Info.StateOfHealth", "State of health"), null,
                details.Provenance.Source, details.Provenance.ReportedAt,
                text("Car.Info.BatteryHealthMissing",
                    "A full-charge range or a high-confidence charging session with a pack reference is required")));
            batteryRows.Add(new CarInfoReading(text("Car.Info.ReportedCapacity", "Reported capacity"),
                state.ReportedBatteryCapacityKwh is { } reportedCapacity
                    ? reportedCapacity.ToString("0.#", number) + " kWh"
                    : null,
                details.Provenance.Source, details.Provenance.ReportedAt,
                state.ReportedBatteryCapacityKwh is null
                    ? text("Car.Info.BatteryCapacityMissing", "The car did not report a usable capacity")
                    : null));
        }

        sections.Add(new CarInfoSection("battery-health",
            text("Car.Info.BatteryHealth", "Battery Health"), "Battery",
            batteryRows.Count > 0 ? batteryRows :
            new CarInfoReading[]
            {
                new(text("Car.Info.BatteryHealth", "Battery Health"), null,
                    reason: text("Car.Info.BatteryHealthUnavailable",
                        "No battery-health estimate was supplied by the provider"),
                    valueMissingMeansNotReported: false)
            }));

        AddCard("battery-diagnostics", "battery-diagnostics",
            text("Car.Info.BatteryDiagnostics", "Battery Diagnostics"), "Battery",
            text("Car.Info.BatteryDiagnosticsMissing",
                "No cell voltages, temperatures or battery-management fields were supplied."));

        // Capabilities and freshness ---------------------------------------------------
        var capabilityRows = new List<CarInfoReading>();
        if (details?.AdvertisedCapabilities is { Count: > 0 } advertised)
        {
            foreach (var capability in Enum.GetValues<VehicleCapability>())
            {
                if (!advertised.TryGetValue(capability, out var supported))
                {
                    continue;
                }

                capabilityRows.Add(new CarInfoReading(
                    CapabilityTitle(capability, text),
                    supported
                        ? text("Car.Info.CapabilitySupported", "Reported supported")
                        : text("Car.Info.CapabilityNotReported", "Not reported"),
                    text("Car.Info.CapabilitySource", "Provider capability report"),
                    details.Provenance.ReportedAt,
                    supported ? null : text(
                        "Car.Info.CapabilityReason",
                        "The provider did not advertise this capability")));
            }
        }
        else
        {
            capabilityRows.Add(new CarInfoReading(
                text("Car.Info.Capabilities", "Vehicle Capabilities"), null,
                details?.Provenance.Source, details?.Provenance.ReportedAt,
                text(
                    "Car.Info.CapabilityFlagsMissing",
                    "The provider did not advertise capability flags for this vehicle"),
                valueMissingMeansNotReported: false));
        }

        // Provider access and scope is the second half of this one inspector, not a second section.
        var scopeCard = details?.Card("provider-scope");
        var scopeState = scopeCard?.State ?? CarInfoState.NotSupplied;
        if (scopeState == CarInfoState.Ready && scopeCard is { Rows.Count: > 0 })
        {
            foreach (var row in scopeCard.Rows)
            {
                capabilityRows.Add(new CarInfoReading(row.Label, row.Value,
                    row.Source ?? scopeCard.Provenance.Source,
                    row.ReportedAt ?? scopeCard.Provenance.ReportedAt, row.Reason, row.IsPrivate,
                    key: row.Key));
            }
        }
        else
        {
            capabilityRows.Add(new CarInfoReading(
                text("Car.Info.ProviderScope", "Provider Access & Scope"), null,
                scopeCard?.Provenance.Source, scopeCard?.Provenance.ReportedAt,
                scopeState switch
                {
                    CarInfoState.Loading => CarPage.Text(
                        "Car.Info.Scope.Loading",
                        "Loading — provider scope has not been read yet"),
                    CarInfoState.Unreadable => scopeCard?.Reason ?? CarPage.Text(
                        "Car.Info.Scope.Unreadable", "Provider scope could not be read"),
                    CarInfoState.Empty => CarPage.Text(
                        "Car.Info.Scope.Empty", "No provider scope reported for this vehicle"),
                    _ => CarPage.Text(
                        "Car.Info.Scope.Missing",
                        "No provider scope or authorization record was supplied")
                },
                valueMissingMeansNotReported: false));
        }

        sections.Add(new CarInfoSection("capabilities",
            text("Car.Info.Capabilities", "Vehicle Capabilities"), "Access", capabilityRows));

        var freshnessRows = new List<CarInfoReading>();
        if (specifications is not null)
        {
            foreach (var category in specifications.Observations.Keys
                         .Where(candidate => candidate != SpecificationCategory.TimestampDetails && candidate.IsKnown())
                         .OrderBy(candidate => candidate.DisplayIndex()))
            {
                // SpecificationSection is a record struct, so a null catalog answer stays a
                // Nullable<T>; the property pattern unwraps it to the value itself.
                if (!Verdict(category).IsRenderable
                    || SpecificationCatalog.For(category) is not { } section
                    || specifications.TimestampDetails(category, now) is not { } stamp)
                {
                    continue;
                }

                var source = specifications.SourceFor(category);
                freshnessRows.Add(new CarInfoReading(
                    section.Title,
                    age(stamp.ReportedAt, now),
                    stamp.ProvenanceLabel + " · " + source.DisplayName(),
                    stamp.ReportedAt,
                    stamp.IngestLagMinutes is { } lag
                        ? Format("Car.Info.IngestLag", "Portal ingest lag {0} min", lag)
                        : null));
            }

            if (specifications.DataWarnings is { Count: > 0 })
            {
                foreach (var warning in specifications.DataWarnings)
                {
                    freshnessRows.Add(new CarInfoReading(
                        text("Car.Info.DataWarning", "Data warning"), warning,
                        text("Car.Info.DataWarningSource", "Provider data warning"), specifications.FetchedAt,
                        CarPage.Text(
                            "Car.Info.DataWarningReason",
                            "Reported by the provider as a data-quality warning"),
                        isPrivate: true));
                }
            }
        }

        sections.Add(new CarInfoSection("timestamp-details",
            text("Car.Info.ReadingFreshness", "Reading Freshness"), "Service",
            freshnessRows.Count > 0 ? freshnessRows :
            new CarInfoReading[]
            {
                new(text("Car.Info.ReadingFreshness", "Reading Freshness"), null,
                    reason: text("Car.Info.TimestampsMissing",
                        "The provider did not report any timestamps"))
            }));

        return sections;
    }

    /// <summary>The localized sentence for a category the gate withheld.</summary>
    private static string UnavailableReason(
        SpecificationAvailabilityCode code, Func<string, string, string> text) => code switch
        {
            SpecificationAvailabilityCode.NotSignedIn =>
                text("Car.Info.NotSignedInReason", "Sign in to read this category"),
            SpecificationAvailabilityCode.SwitchedOff =>
                text("Car.Info.SwitchedOffReason", "This category is switched off"),
            SpecificationAvailabilityCode.NotSupported =>
                text("Car.Info.NotSupportedReason", "This vehicle does not support this category"),
            _ => text("Car.Info.NotReportedReason", "The provider did not report this category")
        };

    /// <summary>
    /// A pressure state, not an all-clear guess: warning-level-only tyres read "No warnings
    /// reported" rather than "Everything looks good".
    /// </summary>
    private static string TyreSummary(IReadOnlyList<CarInfoReading> rows)
    {
        var values = rows.Where(row => row.HasValue).Select(row => row.Value!).ToArray();
        if (values.Length == 0)
        {
            return string.Empty;
        }

        if (values.Any(value => value.Contains("low", StringComparison.OrdinalIgnoreCase)
                || value.Contains("fault", StringComparison.OrdinalIgnoreCase)
                || value.Contains("high", StringComparison.OrdinalIgnoreCase)))
        {
            return CarPage.Text("Car.Info.TyreWarning", "Pressure warning");
        }

        var measurements = values.Any(value => value.Any(char.IsDigit));
        return measurements
            ? CarPage.Text("Car.Info.TyreGood", "Everything looks good")
            : CarPage.Text("Car.Info.TyreNoWarnings", "No warnings reported");
    }

    /// <summary>One summary sentence for the doors card: open count first, then lock state.</summary>
    private static string OpeningsSummary(IReadOnlyList<CarInfoReading> rows)
    {
        var reported = rows.Where(row => row.Key is not null && row.HasValue).ToArray();
        if (reported.Length == 0)
        {
            return string.Empty;
        }

        var open = reported.Count(row => row.Value!.StartsWith("Open", StringComparison.OrdinalIgnoreCase)
            || row.Value!.StartsWith("Ajar", StringComparison.OrdinalIgnoreCase));
        if (open > 0)
        {
            return string.Format(CultureInfo.CurrentCulture,
                CarPage.Text("Car.Info.OpeningsOpen", "{0} open"), open);
        }

        var locked = reported
            .Where(row => row.Key!.EndsWith("Door", StringComparison.Ordinal)
                || string.Equals(row.Key, "tailgate", StringComparison.Ordinal))
            .Select(row => row.Value!)
            .ToArray();
        if (locked.Any(value => value.Contains("Unlocked", StringComparison.OrdinalIgnoreCase)))
        {
            return CarPage.Text("Car.Info.OpeningsClosedUnlocked", "All closed · Unlocked");
        }

        return locked.Any(value => value.Contains("Locked", StringComparison.OrdinalIgnoreCase))
            ? CarPage.Text("Car.Info.OpeningsClosedLocked", "All closed & locked")
            : CarPage.Text("Car.Info.OpeningsClosed", "All closed");
    }

    /// <summary>"ChargingCurrentLimit" reads as "Charging current limit"; the wire key stays diagnostic-only.</summary>
    private static string CapabilityTitle(VehicleCapability capability, Func<string, string, string> text)
    {
        var name = capability.ToString();
        var builder = new System.Text.StringBuilder(name.Length + 4);
        for (var index = 0; index < name.Length; index++)
        {
            if (index > 0 && char.IsUpper(name[index]))
            {
                builder.Append(' ');
            }

            builder.Append(index == 0 ? name[index] : char.ToLowerInvariant(name[index]));
        }

        return text("Settings.Capability.Row." + capability.StableId(), builder.ToString());
    }
}
