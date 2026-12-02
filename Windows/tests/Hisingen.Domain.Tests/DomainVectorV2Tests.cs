using System.Text.Json;
using Hisingen.Domain;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Domain.Tests;

/// <summary>Runs the second set of cross-platform vectors shared with the Swift harness.</summary>
[TestClass]
public sealed class DomainVectorV2Tests
{
    [TestMethod]
    public void MatchesSharedDomainV2Vectors()
    {
        using var document = JsonDocument.Parse(File.ReadAllText(FixturePath()));
        var now = DateTimeOffset.FromUnixTimeSeconds(document.RootElement.GetProperty("epoch").GetInt64());
        var checkedCases = 0;
        var unknownGroups = new List<string>();

        foreach (var item in document.RootElement.GetProperty("cases").EnumerateArray())
        {
            var group = RequiredText(item, "group");
            var name = RequiredText(item, "name");
            var input = item.GetProperty("input");
            var expected = item.GetProperty("expected");

            switch (group)
            {
                case "charging-state":
                    ExpectText(DomainChargingStateMapping.FromRaw(OptionalText(input, "raw")).ToString(), expected, name);
                    break;

                case "charging-active":
                    ExpectBool(Enum.Parse<DomainChargingState>(RequiredText(input, "state")).IsActivelyCharging(), expected, name);
                    break;

                case "charging-completion":
                    {
                        var completion = Completion(input, now);
                        switch (RequiredText(input, "field"))
                        {
                            case "remainingMinutes":
                                ExpectNumber(completion.RemainingMinutes, expected, name);
                                break;
                            case "isComplete":
                                ExpectBool(completion.IsComplete, expected, name);
                                break;
                            case "estimateIsTargetBased":
                                ExpectBool(completion.EstimateIsTargetBased, expected, name);
                                break;
                            case "hasOldData":
                                ExpectBool(completion.HasOldData, expected, name);
                                break;
                            case "isStale":
                                ExpectBool(completion.IsStale, expected, name);
                                break;
                            case "hasFreshReading":
                                ExpectBool(completion.HasFreshReading, expected, name);
                                break;
                            case "estimatedCompletion":
                                ExpectEpoch(completion.EstimatedCompletion, expected, name);
                                break;
                            default:
                                Assert.Fail($"Unknown charging-completion field {RequiredText(input, "field")}.");
                                break;
                        }

                        break;
                    }

                case "readiness":
                    ExpectText(ReadinessStatusFor(input, now)?.ToString(), expected, name, "status");
                    break;

                case "schedule-validation":
                    {
                        var kind = Enum.Parse<ScheduleKind>(RequiredText(input, "kind"));
                        var expectedKind = Enum.TryParse(OptionalText(input, "expectedKind"), out ScheduleKind wanted)
                            ? wanted
                            : kind;
                        var schedule = new VehicleScheduleInput(
                            kind,
                            StartHourOrInvalid(input),
                            OptionalInt(input, "startMinute") ?? 30,
                            OptionalInt(input, "endHour"),
                            OptionalInt(input, "endMinute"),
                            Integer(input, "weekdayCount", 0),
                            OptionalInt(input, "index"));
                        ExpectText(VehicleScheduleValidation.Validate(schedule, expectedKind).ToString(), expected, name);
                        break;
                    }

                case "battery-health-range":
                    {
                        var state = new VehicleHealthState(
                            Enum.Parse<VehiclePowertrain>(RequiredText(input, "powertrain")),
                            Enum.Parse<VehicleHealthModel>(RequiredText(input, "model")),
                            OptionalDouble(input, "battery"),
                            OptionalDouble(input, "range"),
                            OptionalDouble(input, "capacity"),
                            now,
                            OptionalText(input, "modelYear"));
                        var specification = new VehicleSpecificationOverride(
                            OptionalDouble(input, "overrideCapacity"),
                            OptionalDouble(input, "overrideWltp"));
                        ExpectHealth(BatteryHealthEstimator.Estimate(state, specification), expected, name);
                        break;
                    }

                case "battery-health-session":
                    {
                        var session = new BatteryHealthSession(
                            Instant(input, "startAt", now),
                            OptionalInstant(input, "endAt", now),
                            input.GetProperty("startSoc").GetDouble(),
                            OptionalDouble(input, "endSoc"),
                            input.GetProperty("energy").GetDouble(),
                            input.GetProperty("peakKw").GetDouble(),
                            Enum.Parse<ChargingSessionLifecycleState>(OptionalText(input, "lifecycle") ?? "Completed"),
                            Enum.Parse<ChargingSessionEnergySource>(OptionalText(input, "source") ?? "ObservedPowerIntegration"),
                            Enum.Parse<ChargingSessionConfidence>(OptionalText(input, "confidence") ?? "High"));
                        var estimate = BatteryHealthEstimator.EstimateFromChargingSession(
                            session,
                            input.GetProperty("reference").GetDouble(),
                            OptionalInstant(input, "recordedAt", now));
                        ExpectHealth(estimate, expected, name);
                        break;
                    }

                case "battery-health-fusion":
                    {
                        var records = input.TryGetProperty("records", out var entries) && entries.ValueKind == JsonValueKind.Array
                            ? entries.EnumerateArray().Select((record, index) => new BatteryHealthRecord(
                                index,
                                Instant(record, "at", now),
                                record.GetProperty("soh").GetDouble())).ToArray()
                            : Array.Empty<BatteryHealthRecord>();
                        var op = RequiredText(input, "op");
                        double? actual = op switch
                        {
                            "fused" => BatteryHealthEstimator.FusedSoH(
                                OptionalDouble(input, "range"),
                                OptionalDouble(input, "session"),
                                input.TryGetProperty("tolerance", out var tolerance) ? tolerance.GetDouble() : 5),
                            "median" => BatteryHealthEstimator.StableMedianSoH(records, Integer(input, "limit", 3)),
                            _ => throw new InvalidDataException($"Unknown battery-health-fusion operation {op}.")
                        };
                        ExpectNumber(actual, expected, name);
                        break;
                    }

                case "cost-split":
                    {
                        var policy = new ElectricityRatePolicy(
                            Enum.Parse<ElectricityRateMode>(RequiredText(input, "mode")),
                            input.GetProperty("markup").GetDouble(),
                            input.GetProperty("other").GetDouble(),
                            input.GetProperty("includesVat").GetBoolean());
                        var sessions = input.GetProperty("sessions").EnumerateArray().Select(PricedSession).ToArray();
                        var split = ChargingCostSplit.Resolve(
                            sessions,
                            policy,
                            input.GetProperty("fallbackPrice").GetDouble(),
                            RequiredText(input, "defaultCurrency"));
                        if (IsNull(expected))
                        {
                            Assert.IsNull(split, name);
                            break;
                        }

                        Assert.IsNotNull(split, name);
                        var value = split!;
                        ExpectText(value.Currency, expected.GetProperty("currency"), name);
                        ExpectNumber(value.Home.Amount, expected.GetProperty("home"), name);
                        ExpectNumber(value.PublicCharging.Amount, expected.GetProperty("public"), name);
                        ExpectNumber(value.TotalAmount, expected.GetProperty("total"), name);
                        ExpectNumber(value.TotalEnergyKwh, expected.GetProperty("energy"), name);
                        ExpectInteger(value.TotalSessionCount, expected.GetProperty("count"), name);
                        ExpectInteger(value.FallbackSessions, expected.GetProperty("fallback"), name);
                        break;
                    }

                case "planner-energy":
                    {
                        var op = RequiredText(input, "op");
                        if (op == "needed")
                        {
                            ExpectNumber(ChargingPlannerSupport.NeededEnergyKwh(
                                OptionalDouble(input, "battery"),
                                OptionalInt(input, "target"),
                                input.GetProperty("capacity").GetDouble()), expected, name);
                        }
                        else if (op == "power")
                        {
                            ExpectNumber(ChargingPlannerSupport.PowerKw(
                                OptionalInt(input, "liveWatts"),
                                TryBool(input, "isCharging"),
                                input.GetProperty("configured").GetDouble()), expected, name);
                        }
                        else
                        {
                            Assert.Fail($"Unknown planner-energy operation {op}.");
                        }

                        break;
                    }

                case "planner-zone":
                    ExpectText(ChargingPlannerSupport.SuggestedZone(input.GetProperty("latitude").GetDouble()).ToString(),
                        expected, name);
                    break;

                case "planner-price":
                    {
                        var prices = Slots(input, now);
                        var op = RequiredText(input, "op");
                        if (op == "current")
                        {
                            ExpectNumber(ChargingPlanner.CurrentPrice(prices, Instant(input, "at", now)), expected, name);
                        }
                        else if (op == "horizon")
                        {
                            ExpectEpoch(ChargingPlanner.DataHorizonEnd(prices), expected, name);
                        }
                        else
                        {
                            Assert.Fail($"Unknown planner-price operation {op}.");
                        }

                        break;
                    }

                case "planner-window":
                    {
                        var granularity = input.TryGetProperty("granularitySeconds", out var seconds)
                            && seconds.ValueKind == JsonValueKind.Number
                                ? (TimeSpan?)TimeSpan.FromSeconds(seconds.GetDouble())
                                : null;
                        var window = ChargingPlanner.CheapestWindow(
                            Slots(input, now),
                            Instant(input, "now", now),
                            input.GetProperty("energy").GetDouble(),
                            input.GetProperty("power").GetDouble(),
                            granularity);
                        if (IsNull(expected))
                        {
                            Assert.IsNull(window, name);
                            break;
                        }

                        Assert.IsNotNull(window, name);
                        var value = window!.Value;
                        ExpectNumber((value.Start - now).TotalSeconds, expected.GetProperty("startOffset"), name);
                        ExpectNumber((value.End - now).TotalSeconds, expected.GetProperty("endOffset"), name);
                        ExpectNumber(value.Hours, expected.GetProperty("hours"), name);
                        ExpectNumber(value.AveragePrice, expected.GetProperty("average"), name);
                        ExpectNumber(value.CurrentPrice, expected.GetProperty("current"), name);
                        ExpectNumber(value.Savings, expected.GetProperty("savings"), name);
                        break;
                    }

                case "history-period-days":
                    ExpectInteger(Enum.Parse<HistoryPeriod>(RequiredText(input, "period")).Days(), expected, name);
                    break;

                case "history-period-key":
                    ExpectText(Enum.Parse<HistoryPeriod>(RequiredText(input, "period")).Key(
                        Instant(input, "now", now),
                        OptionalInstant(input, "start", now),
                        OptionalInstant(input, "end", now)), expected, name);
                    break;

                case "history-range":
                    {
                        var period = Enum.Parse<HistoryPeriod>(RequiredText(input, "period"));
                        ExpectBool(period.Range(Instant(input, "now", now)).Contains(Instant(input, "instant", now)),
                            expected, name);
                        break;
                    }

                case "history-group":
                    {
                        var op = RequiredText(input, "op");
                        if (op == "forSection")
                        {
                            ExpectText(HistoryGroupExtensions.ForSection(RequiredText(input, "section"))?.ToString(),
                                expected, name);
                        }
                        else if (op == "contains")
                        {
                            ExpectBool(Enum.Parse<HistoryGroup>(RequiredText(input, "group"))
                                .Contains(RequiredText(input, "section")), expected, name);
                        }
                        else
                        {
                            Assert.Fail($"Unknown history-group operation {op}.");
                        }

                        break;
                    }

                case "report-period":
                    {
                        var cadence = Enum.Parse<ReportCadence>(RequiredText(input, "cadence"));
                        var date = Instant(input, "date", now);
                        var firstDay = (DayOfWeek)Integer(input, "firstDayOfWeek", 1);
                        var op = RequiredText(input, "op");
                        var period = op switch
                        {
                            // The shared vectors are written in UTC, so read them in UTC rather than the machine's zone.
                            "periodContaining" => cadence.PeriodContaining(date, firstDay, TimeZoneInfo.Utc),
                            "completedPeriodEndingAt" => cadence.CompletedPeriodEndingAt(date, firstDay, TimeZoneInfo.Utc),
                            _ => throw new InvalidDataException($"Unknown report-period operation {op}.")
                        };
                        ExpectNumber((period.Start - now).TotalSeconds, expected.GetProperty("startOffset"), name);
                        ExpectNumber((period.End - now).TotalSeconds, expected.GetProperty("endOffset"), name);
                        break;
                    }

                case "tab-id":
                    {
                        var id = RequiredText(input, "id");
                        var op = RequiredText(input, "op");
                        if (op == "canonical")
                        {
                            var resolved = TabCatalog.Resolve(id)
                                ?? throw new InvalidDataException($"Unknown tab id {id}.");
                            ExpectText(TabCatalog.Id(TabCatalog.Canonical(resolved)), expected, name);
                        }
                        else if (op == "resolve")
                        {
                            ExpectText(TabCatalog.Resolve(id) is { } resolvedId ? TabCatalog.Id(resolvedId) : null, expected, name);
                        }
                        else if (op == "isRetired")
                        {
                            ExpectBool(TabCatalog.IsRetired(TabCatalog.Resolve(id)!.Value), expected, name);
                        }
                        else
                        {
                            Assert.Fail($"Unknown tab-id operation {op}.");
                        }

                        break;
                    }

                case "tab-availability":
                    {
                        var rawId = RequiredText(input, "id");
                        var tabItem = TabCatalog.Resolve(rawId)
                            ?? throw new InvalidDataException($"Unknown tab id {rawId}.");
                        var mode = TabAvailability.Evaluate(
                            tabItem,
                            input.GetProperty("feature").GetBoolean(),
                            input.GetProperty("capability").GetBoolean(),
                            input.GetProperty("signedIn").GetBoolean(),
                            Enum.Parse<PlacementMode>(RequiredText(input, "placement")));
                        ExpectText(mode.ToString(), expected, name);
                        break;
                    }

                case "tab-view":
                    {
                        var viewRawId = RequiredText(input, "id");
                        var viewItem = TabCatalog.Resolve(viewRawId)
                            ?? throw new InvalidDataException($"Unknown tab id {viewRawId}.");
                        var view = CardViewSupport.DefaultType(
                            viewItem,
                            ParseTab(RequiredText(input, "tab")));
                        ExpectText(view.ToString(), expected, name);
                        break;
                    }

                case "tab-composition":
                    {
                        var composition = TabComposition.FromJson(RequiredText(input, "json"));
                        var tab = ParseTab(RequiredText(input, "tab"));
                        var op = RequiredText(input, "op");
                        if (op == "items")
                        {
                            ExpectValues(composition.Items(tab).Select(TabCatalog.Id), expected, name);
                        }
                        else if (op == "isHidden")
                        {
                            var hiddenRaw = RequiredText(input, "item");
                            var hiddenItem = TabCatalog.Resolve(hiddenRaw)
                                ?? throw new InvalidDataException($"Unknown tab id {hiddenRaw}.");
                            ExpectBool(composition.IsHidden(hiddenItem, tab), expected, name);
                        }
                        else if (op == "visibleTabs")
                        {
                            ExpectValues(composition.VisibleTabs().Select(reference => reference.StorageKey), expected, name);
                        }
                        else
                        {
                            Assert.Fail($"Unknown tab-composition operation {op}.");
                        }

                        break;
                    }

                default:
                    unknownGroups.Add(group);
                    break;
            }

            checkedCases++;
        }

        Assert.AreEqual(89, checkedCases);
        Assert.AreEqual(0, unknownGroups.Count, string.Join(", ", unknownGroups));
    }

