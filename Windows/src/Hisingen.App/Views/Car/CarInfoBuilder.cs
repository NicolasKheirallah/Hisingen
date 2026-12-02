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
        Func<DateTimeOffset, DateTimeOffset, string> age,
        Func<string, string, string> text)
    {
        var sections = new List<CarInfoSection>();
        var number = CultureInfo.CurrentCulture;

        bool Supported(SpecificationCategory category) =>
            FunctionalUxPresentation.IsCarSpecificationSupported(
                category, capabilitySupported, supportedCategories);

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
                supportedCategories);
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

        void AddCategory(
            SpecificationCategory category,
            string group,
            Func<List<CarInfoReading>> values,
            string missingReason)
        {
            var section = SpecificationCatalog.For(category);
            var verdict = Verdict(category);
            if (category == SpecificationCategory.Identity && !verdict.IsRenderable)
            {
                return;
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
                    : text("Car.Info.Unavailable." + verdict.CodeText,
                        "The provider did not report this category. Status: ")
                        + verdict.CodeText;
                rows.Add(Reading(section?.Title ?? category.ToString(), null, category, reason));
            }

            sections.Add(new CarInfoSection(section?.AnchorId ?? category.ToString().ToLowerInvariant(),
                section?.Title ?? category.ToString(), group, rows));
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
                row.Reason, row.IsPrivate)));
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
                        row.Reason, row.IsPrivate))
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
        }, "The factory build record did not report identity fields for this category.");

        var identityVerdict = Verdict(SpecificationCategory.Identity);
        var factoryCandidates = new List<CarInfoReading>();
        if (identityVerdict.IsRenderable && build is not null)
        {
            factoryCandidates.Add(Reading(text("Car.Info.FactoryModel", "Model"),
                string.IsNullOrWhiteSpace(build.ModelYear) ? build.ModelName : $"{build.ModelName} {build.ModelYear}",
                SpecificationCategory.Identity));
            factoryCandidates.Add(Reading(text("CarSpecRegistration", "Registration number"),
                build.RegistrationNumber, SpecificationCategory.Identity, isPrivate: true));
            factoryCandidates.Add(Reading(text("CarSpecBuildDate", "Build date"),
                build.BuildDate?.ToString("d", number), SpecificationCategory.Identity));
            if (build.AgeDaysAt(now) is { } days)
            {
                factoryCandidates.Add(Reading(text("Car.Info.AgeDays", "Age since build"),
                    string.Format(number, "{0:N0} d", days), SpecificationCategory.Identity,
                    sourceOverride: build.BuildDate.HasValue ? "Derived from the reported build date" : null));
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
                        reason: "No factory build record was supplied", valueMissingMeansNotReported: false)
                }));
        }

        AddCard("awards", "award-passport",
            text("Car.Info.AwardPassport", "Award Passport"), "Specifications",
            "No award or recognition record was supplied by the provider.");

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
                        ? capacity.ToString("0.#", number) + " kWh"
                        : null);
                Add(text("Car.Info.WltpReference", "WLTP note"),
                    details?.HealthState?.ReferenceElectricWltpRangeKm is { } wltp
                        ? string.Format(number, "{0:N0} km electric WLTP reference", wltp)
                        : null);
            }

            AddCardRows(rows, "powertrain");
            return rows;
        }, "The factory build did not report powertrain fields for this category.");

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
        }, "No exterior colour or styling was reported.");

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
        }, "No upholstery, seat count or thermal matrix was reported.");

        var tripRows = new List<CarInfoReading>();
        if (details?.Warranty?.OdometerKm is { } odometer)
        {
            tripRows.Add(new CarInfoReading(text("Car.Info.Odometer", "Odometer"),
                string.Format(number, "{0:N0} km", odometer),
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
                    reason: "No odometer, regen or precise-distance reading was supplied")
            }));

        AddCategory(SpecificationCategory.Fluids, "Specifications", () =>
            details?.Card("fluids")?.Rows.Select(row => new CarInfoReading(row.Label, row.Value,
                row.Source ?? details.Card("fluids")!.Provenance.Source,
                row.ReportedAt ?? details.Card("fluids")!.Provenance.ReportedAt,
                row.Reason, row.IsPrivate)).ToList() ?? new List<CarInfoReading>(),
            "No fuel, coolant, brake or washer-fluid reading was supplied.");

        AddCategory(SpecificationCategory.Lighting, "Specifications", () =>
            details?.Card("lighting")?.Rows.Select(row => new CarInfoReading(row.Label, row.Value,
                row.Source ?? details.Card("lighting")!.Provenance.Source,
                row.ReportedAt ?? details.Card("lighting")!.Provenance.ReportedAt,
                row.Reason, row.IsPrivate)).ToList() ?? new List<CarInfoReading>(),
            "No lighting diagnosis was supplied by the provider.");

        // Access -----------------------------------------------------------------------
        AddCategory(SpecificationCategory.Tyres, "Access", () =>
            details?.Card("tyres")?.Rows.Select(row => new CarInfoReading(row.Label, row.Value,
                row.Source ?? details.Card("tyres")!.Provenance.Source,
                row.ReportedAt ?? details.Card("tyres")!.Provenance.ReportedAt,
                row.Reason, row.IsPrivate)).ToList() ?? new List<CarInfoReading>(),
            "No tyre pressure or wear reading was supplied.");

        // Parking and access is one section: the parking location, then the door, window and tailgate states.
        List<CarInfoReading> OpeningRows()
        {
            var card = details?.Card("openings");
            var rows = Verdict(SpecificationCategory.Openings).IsRenderable && card is not null
                ? card.Rows.Select(row => new CarInfoReading(row.Label, row.Value,
                    row.Source ?? card.Provenance.Source, row.ReportedAt ?? card.Provenance.ReportedAt,
                    row.Reason, row.IsPrivate)).ToList()
                : new List<CarInfoReading>();
            if (rows.Count == 0)
            {
                foreach (var label in new[] { "Doors", "Windows", "Tailgate" })
                {
                    rows.Add(new CarInfoReading(text("Car.Info." + label, label), null,
                        reason: CarPage.Text(
                            "Car.Info.OpeningsMissing",
                            "The provider did not report door, window or tailgate state"),
                        valueMissingMeansNotReported: false));
                }
            }

            return rows;
        }

        AddCategory(SpecificationCategory.Parking, "Access", () =>
        {
            var card = details?.Card("parking");
            var rows = card?.Rows.Select(row => new CarInfoReading(row.Label, row.Value,
                row.Source ?? card.Provenance.Source, row.ReportedAt ?? card.Provenance.ReportedAt,
                row.Reason, row.IsPrivate)).ToList() ?? new List<CarInfoReading>();
            if (rows.Count == 0)
            {
                rows.Add(new CarInfoReading(text("Car.Info.Parked", "Parked"), null,
                    reason: CarPage.Text(
                        "Car.Info.ParkingMissing",
                        "The provider did not report a parking location"),
                    valueMissingMeansNotReported: false));
            }

            rows.AddRange(OpeningRows());
            return rows;
        }, "The provider did not report a parking location.");

        AddCard("saved-charge-locations", "saved-charge-locations",
            text("Car.Info.SavedLocations", "Saved Charge Locations"), "Access",
            "No saved charge locations were supplied by the provider.");

        AddCategory(SpecificationCategory.Connectivity, "Access", () =>
            details?.Card("connectivity")?.Rows.Select(row => new CarInfoReading(row.Label, row.Value,
                row.Source ?? details.Card("connectivity")!.Provenance.Source,
                row.ReportedAt ?? details.Card("connectivity")!.Provenance.ReportedAt,
                row.Reason, row.IsPrivate)).ToList() ?? new List<CarInfoReading>(),
            "No signal, wake reason or connectivity history was supplied.");

        AddCard("air-quality", "air-quality",
            text("Car.Info.AirQuality", "CleanZone Air Quality"), "Access",
            "No AQI, particulate or HEPA-life reading was supplied.");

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
                service?.DistanceToServiceKm is { } km ? string.Format(number, "in {0:N0} km", km) : null,
                "The vehicle did not report a distance to service");
            Add(text("Car.Info.OrBy", "Or by"),
                service?.DueDateFromDays(now)?.ToString("d", number),
                "The vehicle did not report a day countdown");
            var washer = details?.Card("fluids")?.Rows
                .FirstOrDefault(row => row.Label.Equals(
                    text("Car.Info.WasherFluid", "Washer fluid"), StringComparison.CurrentCultureIgnoreCase)
                    || row.Label.Contains("washer", StringComparison.OrdinalIgnoreCase));
            Add(text("Car.Info.WasherFluid", "Washer fluid"), washer?.Value,
                washer?.Reason ?? "The car did not report washer fluid", washer?.Source);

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
                        ? "A forecast needs a positive distance remaining and at least two odometer samples seven days apart"
                        : null);
                if (forecast is { } found)
                {
                    Add(text("Car.Info.ForecastBasis", "Forecast basis"),
                        string.Format(number, "{0:0.#} km per day over the last 30 days", found.KilometresPerDay),
                        sourceNote: "Derived from reported odometer samples");
                }
            }

            return rows;
        }, "No service countdown or workshop was reported.");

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
                    var date = until?.ToString("d", number);
                    var value = coverage switch
                    {
                        WarrantyCoverage.Covered => date is null ? CarInfoText.Unavailable : "Covered until " + date,
                        WarrantyCoverage.Expired => date is null ? CarInfoText.Unavailable : "Expired on " + date,
                        _ => null
                    };
                    Add(label, value, coverage == WarrantyCoverage.Unknown
                        ? "No validity end date was reported for this cover" : null);
                }

                Add(text("Car.Info.WarrantyPlan", "Plan"), warranty.PlanName);
                Add(text("Car.Info.WarrantyStatus", "Status"), warranty.Status);
                Coverage(text("Car.Info.FactoryCover", "Factory cover"), warranty.FactoryCoverage(now), warranty.FactoryValidUntil);
                Coverage(text("Car.Info.BatteryCover", "Battery cover"), warranty.BatteryCoverage(now), warranty.BatteryValidUntil);
                Coverage(text("Car.Info.RoadsideCover", "Roadside cover"), warranty.RoadsideCoverage(now), warranty.RoadsideValidUntil);
                Coverage(text("Car.Info.CorrosionCover", "Corrosion cover"), warranty.CorrosionCoverage(now), warranty.CorrosionValidUntil);
                Coverage(text("Car.Info.DigitalServicesCover", "Digital services"), warranty.DigitalServicesCoverage(now), warranty.DigitalServicesValidUntil);
                Add(text("Car.Info.BatteryLimit", "Battery distance limit"),
                    warranty.BatteryLimitKm is { } limit ? string.Format(number, "{0:N0} km", limit) : null);
                Add(text("Car.Info.BatteryRemaining", "Battery cover remaining"),
                    warranty.BatteryKilometresRemaining is { } remaining
                        ? string.Format(number, "{0:N0} km", remaining) : null,
                    warranty.BatteryKilometresRemaining is null
                        ? "Both the distance limit and an odometer reading are needed" : null);
                Add(text("Car.Info.InServiceDate", "In-service date"), warranty.InServiceDate?.ToString("d", number));
                Add(text("Car.Info.Maintenance", "Maintenance included"),
                    warranty.IncludedMaintenance is { } included ? (included ? "Included" : "Not included") : null);
                Add(text("Car.Info.Assistance", "Assistance contact"), warranty.AssistanceContact);
            }

            return rows;
        }, "No warranty or protection record was reported.");

        AddCategory(SpecificationCategory.Ota, "Service", () =>
        {
            var rows = new List<CarInfoReading>();
            rows.Add(Reading(text("Car.Info.Version", "Version"),
                build is not null && !string.IsNullOrWhiteSpace(build.SoftwareVersion) ? build.SoftwareVersion : null,
                SpecificationCategory.Ota,
                "The factory build did not report a software version"));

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
                    reason: "The provider did not report an update state", valueMissingMeansNotReported: false));
                rows.Add(new CarInfoReading(text("Car.Info.LastChecked", "Last checked"), null,
                    reason: "The provider did not report when software was last checked", valueMissingMeansNotReported: false));
            }

            rows.Add(new CarInfoReading(text("Car.Info.ReleaseNotes", "Release notes"),
                details?.ReleaseNotes, details?.Provenance.Source,
                details?.Provenance.ReportedAt,
                details?.ReleaseNotes is null
                    ? "The provider did not supply release notes for this build"
                    : null));
            return rows;
        }, "No software build or update state was reported.");

        AddCard("activity", "activity-history",
            text("Car.Info.Activity", "Activity History"), "Service",
            "No activity history was supplied by the host");

        sections.Add(new CarInfoSection("vehicle-report",
            text("Car.Info.VehicleReport", "Vehicle Report"), "Service",
            new CarInfoReading[]
            {
                new(text("Car.Info.VehicleReport", "Vehicle Report"), null,
                    reason: "Copy or export the report from the buttons below", valueMissingMeansNotReported: false)
            }));
        sections.Add(new CarInfoSection("handover-pack",
            text("Car.Info.HandoverPack", "Handover Pack"), "Service",
            new CarInfoReading[]
            {
                new(text("Car.Info.HandoverPack", "Handover Pack"), null,
                    reason: "Copy or export the handover pack from the buttons below", valueMissingMeansNotReported: false)
            }));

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
                health.EstimatedUsableCapacityKwh.ToString("0.#", number) + " kWh of " +
                health.ReferenceUsableCapacityKwh.ToString("0.#", number) + " kWh reference");
            Add(text("Car.Info.RawStateOfHealth", "Raw estimate"),
                health.RawStateOfHealthPercent.ToString("0.#", number) + " %",
                sourceNote: "Diagnostic figure behind the capped display value");
            Add(text("Car.Info.Method", "Method"), health.Method);
            Add(text("Car.Info.Methodology", "Methodology"), BatteryHealthEstimate.MethodologySummary,
                sourceNote: "Estimate definition, not a vehicle reading");
            Add(text("Car.Info.FullChargeRange", "Full-charge range"),
                health.FullChargeRangeKm is { } range ? string.Format(number, "{0:N0} km", range) : null);
            Add(text("Car.Info.Remembered", "Remembered estimate"),
                health.IsRemembered ? "Stored from an earlier full charge" : "Computed from the current reading");

            if (details.BatteryHistory is { Count: > 0 })
            {
                foreach (var milestone in details.BatteryHistory.Take(3))
                {
                    Add(milestone.Timestamp.ToString("d", number),
                        milestone.StateOfHealthPct.ToString("0.#", number) + " %",
                        sourceNote: milestone.MeasurementSource ?? "Stored health milestone");
                }
            }
        }
        else if (details?.HealthState is { } state)
        {
            batteryRows.Add(new CarInfoReading(text("Car.Info.StateOfHealth", "State of health"), null,
                details.Provenance.Source, details.Provenance.ReportedAt,
                "A full-charge range or a high-confidence charging session with a pack reference is required"));
            batteryRows.Add(new CarInfoReading(text("Car.Info.ReportedCapacity", "Reported capacity"),
                state.ReportedBatteryCapacityKwh is { } reportedCapacity
                    ? reportedCapacity.ToString("0.#", number) + " kWh"
                    : null,
                details.Provenance.Source, details.Provenance.ReportedAt,
                state.ReportedBatteryCapacityKwh is null ? "The car did not report a usable capacity" : null));
        }

        sections.Add(new CarInfoSection("battery-health",
            text("Car.Info.BatteryHealth", "Battery Health"), "Battery",
            batteryRows.Count > 0 ? batteryRows :
            new CarInfoReading[]
            {
                new(text("Car.Info.BatteryHealth", "Battery Health"), null,
                    reason: "No battery-health estimate was supplied by the provider",
                    valueMissingMeansNotReported: false)
            }));

        AddCard("battery-diagnostics", "battery-diagnostics",
            text("Car.Info.BatteryDiagnostics", "Battery Diagnostics"), "Battery",
            "No cell voltages, temperatures or battery-management fields were supplied.");

        // Capabilities and freshness ---------------------------------------------------
        var capabilityRows = new List<CarInfoReading>();
        foreach (var category in SpecificationCategories.InDisplayOrder)
        {
            var supported = Supported(category);
            capabilityRows.Add(new CarInfoReading(
                SpecificationCatalog.For(category)?.Title ?? category.ToString(),
                supported
                    ? CarPage.Text("Car.Info.CapabilitySupported", "Supported")
                    : CarPage.Text("Car.Info.CapabilityNotSupported", "Not reported as supported"),
                CarPage.Text("Car.Info.CapabilitySource", "Provider capability report"),
                details?.Provenance.ReportedAt,
                supported ? null : CarPage.Text(
                    "Car.Info.CapabilityReason",
                    "The provider did not advertise this category")));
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
                    row.ReportedAt ?? scopeCard.Provenance.ReportedAt, row.Reason, row.IsPrivate));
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
                        ? "Portal ingest lag " + lag + " min"
                        : null));
            }

            if (specifications.DataWarnings is { Count: > 0 })
            {
                foreach (var warning in specifications.DataWarnings)
                {
                    freshnessRows.Add(new CarInfoReading(
                        text("Car.Info.DataWarning", "Data warning"), warning,
                        "Provider data warning", specifications.FetchedAt,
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
                    reason: "The provider did not report any timestamps")
            }));

        return sections;
    }
}
