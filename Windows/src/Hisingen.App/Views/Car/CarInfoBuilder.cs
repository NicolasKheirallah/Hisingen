using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Hisingen.Domain;
using Hisingen.Persistence.Commands;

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
        IReadOnlySet<AppFeature> enabledFeatures,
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
        ArgumentNullException.ThrowIfNull(enabledFeatures);
        var sections = new List<CarInfoSection>();
        var number = CultureInfo.CurrentCulture;
        string Format(string key, string fallback, params object?[] arguments) =>
            string.Format(number, text(key, fallback), arguments);

        // Every section carries its own data-feature switch. A category with no mapped feature
        // is reference material and only follows the sign-in, capability and content gates.
        bool FeatureEnabled(AppFeature feature) => enabledFeatures.Contains(feature);
        bool CategoryFeatureEnabled(SpecificationCategory category) =>
            FeatureFor(category) is not { } feature || FeatureEnabled(feature);

        bool BuildOrCardReports(SpecificationCategory category) => category switch
        {
            SpecificationCategory.Identity => build is { HasIdentity: true },
            SpecificationCategory.Powertrain => build?.DriveType is not null
                || build?.EnginePowerKw is not null
                || build?.GrossWeightKg is not null
                || build?.Gearbox is not null
                || build?.FuelType is not null
                || details?.HealthState is not null
                || details?.Card("powertrain") is { Rows.Count: > 0 },
            SpecificationCategory.Exterior => !string.IsNullOrWhiteSpace(build?.ExteriorColour)
                || details?.Card("exterior") is { Rows.Count: > 0 },
            SpecificationCategory.Interior => !string.IsNullOrWhiteSpace(build?.Upholstery)
                || build?.NumberOfSeats is not null
                || build?.SteeringOrientation is not null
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
                CategoryFeatureEnabled(category),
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

        CarInfoSection? AddCategory(
            SpecificationCategory category,
            string group,
            Func<List<CarInfoReading>> values,
            string missingReason,
            bool showWhenEmpty = false)
        {
            if (!CategoryFeatureEnabled(category))
            {
                return null;
            }

            var section = SpecificationCatalog.For(category);
            var verdict = Verdict(category);
            var anchor = section?.AnchorId ?? category.ToString().ToLowerInvariant();
            var title = section?.Title ?? category.ToString();

            // A switched-off feature is omitted, not relabelled as missing data. Sign-in and
            // capability refusals stay on the page with their own explanation, because the
            // reader cannot fix those by changing the reading.
            if (!verdict.IsRenderable
                && !(showWhenEmpty && verdict.Code == SpecificationAvailabilityCode.NotReported))
            {
                if (verdict.Code is SpecificationAvailabilityCode.NotReported
                    or SpecificationAvailabilityCode.SwitchedOff)
                {
                    return null;
                }

                var gate = new CarInfoSection(anchor, title, group,
                    new CarInfoReading[]
                    {
                        Reading(title, null, category, UnavailableReason(verdict.Code, text))
                    });
                sections.Add(gate);
                return gate;
            }

            var supplied = values();
            var admitted = FunctionalUxPresentation.AdmitCarIdentityRows(
                    verdict,
                    supplied,
                    row => row.IsPrivate,
                    category == SpecificationCategory.Identity && redact)
                .ToList();

            // A section draws only when at least one row carries a reported value. Redaction
            // that removed every identity row keeps its explicit withheld explanation.
            if (!admitted.Any(row => row.HasValue))
            {
                if (category == SpecificationCategory.Identity && redact
                    && supplied.Any(row => row.IsPrivate))
                {
                    admitted.Add(Reading(title, null, category,
                        text("Car.Info.RedactionWithheld", "Withheld - privacy redaction is on")));
                }
                else if (showWhenEmpty)
                {
                    admitted.Add(Reading(title, null, category, missingReason));
                }
                else
                {
                    return null;
                }
            }

            var added = new CarInfoSection(anchor, title, group, admitted);
            sections.Add(added);
            return added;
        }

        // Rows the host supplies for a category beyond what the factory build record carries.
        // A row the category already drew from the same supplied detail (same label and value)
        // is not drawn twice: the powertrain charge-port and content-code rows arrive both as
        // detail fields and inside the equipment card.
        void AddCardRows(List<CarInfoReading> rows, string id)
        {
            if (details?.Card(id) is not { } card)
            {
                return;
            }

            foreach (var row in card.Rows)
            {
                if (row.Value is not null && rows.Any(existing =>
                        string.Equals(existing.Label, row.Label, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(existing.Value, row.Value, StringComparison.Ordinal)))
                {
                    continue;
                }

                rows.Add(new CarInfoReading(row.Label, row.Value,
                    row.Source ?? card.Provenance.Source, row.ReportedAt ?? card.Provenance.ReportedAt,
                    row.Reason, row.IsPrivate, key: row.Key));
            }
        }

        CarInfoSection? AddCard(
            string id,
            string anchor,
            string title,
            string group,
            string missingReason,
            bool showWhenMissing = false)
        {
            if (FeatureForCard(id) is { } required && !FeatureEnabled(required))
            {
                return null;
            }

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
                        row.Reason, row.IsPrivate, key: row.Key,
                        isWarning: row.IsWarning, isInfo: row.IsInfo, isRaw: row.IsRaw,
                        openingState: row.OpeningState, tyrePosition: row.TyrePosition,
                        tyreWarning: row.TyreWarningState, tyreSensor: row.TyreSensor,
                        eventId: row.EventId))
                    .ToArray();
                if (rows.Length > 0)
                {
                    var added = new CarInfoSection(anchor, card.Title, card.Group, rows);
                    sections.Add(added);
                    return added;
                }

                return null;
            }

            // A card with no provider answer is simply absent: the Car page does not invent a
            // weather, climate, brake, air or saved-location section to say "not reported".
            // Loading, unreadable and empty answers are different: those are explicit states.
            if (card is null && !showWhenMissing)
            {
                return null;
            }

            var stateReason = state switch
            {
                CarInfoState.Loading => text(
                    "Car.Info.State.Loading",
                    "Loading — the provider has not finished reading this section"),
                CarInfoState.Unreadable => card?.Reason ?? text(
                    "Car.Info.State.Unreadable",
                    "This section could not be read. Refresh the car to try again"),
                CarInfoState.Empty => text(
                    "Car.Info.State.Empty", "No entries reported for this vehicle"),
                _ => card?.Reason ?? missingReason
            };
            var stateSection = new CarInfoSection(anchor, title, group,
                new CarInfoReading[]
                {
                    new(title, null, reason: stateReason, valueMissingMeansNotReported: false)
                });
            sections.Add(stateSection);
            return stateSection;
        }

        // Specifications ---------------------------------------------------------------
        AddCategory(SpecificationCategory.Identity, "Specifications", () =>
        {
            var rows = new List<CarInfoReading>();
            if (build is not null)
            {
                // An absent optional field earns no row: the section only draws when it has a
                // reported value, and a null row would read as a generic "not reported" gap
                // beside real readings.
                void Add(string label, string? value, bool isPrivate = false)
                {
                    if (!string.IsNullOrWhiteSpace(value))
                    {
                        rows.Add(Reading(label, value, SpecificationCategory.Identity, isPrivate: isPrivate));
                    }
                }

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

        // Absent optional fields (build date, colour, upholstery) are omitted, not drawn as
        // generic "not reported" rows beside the readings the car did report.
        var factoryRows = FunctionalUxPresentation.AdmitCarIdentityRows(
            identityVerdict,
            factoryCandidates,
            row => row.IsPrivate,
            redact)
            .Where(row => row.HasValue)
            .ToArray();
        if (identityVerdict.IsRenderable && factoryRows.Any(row => row.HasValue))
        {
            sections.Add(new CarInfoSection(
                FunctionalUxSectionIds.FactoryPassport,
                text("Car.Info.FactoryPassport", "Factory Passport"), "Specifications",
                factoryRows));
        }
        else if (identityVerdict.IsRenderable && redact
                 && factoryCandidates.Any(row => row.IsPrivate && row.HasValue))
        {
            sections.Add(new CarInfoSection(
                FunctionalUxSectionIds.FactoryPassport,
                text("Car.Info.FactoryPassport", "Factory Passport"), "Specifications",
                new CarInfoReading[]
                {
                    new(text("Car.Info.FactoryPassport", "Factory Passport"), null,
                        reason: text("Car.Info.RedactionWithheld", "Withheld - privacy redaction is on"),
                        valueMissingMeansNotReported: false)
                }));
        }

        AddCategory(SpecificationCategory.Powertrain, "Specifications", () =>
        {
            var rows = new List<CarInfoReading>();
            void Add(string label, string? value, string? sourceNote = null)
            {
                if (!string.IsNullOrWhiteSpace(value))
                {
                    rows.Add(Reading(label, value, SpecificationCategory.Powertrain,
                        sourceOverride: sourceNote));
                }
            }

            var state = details?.HealthState;
            var powertrain = state?.Powertrain ?? VehiclePowertrain.Unknown;
            var electric = powertrain is VehiclePowertrain.BatteryElectric or VehiclePowertrain.PlugInHybrid;
            Add(text("Car.Info.Architecture", "Architecture"), powertrain switch
            {
                VehiclePowertrain.BatteryElectric => text("Car.Info.PowertrainBev", "Battery electric"),
                VehiclePowertrain.PlugInHybrid => text("Car.Info.PowertrainPhev", "Plug-in hybrid"),
                VehiclePowertrain.MildHybrid => text("Car.Info.PowertrainMhev", "Mild hybrid"),
                VehiclePowertrain.Combustion => text("Car.Info.PowertrainIce", "Combustion"),
                _ => null
            });
            if (build is not null)
            {
                Add(text("CarSpecDriveType", "Drive type"), build.DriveType);
                Add(text("CarSpecEnginePower", "Engine power"),
                    build.EnginePowerKw is { } power ? power.ToString("0.#", number) + " kW" : null);
                Add(text("CarSpecGearbox", "Transmission"), build.Gearbox);
                Add(text("CarSpecGrossWeight", "Gross weight"),
                    build.GrossWeightKg is { } weight ? weight.ToString("N0", number) + " kg" : null);
            }

            if (electric && state is not null)
            {
                var reference = state.MeasuredCapacityReference(details?.BatteryOverride);
                if (reference is { } capacityReference && capacityReference.Kwh > 0)
                {
                    var label = capacityReference.Source switch
                    {
                        CapacityReferenceSource.UserEntered =>
                            text("Car.Info.UserCapacity", "User-entered usable capacity"),
                        CapacityReferenceSource.ProviderReported =>
                            text("Car.Info.ReportedCapacity", "Reported battery capacity"),
                        _ => text("Car.Info.ModelCapacity", "Model-reference battery capacity")
                    };
                    Add(label, string.Format(number, "{0:0.#} kWh", capacityReference.Kwh),
                        capacityReference.Source == CapacityReferenceSource.ModelReference
                            ? text("Car.Info.ModelCapacitySource",
                                "Static model-family reference, not provider telemetry")
                            : null);
                }

                var userWltp = details?.BatteryOverride?.WltpRangeKm;
                var wltp = userWltp is > 0 ? userWltp : state.ReferenceElectricWltpRangeKm;
                if (wltp is > 0 and { } wltpRange)
                {
                    Add(userWltp is not null
                            ? text("Car.Info.UserWltp", "User-entered WLTP range")
                            : text("Car.Info.ModelWltp", "Model-reference WLTP range"),
                        format.FormatDistance(wltpRange, decimals: 0),
                        userWltp is not null
                            ? text("Car.Info.UserWltpSource", "VIN-specific reference entered in Settings")
                            : text("Car.Info.ModelWltpSource",
                                "Static model-family benchmark, not a VIN-specific rating"));
                }
            }

            Add(text("Car.Info.ChargePortReference", "Charge port reference"), details?.ChargePort);
            var fuelType = build?.FuelType ?? details?.FuelType;
            // The equipment card's motor row carries the same word when the fuel type came
            // from the detail fields; drawing both labels for one value is a duplicate.
            if (!string.IsNullOrWhiteSpace(fuelType)
                && details?.Card("powertrain")?.Rows.Any(row =>
                    string.Equals(row.Value, fuelType, StringComparison.Ordinal)) != true)
            {
                Add(text("CarSpecFuelType", "Fuel type"), fuelType);
            }
            if (details?.FuelLevelPercent is { } fuel)
            {
                Add(text("Car.Info.FuelLevel", "Fuel level"),
                    string.Format(number, "{0:0} %", fuel));
            }

            if (details?.AverageFuelConsumptionLPer100Km is { } averageFuel and > 0)
            {
                Add(text("Car.Info.AverageFuelConsumption", "Average fuel consumption"),
                    format.FormatFuelEconomy(averageFuel));
            }

            if (details?.AutomaticFuelConsumptionLPer100Km is { } automaticFuel and > 0)
            {
                Add(text("Car.Info.AverageFuelConsumptionAutomatic", "Average fuel consumption (AT)"),
                    format.FormatFuelEconomy(automaticFuel));
            }

            if (details?.ContentCodes is { Count: > 0 } contentCodes)
            {
                Add(text("Car.Info.ContentCodes", "Factory content codes"),
                    string.Join(" · ", contentCodes));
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
                void Add(string label, string? value)
                {
                    if (!string.IsNullOrWhiteSpace(value))
                    {
                        rows.Add(Reading(label, value, SpecificationCategory.Interior));
                    }
                }

                Add(text("CarSpecUpholstery", "Interior trim"), build.Upholstery);
                Add(text("CarSpecSeats", "Seats"), build.NumberOfSeats?.ToString(number));
                Add(text("CarSpecSteeringOrientation", "Steering orientation"),
                    SteeringOrientation(build.SteeringOrientation, text));
            }

            AddCardRows(rows, "interior");
            return rows;
        }, text("Car.Info.InteriorMissing", "No upholstery, seat count or thermal matrix was reported."));

        if (FeatureEnabled(AppFeature.TripMeters))
        {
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
                    row.Source ?? tripCard.Provenance.Source,
                    row.ReportedAt ?? tripCard.Provenance.ReportedAt,
                    row.Reason, row.IsPrivate)));
            }

            if (tripRows.Any(row => row.HasValue))
            {
                sections.Add(new CarInfoSection("trip-computer",
                    text("Car.Info.TripComputer", "Trip Computer & Odometer"), "Specifications",
                    tripRows));
            }
        }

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
                row.Reason, row.IsPrivate, key: row.Key,
                tyrePosition: row.TyrePosition,
                tyreWarning: row.TyreWarningState,
                tyreSensor: row.TyreSensor)).ToList() ?? new List<CarInfoReading>(),
            text("Car.Info.TyresMissing", "No tyre pressure or wear reading was supplied."));
        if (tyreSection is not null && tyreSection.Rows.Any(row => row.HasValue))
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
                row.Reason, row.IsPrivate, key: row.Key,
                openingState: row.OpeningState, locked: row.LockedState)).ToList() ?? new List<CarInfoReading>();
        }, text("Car.Info.OpeningsMissing", "The provider did not report door, window or tailgate state."));
        if (openingsSection is not null)
        {
            // The schematic draws the model's own silhouette spec (macOS spec(for:)); the
            // factory build record's model name is the identity this pipeline already has.
            // Absent stays null and the section falls back to the Polestar 2 spec.
            openingsSection.ModelName = build?.ModelName;
            if (openingsSection.Rows.Any(row => row.HasValue))
            {
                openingsSection.SummaryText = OpeningsSummary(openingsSection.Rows);
            }
        }

        AddCard("climate", "climate",
            text("Car.Info.CabinClimate", "Cabin Climate"), "Specifications",
            text("Car.Info.ClimateMissing", "The provider did not report cabin climate state."));

        AddCard("weather", "weather",
            text("Car.Info.AmbientConditions", "Ambient Conditions"), "Access",
            text("Car.Info.WeatherMissing", "The provider did not report ambient conditions for the vehicle."));

        AddCard("brakes", "brakes",
            text("Car.Info.BrakePads", "Brake Pads"), "Specifications",
            text("Car.Info.BrakesMissing", "The provider did not report brake-pad wear."));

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

        var airQuality = AddCard("air-quality", "air-quality",
            text("Car.Info.AirQuality", "CleanZone Air Quality"), "Access",
            text("Car.Info.AirQualityMissing", "No AQI, particulate or HEPA-life reading was supplied."),
            showWhenMissing: details?.AirQualityRawFields is { Count: > 0 });
        if (airQuality is not null && details?.AirQualityRawFields is { Count: > 0 } airRaw)
        {
            // A provider-shaped card may already carry the raw rows. Append only fields the
            // card does not show, so the live card plus AirQualityRawFields cannot duplicate them.
            var airSource = details?.Provenance ?? CarInfoProvenance.None;
            var shown = airQuality.Rows
                .Select(row => row.Value)
                .OfType<string>()
                .ToHashSet(StringComparer.Ordinal);
            var extra = new List<CarInfoReading>();
            foreach (var raw in airRaw)
            {
                if (shown.Add(raw))
                {
                    extra.Add(new CarInfoReading(text("Car.Info.RawField", "Raw field"), raw,
                        airSource.Source, airSource.ReportedAt, isRaw: true));
                }
            }

            if (extra.Count > 0)
            {
                airQuality.AddRows(extra);
            }
        }

        // Service ----------------------------------------------------------------------
        AddCategory(SpecificationCategory.Service, "Service", () =>
        {
            var rows = new List<CarInfoReading>();
            var service = details?.Service;
            var provenance = details?.Provenance ?? CarInfoProvenance.None;
            void Add(string label, string? value, string? reason = null, string? sourceNote = null,
                bool warning = false, bool info = false) =>
                rows.Add(new CarInfoReading(label, value, sourceNote ?? provenance.Source,
                    provenance.ReportedAt, reason, isWarning: warning, isInfo: info));

            // The three figures the page leads with, then the rest of what the car reported.
            Add(text("Car.Info.NextService", "Next service"),
                service?.DistanceToServiceKm is { } km
                    ? Format("Car.Info.ServiceIn", "in {0}", format.FormatDistance(km, decimals: 0))
                    : null,
                text("Car.Info.ServiceDistanceMissing", "The vehicle did not report a distance to service"),
                warning: service?.IsDueSoon() == true);
            Add(text("Car.Info.OrBy", "Or by"),
                service?.DueDateFromDays(now)?.ToString("d", number),
                text("Car.Info.ServiceDateMissing", "The vehicle did not report a day countdown"),
                warning: service?.IsDueSoon() == true);

            // Washer fluid belongs to Fluids only: repeating it here would duplicate the row,
            // and a washer value alone must not make this section draw.
            if (service is not null)
            {
                // Optional detail rows are omitted when unreported, like the powertrain
                // fields: a null here would draw a reason-free "not reported" row.
                if (service.DaysToService is { } days)
                {
                    Add(text("Car.Info.DaysToService", "Days to service"), days.ToString(number));
                }

                if (service.EngineHoursToService is { } hours)
                {
                    Add(text("Car.Info.EngineHoursToService", "Engine hours to service"),
                        hours.ToString(number));
                }

                if (!string.IsNullOrWhiteSpace(service.PreferredWorkshopName))
                {
                    Add(text("Car.Info.Workshop", "Preferred workshop"), service.PreferredWorkshopName);
                }

                if (!string.IsNullOrWhiteSpace(service.Trigger))
                {
                    Add(text("Car.Info.ServiceTrigger", "Service trigger"), service.Trigger);
                }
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
                            "Derived from reported odometer samples"),
                        info: true);
                }
            }

            return rows;
        }, text("Car.Info.ServiceMissing", "No service countdown or workshop was reported."));

        AddCategory(SpecificationCategory.Warranty, "Service", () =>
        {
            var rows = new List<CarInfoReading>();
            if (details?.Warranty is { } warranty)
            {
                void Add(string label, string? value, bool warning = false, string? reason = null,
                    string? sourceNote = null)
                {
                    if (!string.IsNullOrWhiteSpace(value) || reason is not null)
                    {
                        rows.Add(new CarInfoReading(
                            label, value, sourceNote ?? details.Provenance.Source,
                            details.Provenance.ReportedAt, reason, isWarning: warning));
                    }
                }

                void Coverage(string label, DateTimeOffset? until, DateTimeOffset at,
                    string? sourceNote = null)
                {
                    if (until is not { } date)
                    {
                        return;
                    }

                    var expired = date < at;
                    Add(label,
                        expired
                            ? Format("Car.Info.WarrantyExpiredOn", "Expired on {0:d}", date)
                            : Format("Car.Info.WarrantyCoveredUntil", "Covered until {0:d}", date),
                        warning: expired, sourceNote: sourceNote);
                }

                Add(text("Car.Info.WarrantyPlan", "Plan"), warranty.PlanName);
                Add(text("Car.Info.WarrantyStatus", "Status"), warranty.Status);
                if (warranty.InServiceDate is { } inService)
                {
                    Add(text("Car.Info.InServiceDate", "In-service date"),
                        inService.ToLocalTime().ToString("d", number),
                        sourceNote: text("Car.Info.InServiceSource",
                            "Entered by the reader; the vehicle API does not report this date"));
                }

                Coverage(text("Car.Info.FactoryCover", "Manufacturer warranty"),
                    warranty.FactoryValidUntil, now);
                if (warranty.BatteryValidUntil is { } batteryUntil)
                {
                    Coverage(text("Car.Info.BatteryCoverDate", "EV battery cover (date)"),
                        batteryUntil, now);
                }

                if (warranty.BatteryLimitKm is { } limit)
                {
                    var odometer = warranty.OdometerKm;
                    var expired = odometer >= limit;
                    var remaining = warranty.BatteryKilometresRemaining;
                    Add(text("Car.Info.BatteryCoverDistance", "EV battery cover (distance)"),
                        remaining is { } left
                            ? Format("Car.Info.BatteryDistanceRemaining", "{0} remaining of {1}",
                                format.FormatDistance(left, decimals: 0),
                                format.FormatDistance(limit, decimals: 0))
                            : Format("Car.Info.BatteryDistanceLimit", "Limit {0}",
                                format.FormatDistance(limit, decimals: 0)),
                        warning: expired,
                        reason: odometer is null
                            ? text("Car.Info.WarrantyRemainingMissing",
                                "An odometer reading is needed to calculate the remaining distance")
                            : null,
                        sourceNote: odometer is null
                            ? text("Car.Info.WarrantyDistanceSource",
                                "Distance limit reported by the warranty record")
                            : null);
                }

                Coverage(text("Car.Info.RoadsideCover", "Roadside assistance"),
                    warranty.RoadsideValidUntil, now);
                Coverage(text("Car.Info.CorrosionCover", "Corrosion protection"),
                    warranty.CorrosionValidUntil, now);
                Coverage(text("Car.Info.DigitalServicesCover", "Digital services"),
                    warranty.DigitalServicesValidUntil, now);
                if (warranty.IncludedMaintenance is { } included)
                {
                    Add(text("Car.Info.Maintenance", "Scheduled maintenance"),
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
        }, text("Car.Info.WarrantyPrompt",
            "Add the in-service date from your warranty documents to see cover dates."),
            showWhenEmpty: true);

        AddCategory(SpecificationCategory.Ota, "Service", () =>
        {
            var rows = new List<CarInfoReading>();
            var softwareCard = details?.Card("software");
            if (build is not null && !string.IsNullOrWhiteSpace(build.SoftwareVersion)
                // The software card already draws the installed version when it reported one.
                && softwareCard?.Rows.Any(row =>
                    string.Equals(row.Value, build.SoftwareVersion, StringComparison.Ordinal)) != true)
            {
                rows.Add(Reading(text("Car.Info.Version", "Installed version"),
                    build.SoftwareVersion, SpecificationCategory.Ota));
            }

            var card = softwareCard;
            if (card is not null)
            {
                foreach (var row in card.Rows)
                {
                    rows.Add(new CarInfoReading(row.Label, row.Value,
                        row.Source ?? card.Provenance.Source,
                        row.ReportedAt ?? card.Provenance.ReportedAt,
                        row.Reason, row.IsPrivate, isWarning: row.IsWarning));
                }

                var failed = card.Rows.Any(row =>
                    row.Label.Contains("state", StringComparison.OrdinalIgnoreCase)
                    && (row.Value?.Contains("fail", StringComparison.OrdinalIgnoreCase) == true
                        || row.Value?.Contains("abort", StringComparison.OrdinalIgnoreCase) == true));
                if (failed)
                {
                    rows.Add(new CarInfoReading(
                        text("Car.Info.UpdateFailed", "Update failed"),
                        text("Car.Info.UpdateFailedExplanation",
                            "The backend recorded a failed update event. This is an event record, not a live vehicle fault. A Polestar workshop can apply the update directly if it keeps failing."),
                        card.Provenance.Source, card.Provenance.ReportedAt,
                        isWarning: true));
                }
            }

            if (!string.IsNullOrWhiteSpace(details?.ReleaseNotes))
            {
                rows.Add(new CarInfoReading(text("Car.Info.ReleaseNotes", "Release notes"),
                    details.ReleaseNotes, details.Provenance.Source,
                    details.Provenance.ReportedAt));
            }

            foreach (var raw in details?.SoftwareRawFields ?? Array.Empty<string>())
            {
                rows.Add(new CarInfoReading(text("Car.Info.RawField", "Raw field"), raw,
                    details?.Provenance.Source, details?.Provenance.ReportedAt, isRaw: true));
            }

            return rows;
        }, text("Car.Info.SoftwareMissing", "No software build or update state was reported."));

        AddCard("activity", "activity-history",
            text("Car.Info.Activity", "Activity History"), "Service",
            text("Car.Info.ActivityMissing", "No activity history was supplied by the host"),
            showWhenMissing: true);

        // Battery ----------------------------------------------------------------------
        var batteryState = details?.HealthState;
        var electric = batteryState?.Powertrain is VehiclePowertrain.BatteryElectric
            or VehiclePowertrain.PlugInHybrid;
        if (FeatureEnabled(AppFeature.BatteryDiagnostics) && electric && batteryState is { } battery)
        {
            var batteryRows = new List<CarInfoReading>();
            var source = details?.Provenance.Source ?? CarInfoProvenance.None.Source;
            var reported = details?.Provenance.ReportedAt;
            void Add(string label, string? value, bool warning = false, string? reason = null,
                string? sourceNote = null)
            {
                if (!string.IsNullOrWhiteSpace(value) || reason is not null)
                {
                    batteryRows.Add(new CarInfoReading(
                        label, value, sourceNote ?? source, reported, reason, isWarning: warning));
                }
            }

            // An unknown-year SPA plug-in hybrid has no model pack reference. Its factory
            // figures are zero, which means unknown, so the row must not claim a 0 kWh pack.
            void AddPackRow()
            {
                if (battery.FactoryUsableBatteryCapacityKwh > 0
                    && battery.FactoryNominalBatteryCapacityKwh > 0)
                {
                    Add(text("Car.Info.BatteryPack", "Battery pack"),
                        Format("Car.Info.BatteryPackValue", "{0:0.#} kWh usable / {1:0.#} kWh nominal (model reference)",
                            battery.FactoryUsableBatteryCapacityKwh,
                            battery.FactoryNominalBatteryCapacityKwh),
                        sourceNote: text("Car.Info.BatteryPackSource",
                            "Manufacturer model reference, not a measured pack"));
                }
            }

            if (details?.BatteryHealth is { } health)
            {
                reported ??= health.RecordedAt;
                Add(text("Car.Info.StateOfHealth", "Calculated state of health (SoH)"),
                    health.StateOfHealthPercent.ToString("0.#", number) + " %",
                    warning: health.StateOfHealthPercent < 80);
                Add(text("Car.Info.Degradation", "Calculated degradation"),
                    health.DegradationPercent.ToString("0.#", number) + " %",
                    warning: health.DegradationPercent > 15);
                if (health.ReferenceUsableCapacityKwh > 0)
                {
                    var nominal = battery.FactoryNominalBatteryCapacityKwh;
                    Add(text("Car.Info.UsableCapacity", "Estimated usable capacity"),
                        nominal > 0
                            ? Format("Car.Info.UsableCapacityValue",
                                "{0:0.#} kWh of {1:0.#} kWh reference ({2:0.#} kWh nominal)",
                                health.EstimatedUsableCapacityKwh,
                                health.ReferenceUsableCapacityKwh,
                                nominal)
                            : Format("Car.Info.UsableCapacityValueNoNominal",
                                "{0:0.#} kWh of {1:0.#} kWh reference",
                                health.EstimatedUsableCapacityKwh,
                                health.ReferenceUsableCapacityKwh));
                }
                Add(text("Car.Info.RawStateOfHealth", "Raw estimate"),
                    health.RawStateOfHealthPercent.ToString("0.#", number) + " %",
                    sourceNote: text("Car.Info.BatteryHealthSource",
                        "Diagnostic figure behind the capped display value"));
                Add(text("Car.Info.Method", "Method"), health.Method);
                if (health.FullChargeRangeKm is { } range)
                {
                    Add(text("Car.Info.FullChargeRange", "Range at 100% charge"),
                        format.FormatDistance(range, decimals: 0));
                }

                if (health.WltpReferenceRangeKm is { } wltp)
                {
                    Add(text("Car.Info.WltpUsed", "WLTP range used"),
                        format.FormatDistance(wltp, decimals: 0));
                }

                Add(text("Car.Info.LastCalculation", "Last 100% calculation"),
                    health.RecordedAt.ToLocalTime().ToString("g", number));
                Add(text("Car.Info.Remembered", "Estimate status"),
                    health.IsRemembered
                        ? text("Car.Info.BatteryRememberedStored", "Stored from an earlier full charge")
                        : text("Car.Info.BatteryRememberedComputed", "Computed from the current reading"));
                AddPackRow();
                Add(text("Car.Info.WarrantyReference", "Typical warranty reference"),
                    text("Car.Info.WarrantyReferenceValue", "70% / 160,000 km (8 years)"),
                    sourceNote: text("Car.Info.WarrantyReferenceSource",
                        "General reference only; verify the vehicle documents"));

                if (details.BatteryHistory is { Count: > 0 })
                {
                    foreach (var milestone in details.BatteryHistory.Take(3))
                    {
                        Add(milestone.Timestamp.ToLocalTime().ToString("d", number),
                            milestone.StateOfHealthPct.ToString("0.#", number) + " %",
                            sourceNote: milestone.MeasurementSource
                                ?? text("Car.Info.BatteryMilestoneSource", "Stored health milestone"));
                    }
                }
            }
            else
            {
                Add(text("Car.Info.StateOfHealth", "Calculated state of health (SoH)"), null,
                    reason: text("Car.Info.BatteryAwaitingFullCharge",
                        "Charge the vehicle to 100% to create the first estimate"));
                AddPackRow();
                if (battery.ReportedBatteryCapacityKwh is { } reportedCapacity)
                {
                    Add(text("Car.Info.ReportedCapacity", "Reported capacity"),
                        reportedCapacity.ToString("0.#", number) + " kWh");
                }
            }

            var section = new CarInfoSection("battery-health",
                text("Car.Info.BatteryHealth", "Battery Health"), "Battery", batteryRows)
            {
                InfoText = string.Join(" ",
                    text("Car.Info.BatteryGuidance",
                        "For the closest estimate, set the car's range display to Standard, not Dynamic."),
                    BatteryHealthEstimate.MethodologySummary)
            };
            if (details?.BatteryHealth is { } progressHealth)
            {
                section.ProgressValue = progressHealth.StateOfHealthPercent;
                section.ProgressLabel = text("Car.Info.StateOfHealth", "State of health");
            }

            sections.Add(section);
        }

        var batteryDiagnostics = AddCard("battery-diagnostics", "battery-diagnostics",
            text("Car.Info.BatteryDiagnostics", "Battery Diagnostics"), "Battery",
            text("Car.Info.BatteryDiagnosticsMissing",
                "No cell voltages, temperatures or battery-management fields were supplied."),
            showWhenMissing: details?.BatteryRawFields is { Count: > 0 });
        if (batteryDiagnostics is not null && details?.BatteryRawFields is { Count: > 0 } batteryRaw)
        {
            var batterySource = details?.Provenance ?? CarInfoProvenance.None;
            batteryDiagnostics.AddRows(batteryRaw.Select(raw =>
                new CarInfoReading(text("Car.Info.RawField", "Raw field"), raw,
                    batterySource.Source, batterySource.ReportedAt, isRaw: true)));
        }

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
                    key: row.Key, isWarning: row.IsWarning, isInfo: row.IsInfo, isRaw: row.IsRaw,
                    eventId: row.EventId));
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
                    stamp.AgeText,
                    stamp.ProvenanceLabel + " · " + source.DisplayName(),
                    stamp.ReportedAt,
                    stamp.IngestLagMinutes is { } lag
                        ? Format("Car.Info.IngestLag", "Portal ingest lag {0} min", lag)
                        : null,
                    isWarning: CarFreshness.HasOldData(
                        stamp.ReportedAt, now, details?.IsCharging ?? false),
                    eventId: stamp.EventId));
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
                        isPrivate: true, isWarning: true));
                }
            }
        }

        if (freshnessRows.Count > 0)
        {
            sections.Add(new CarInfoSection("timestamp-details",
                text("Car.Info.ReadingFreshness", "Reading Freshness"), "Service",
                freshnessRows));
        }

        return sections;
    }

    /// <summary>
    /// The one data-feature switch each specification category follows, matching the catalogue
    /// the reader sees in Settings. Null means reference material with no switch of its own.
    /// </summary>
    public static AppFeature? FeatureFor(SpecificationCategory category) => category switch
    {
        SpecificationCategory.Identity or SpecificationCategory.Powertrain
            or SpecificationCategory.Exterior or SpecificationCategory.Interior
            => AppFeature.VehicleIdentity,
        SpecificationCategory.Parking => AppFeature.VehicleLocation,
        SpecificationCategory.Openings => AppFeature.ExteriorStatus,
        SpecificationCategory.Tyres => AppFeature.TyreAndWarnings,
        SpecificationCategory.Fluids or SpecificationCategory.Lighting
            or SpecificationCategory.Service => AppFeature.VehicleHealth,
        SpecificationCategory.Connectivity => AppFeature.ConnectivityDiagnostics,
        SpecificationCategory.Ota => AppFeature.SoftwareUpdates,
        _ => null
    };

    /// <summary>The feature switch for a detail card that is outside a catalogue category.</summary>
    private static AppFeature? FeatureForCard(string id) => id switch
    {
        "climate" => AppFeature.ClimateStatus,
        "weather" => AppFeature.VehicleWeather,
        "brakes" => AppFeature.VehicleHealth,
        "saved-charge-locations" => AppFeature.ChargeLocations,
        "air-quality" => AppFeature.AirQuality,
        "battery-diagnostics" => AppFeature.BatteryDiagnostics,
        "software" => AppFeature.SoftwareUpdates,
        _ => null
    };

    /// <summary>
    /// Builds the Car control cards from the shared authority's answers. A command is offered only
    /// when its provider capability is admitted; a feature switch, sign-in state, missing host or
    /// authority block turns it into a disabled button with the reason to read, never a bypass.
    /// </summary>
    public static IReadOnlyList<CarCommandCard> BuildCommands(
        CarCommandContext? context,
        Func<string, string, string> text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (context is null)
        {
            return [];
        }

        var cards = new List<CarCommandCard>();
        var empty = new Dictionary<string, string>(StringComparer.Ordinal);
        bool Feature(AppFeature feature) => context.EnabledFeatures.Contains(feature);

        bool Supported(CommandCase command) =>
            context.Commands.TryGetValue(command, out var availability)
            && availability.CapabilitySupported;

        CarCommandAction? Action(CommandCase command, string label, int? scheduleMinutes = null)
        {
            if (!Supported(command) || context.Commands[command] is not { } availability)
            {
                return null;
            }

            var feature = CommandFeature.For(command);
            var featureEnabled = feature is not { } required || Feature(required);
            var enabled = featureEnabled && context.SignedIn && context.HostAvailable
                && availability.Available;
            var reason = !featureEnabled
                ? text("Car.Command.FeatureOff", "Switched off in Settings")
                : !context.SignedIn
                    ? text("Car.Command.SignedOut", "Sign in to send this command")
                    : !context.HostAvailable
                        ? text("Car.Command.HostMissing",
                            "Remote commands aren't connected in this session. Nothing was sent.")
                        : availability.Available
                            ? null
                            : availability.Reason ?? text("Car.Command.Unavailable",
                                "This command is not available right now");
            var parameters = scheduleMinutes is { } minutes
                ? new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["minutes"] = minutes.ToString(CultureInfo.InvariantCulture)
                }
                : empty;
            return new CarCommandAction(command, label, enabled, reason, parameters);
        }

        string? Note(IReadOnlyList<CarCommandAction> actions)
        {
            if (!context.HostAvailable)
            {
                return text("Car.Command.HostMissing",
                    "Remote commands aren't connected in this session. Nothing was sent.");
            }

            if (!context.SignedIn)
            {
                return text("Car.Command.SignedOut", "Sign in to send this command");
            }

            var reasons = actions
                .Where(action => !action.IsEnabled && !string.IsNullOrWhiteSpace(action.Reason))
                .Select(action => action.Reason!)
                .Distinct(StringComparer.CurrentCulture)
                .ToArray();
            return reasons.Length == 0 ? null : string.Join(" ", reasons);
        }

        string? NoActionNote(AppFeature feature) =>
            Feature(feature)
                ? text("Car.Command.NotSupported",
                    "This vehicle does not report remote commands for this section.")
                : null;

        // Locks, security and the tailgate -----------------------------------------------
        if (Feature(AppFeature.RemoteLocks))
        {
            var actions = new List<CarCommandAction>();
            void Add(CommandCase command, string label)
            {
                if (Action(command, label) is { } action)
                {
                    actions.Add(action);
                }
            }

            Add(CommandCase.Lock, text("Command.Lock", "Lock"));
            Add(CommandCase.Unlock, text("Command.Unlock", "Unlock"));
            if (context.VehicleIsVolvo)
            {
                Add(CommandCase.LockReducedGuard, text("Command.ReducedGuard", "Reduced guard"));
            }

            Add(CommandCase.UnlockTrunk, text("Command.UnlockTrunk", "Unlock trunk"));
            if (context.TailgateOpen == true)
            {
                Add(CommandCase.CloseTailgate, text("Command.CloseTailgate", "Close tailgate"));
            }
            else
            {
                Add(CommandCase.OpenTailgate, text("Command.OpenTailgate", "Open tailgate"));
            }

            var status = context.IsLocked switch
            {
                true => text("Car.Controls.Locked", "Locked"),
                false => text("Car.Controls.Unlocked", "Unlocked"),
                _ => text("Car.Controls.LockStateMissing", "Lock state not reported")
            };
            if (context.TailgateOpen is { } tailgate)
            {
                status += " · " + (tailgate
                    ? text("Car.Controls.TailgateOpen", "tailgate open")
                    : text("Car.Controls.TailgateClosed", "tailgate closed"));
            }

            if (actions.Count > 0 || context.IsLocked is not null || context.TailgateOpen is not null)
            {
                cards.Add(new CarCommandCard(
                    "controls-access",
                    text("Car.Controls.LocksTitle", "Locks & Security"),
                    status,
                    actions.Count == 0 ? NoActionNote(AppFeature.RemoteLocks) : Note(actions),
                    actions));
            }
        }

        // Windows and locate --------------------------------------------------------------
        var showWindows = Feature(AppFeature.RemoteWindows);
        var showLocate = Feature(AppFeature.RemoteHonkFlash);
        if (showWindows || showLocate)
        {
            var actions = new List<CarCommandAction>();
            void Add(CommandCase command, string label)
            {
                if (Action(command, label) is { } action)
                {
                    actions.Add(action);
                }
            }

            if (showWindows)
            {
                Add(CommandCase.CloseWindows, text("Command.CloseWindows", "Close windows"));
                Add(CommandCase.OpenWindows, text("Command.OpenWindows", "Vent windows"));
            }

            if (showLocate)
            {
                Add(CommandCase.FlashLights, text("Command.FlashLights", "Flash lights"));
                Add(CommandCase.HonkAndFlash, text("Command.HonkAndFlash", "Honk & flash"));
                Add(CommandCase.HonkHorn, text("Command.HonkHorn", "Honk horn"));
            }

            var title = showWindows && showLocate
                ? text("Car.Controls.WindowsLocateTitle", "Windows & Locate Vehicle")
                : showWindows
                    ? text("Car.Controls.WindowsTitle", "Windows Control")
                    : text("Car.Controls.LocateTitle", "Locate Vehicle");
            var status = showWindows
                ? context.WindowsOpen switch
                {
                    true => text("Car.Controls.WindowsOpen", "Windows open"),
                    false => text("Car.Controls.WindowsClosed", "Windows closed"),
                    _ => text("Car.Controls.WindowStateMissing", "Window state not reported")
                }
                : text("Car.Controls.LocateReady", "Flash the lights or sound the horn to find the car");
            var note = actions.Count > 0
                ? Note(actions)
                : NoActionNote(showWindows ? AppFeature.RemoteWindows : AppFeature.RemoteHonkFlash);
            if (actions.Count > 0 || context.WindowsOpen is not null || showLocate)
            {
                cards.Add(new CarCommandCard(
                    "controls-windows-locate", title, status, note, actions));
            }
        }

        // Vehicle software ----------------------------------------------------------------
        if (Feature(AppFeature.RemoteOta))
        {
            var actions = new List<CarCommandAction>();
            void Add(CommandCase command, string label, int? minutes = null)
            {
                if (Action(command, label, minutes) is { } action)
                {
                    actions.Add(action);
                }
            }

            Add(CommandCase.InstallOtaNow, text("Command.InstallOtaNow", "Install update now"));
            Add(CommandCase.CancelOta, text("Command.CancelOta", "Cancel scheduled install"));
            Add(CommandCase.ScheduleOta,
                string.Format(CultureInfo.CurrentCulture,
                    text("Car.Controls.ScheduleIn", "Schedule in {0} h"), 2), 120);
            Add(CommandCase.ScheduleOta,
                string.Format(CultureInfo.CurrentCulture,
                    text("Car.Controls.ScheduleIn", "Schedule in {0} h"), 8), 480);
            Add(CommandCase.ScheduleOta,
                string.Format(CultureInfo.CurrentCulture,
                    text("Car.Controls.ScheduleIn", "Schedule in {0} h"), 12), 720);

            var status = context.SoftwareState is { Length: > 0 } state
                ? string.IsNullOrWhiteSpace(context.SoftwareVersion)
                    ? state
                    : $"{state} · {context.SoftwareVersion}"
                : text("Car.Controls.SoftwareMissing", "Software status not reported");
            if (actions.Count > 0 || context.SoftwareState is not null)
            {
                cards.Add(new CarCommandCard(
                    "controls-ota",
                    text("Car.Controls.SoftwareTitle", "Vehicle Software & OTA"),
                    status,
                    actions.Count == 0 ? NoActionNote(AppFeature.RemoteOta) : Note(actions),
                    actions));
            }
        }

        return cards;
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
        var values = rows.Where(row => row.HasValue).ToArray();
        if (values.Length == 0)
        {
            return string.Empty;
        }

        if (values.Any(row => row.NeedsTyreAttention))
        {
            return CarPage.Text("Car.Info.TyreWarning", "Pressure warning");
        }

        var inferred = values.Any(row => row.TyreSensor == CarTyreSensor.Inferred)
            && !values.Any(row => row.TyreSensor == CarTyreSensor.Measured);
        if (inferred)
        {
            return CarPage.Text("Car.Info.TyreNoWarnings", "No warnings reported");
        }

        var measurements = values.Any(row => row.TyreSensor == CarTyreSensor.Measured
            || (row.TyreSensor == CarTyreSensor.Unknown
                && row.Value!.Any(character => char.IsDigit(character))));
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

        var open = reported.Count(row => row.OpeningState is
            DomainOpeningState.Open or DomainOpeningState.Ajar
            || (row.OpeningState == DomainOpeningState.Unknown
                && (row.Value!.StartsWith("Open", StringComparison.OrdinalIgnoreCase)
                    || row.Value!.StartsWith("Ajar", StringComparison.OrdinalIgnoreCase))));
        if (open > 0)
        {
            return string.Format(CultureInfo.CurrentCulture,
                CarPage.Text("Car.Info.OpeningsOpen", "{0} open"), open);
        }

        var locked = reported
            .Where(row => row.Key!.EndsWith("Door", StringComparison.Ordinal)
                || string.Equals(row.Key, "tailgate", StringComparison.Ordinal))
            .Select(row => row.LockedState)
            .Where(state => state is not null)
            .Select(state => state!.Value)
            .ToArray();
        if (locked.Any(state => !state))
        {
            return CarPage.Text("Car.Info.OpeningsClosedUnlocked", "All closed · Unlocked");
        }

        return locked.Any(state => state)
            ? CarPage.Text("Car.Info.OpeningsClosedLocked", "All closed & locked")
            : CarPage.Text("Car.Info.OpeningsClosed", "All closed");
    }

    /// <summary>A provider word such as LEFT becomes the reader-facing side, not a raw token.</summary>
    private static string? SteeringOrientation(string? raw, Func<string, string, string> text)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var value = raw.Trim();
        var upper = value.ToUpperInvariant();
        return upper == "LEFT" || upper.Contains("LHD", StringComparison.Ordinal)
            ? text("Car.Info.SteeringLeft", "Left-hand drive")
            : upper == "RIGHT" || upper.Contains("RHD", StringComparison.Ordinal)
                ? text("Car.Info.SteeringRight", "Right-hand drive")
                : value;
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