    private static string FixturePath()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var source = Path.Combine(directory.FullName, "Shared", "Fixtures", "domain-calculations-v2.json");
            if (File.Exists(source))
            {
                return source;
            }

            var copied = Path.Combine(directory.FullName, "Fixtures", "domain-calculations-v2.json");
            if (File.Exists(copied))
            {
                return copied;
            }

            directory = directory.Parent;
        }

        throw new FileNotFoundException("Shared domain vector fixture v2 was not found.", "domain-calculations-v2.json");
    }

    private static string RequiredText(JsonElement element, string name) =>
        element.GetProperty(name).GetString() ?? throw new InvalidDataException($"Missing {name}.");

    private static string? OptionalText(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null
            ? value.GetString()
            : null;

    private static int StartHourOrInvalid(JsonElement element)
    {
        // An explicit JSON null is a reported-but-invalid start, matching the Swift harness and
        // the shared fixture; a missing key keeps the shipped 07:30 default.
        if (element.TryGetProperty("startHour", out var value) && value.ValueKind == JsonValueKind.Null)
        {
            return -1;
        }

        return OptionalInt(element, "startHour") ?? 7;
    }

    private static int? OptionalInt(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null
            ? value.GetInt32()
            : null;

    private static double? OptionalDouble(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null
            ? value.GetDouble()
            : null;

    private static int Integer(JsonElement element, string name, int fallback) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number
            ? value.GetInt32()
            : fallback;

    private static bool TryBool(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    private static bool? OptionalBool(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null
            ? value.GetBoolean()
            : null;

    private static DateTimeOffset Instant(JsonElement element, string name, DateTimeOffset now) =>
        now.AddSeconds(OptionalDouble(element, name) ?? 0);

    private static DateTimeOffset? OptionalInstant(JsonElement element, string name, DateTimeOffset now)
    {
        var offset = OptionalDouble(element, name);
        return offset is { } seconds ? now.AddSeconds(seconds) : null;
    }

    private static ChargingCompletion Completion(JsonElement input, DateTimeOffset now)
    {
        var fields = new ChargingCompletionInputs(
            Enum.Parse<DomainChargingState>(RequiredText(input, "state")),
            OptionalInt(input, "target"),
            OptionalInt(input, "diagnostics"),
            OptionalInt(input, "full"),
            OptionalDouble(input, "battery"),
            OptionalInt(input, "chargeTarget"),
            OptionalInstant(input, "chargingAt", now),
            OptionalInstant(input, "vehicleAt", now),
            Instant(input, "fetchedAt", now),
            TryBool(input, "isCached"));
        return new ChargingCompletion(fields, now);
    }

    private static ReadinessStatus? ReadinessStatusFor(JsonElement input, DateTimeOffset now)
    {
        var openings = input.TryGetProperty("openings", out var values) && values.ValueKind == JsonValueKind.Array
            ? values.EnumerateArray().Select(item => (DomainOpeningState)item.GetInt32()).ToArray()
            : null;
        var fields = new VehicleReadinessInputs(
            TryBool(input, "hasElectricRange"),
            TryBool(input, "hasFuelRange"),
            OptionalDouble(input, "battery"),
            OptionalDouble(input, "fuel"),
            OptionalBool(input, "locked"),
            openings,
            StringsOrNull(input, "reportedWarnings"),
            StringsOrNull(input, "warnings"),
            Integer(input, "lowBatteryThreshold", 15),
            TryBool(input, "isCached"),
            OptionalInstant(input, "batteryAt", now),
            OptionalInstant(input, "fuelAt", now),
            OptionalInstant(input, "locksAt", now),
            OptionalInstant(input, "openingsAt", now),
            OptionalInstant(input, "healthAt", now),
            now);
        var checks = VehicleReadiness.Checks(fields);
        var id = RequiredText(input, "id");
        var match = checks.FirstOrDefault(check => check.Id == id);
        return checks.Any(check => check.Id == id) ? match.Status : null;
    }

    private static IReadOnlyList<string>? StringsOrNull(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Array
            ? value.EnumerateArray().Select(item => item.GetString()!).ToArray()
            : null;

    private static PricedChargingSession PricedSession(JsonElement item) => new(
        RequiredText(item, "id"),
        Enum.Parse<ChargingSessionPlace>(RequiredText(item, "place")),
        item.GetProperty("energy").GetDouble(),
        OptionalDouble(item, "wallboxCost"),
        TryBool(item, "hasWallbox"),
        OptionalDouble(item, "spotCost"),
        OptionalDouble(item, "storedCost"),
        OptionalDouble(item, "tariff"),
        OptionalText(item, "currency"));

    private static PlannerPriceSlot[] Slots(JsonElement input, DateTimeOffset now) =>
        input.GetProperty("slots").EnumerateArray().Select(slot =>
        {
            var row = slot.EnumerateArray().ToArray();
            var start = now.AddSeconds(row[0].GetDouble());
            return new PlannerPriceSlot(start, start.AddSeconds(row[1].GetDouble()), row[2].GetDouble());
        }).ToArray();

    private static TabRef ParseTab(string raw)
    {
        if (raw.StartsWith("custom:", StringComparison.Ordinal))
        {
            return TabRef.Custom(raw["custom:".Length..]);
        }

        var builtIn = BuiltInTabs.All.FirstOrDefault(tab =>
            string.Equals(BuiltInTabs.Id(tab), raw, StringComparison.Ordinal));
        return builtIn is { } tab ? TabRef.Of(tab)
            : throw new InvalidDataException($"Unknown tab {raw}.");
    }

    private static bool IsNull(JsonElement expected) =>
        expected.ValueKind == JsonValueKind.Object
        && expected.TryGetProperty("isNull", out var flag)
        && flag.ValueKind == JsonValueKind.True;

    private static void ExpectNumber(double? actual, JsonElement expected, string name)
    {
        if (IsNull(expected))
        {
            Assert.IsNull(actual, name);
            return;
        }

        Assert.IsNotNull(actual, name);
        var wanted = expected.ValueKind == JsonValueKind.Object
            ? expected.GetProperty("value").GetDouble()
            : expected.GetDouble();
        Assert.AreEqual(wanted, actual!.Value, 1e-9, name);
    }

    private static void ExpectInteger(int? actual, JsonElement expected, string name) =>
        ExpectNumber(actual is { } number ? number : null, expected, name);

    private static void ExpectBool(bool? actual, JsonElement expected, string name)
    {
        if (IsNull(expected))
        {
            Assert.IsNull(actual, name);
            return;
        }

        Assert.IsNotNull(actual, name);
        var wanted = expected.ValueKind == JsonValueKind.Object
            ? expected.GetProperty("bool").GetBoolean()
            : expected.GetBoolean();
        Assert.AreEqual(wanted, actual!.Value, name);
    }

    private static void ExpectText(string? actual, JsonElement expected, string name, string key = "value")
    {
        if (IsNull(expected))
        {
            Assert.IsNull(actual, name);
            return;
        }

        var wanted = expected.ValueKind == JsonValueKind.Object
            ? expected.GetProperty(key).GetString()
            : expected.GetString();
        Assert.AreEqual(wanted, actual, name);
    }

    private static void ExpectEpoch(DateTimeOffset? actual, JsonElement expected, string name)
    {
        if (IsNull(expected))
        {
            Assert.IsNull(actual, name);
            return;
        }

        Assert.IsNotNull(actual, name);
        Assert.AreEqual(expected.GetProperty("epoch").GetInt64(), actual!.Value.ToUnixTimeSeconds(), name);
    }

    private static void ExpectValues(IEnumerable<string> actual, JsonElement expected, string name)
    {
        var wanted = expected.GetProperty("values").EnumerateArray().Select(item => item.GetString()!).ToArray();
        CollectionAssert.AreEqual(wanted, actual.ToArray(), name);
    }

    private static void ExpectHealth(BatteryHealthEstimate? estimate, JsonElement expected, string name)
    {
        if (IsNull(expected))
        {
            Assert.IsNull(estimate, name);
            return;
        }

        Assert.IsNotNull(estimate, name);
        var value = estimate!;
        ExpectNumber(value.StateOfHealthPercent, expected.GetProperty("soh"), name);
        ExpectNumber(value.RawStateOfHealthPercent, expected.GetProperty("raw"), name);
        ExpectNumber(value.DegradationPercent, expected.GetProperty("degradation"), name);
        ExpectNumber(value.EstimatedUsableCapacityKwh, expected.GetProperty("usable"), name);
        ExpectNumber(value.ReferenceUsableCapacityKwh, expected.GetProperty("reference"), name);
        if (expected.TryGetProperty("method", out var method))
        {
            ExpectText(value.Method, method, name);
        }
    }
}
