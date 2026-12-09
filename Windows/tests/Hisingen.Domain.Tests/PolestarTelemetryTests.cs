using System.Text;
using System.Text.Json;
using Hisingen.Domain;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Domain.Tests;

/// <summary>Pins the pure Polestar decoders: modes, provenance, bounded frames and quota state.</summary>
[TestClass]
public sealed class PolestarTelemetryTests
{
    private const string CarJson = """
        {
          "data": {
            "getConsumerCarsV2": [
              {
                "vin": "YS2E2XAA7N0001234",
                "internalVehicleIdentifier": "1234567890",
                "modelName": "Polestar 2",
                "modelYear": 2023,
                "registrationNo": "ABC123",
                "pno34": "1234567890123456789012345",
                "structureWeek": "202245"
              },
              {
                "vin": "YS2E2XAA7N0005678",
                "modelName": null,
                "registrationNo": 17
              }
            ]
          }
        }
        """;

    private static JsonElement Root(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    [TestMethod]
    public void ConsumerModeMarksGraphQLFieldsObserved()
    {
        var decoder = PolestarTelemetry.Decoder(PolestarTelemetryMode.Consumer, TelemetryChannel.ConsumerGraphQL);
        var car = PolestarTelemetry.DecodeConsumerCars(Root(CarJson), decoder)[0];

        Assert.IsTrue(car.Vin.IsObserved);
        Assert.AreEqual("YS2E2XAA7N0001234", car.Vin.Value!);
        Assert.IsTrue(car.ModelName.IsObserved);
        Assert.AreEqual("Polestar 2", car.ModelName.Value!);
        Assert.IsTrue(car.InternalVehicleIdentifier.IsObserved);
        Assert.IsTrue(car.RegistrationNo.IsObserved);
        Assert.IsTrue(car.Pno34.IsObserved);
        // StringOrInt fields are decoded to text regardless of the wire's number/string shape.
        Assert.IsTrue(car.ModelYear.IsObserved);
        Assert.AreEqual("2023", car.ModelYear.Value!);
        Assert.IsTrue(car.StructureWeek.IsObserved);
        Assert.AreEqual("202245", car.StructureWeek.Value!);
    }

    [TestMethod]
    public void DataPortalModeMarksPortalObservedAndConsumerOverlayCached()
    {
        Assert.AreEqual(
            ReadingProvenance.Observed,
            PolestarTelemetry.ProvenanceFor(PolestarTelemetryMode.DataPortal, TelemetryChannel.DataPortal));
        Assert.AreEqual(
            ReadingProvenance.Cached,
            PolestarTelemetry.ProvenanceFor(PolestarTelemetryMode.DataPortal, TelemetryChannel.ConsumerGraphQL));
        Assert.AreEqual(
            ReadingProvenance.Cached,
            PolestarTelemetry.ProvenanceFor(PolestarTelemetryMode.DataPortal, TelemetryChannel.ConsumerGrpc));

        var portal = PolestarTelemetry.Decoder(PolestarTelemetryMode.DataPortal, TelemetryChannel.DataPortal);
        var car = PolestarTelemetry.DecodeConsumerCars(Root(CarJson), portal)[0];
        Assert.IsTrue(car.Vin.IsObserved);

        var overlay = PolestarTelemetry.Decoder(PolestarTelemetryMode.DataPortal, TelemetryChannel.FallbackOverlay);
        var overlayCar = PolestarTelemetry.DecodeConsumerCars(Root(CarJson), overlay)[0];
        Assert.IsTrue(overlayCar.Vin.IsCached);
        Assert.IsFalse(overlayCar.Vin.IsObserved);
    }

    [TestMethod]
    public void AugmentedModeMarksPortalPrimaryAndConsumerFallbackCached()
    {
        Assert.AreEqual(
            ReadingProvenance.Observed,
            PolestarTelemetry.ProvenanceFor(PolestarTelemetryMode.Augmented, TelemetryChannel.DataPortal));
        Assert.AreEqual(
            ReadingProvenance.Cached,
            PolestarTelemetry.ProvenanceFor(PolestarTelemetryMode.Augmented, TelemetryChannel.ConsumerGraphQL));
        Assert.AreEqual(
            ReadingProvenance.Cached,
            PolestarTelemetry.ProvenanceFor(PolestarTelemetryMode.Augmented, TelemetryChannel.FallbackOverlay));

        var portal = PolestarTelemetry.Decoder(PolestarTelemetryMode.Augmented, TelemetryChannel.DataPortal);
        var consumer = PolestarTelemetry.Decoder(PolestarTelemetryMode.Augmented, TelemetryChannel.ConsumerGraphQL);
        Assert.AreEqual(ReadingProvenance.Observed,
            PolestarTelemetry.DecodeConsumerCars(Root(CarJson), portal)[0].Vin.Provenance);
        Assert.AreEqual(ReadingProvenance.Cached,
            PolestarTelemetry.DecodeConsumerCars(Root(CarJson), consumer)[0].Vin.Provenance);
    }

    [TestMethod]
    public void MissingNullAndUnknownFieldsAreUnavailableNotZeroOrFalse()
    {
        var decoder = PolestarTelemetry.Decoder(PolestarTelemetryMode.Consumer, TelemetryChannel.ConsumerGraphQL);
        using var document = JsonDocument.Parse("""
            {
              "missing": "ignored",
              "nullValue": null,
              "wrongKind": "not a number",
              "badBool": "true",
              "huge": 99999999999999999999,
              "notFinite": "NaN"
            }
            """);
        var root = document.RootElement;

        var missing = decoder.Int(root, "absent");
        Assert.IsFalse(missing.IsAvailable);
        Assert.AreEqual(ReadingProvenance.Unavailable, missing.Provenance);
        Assert.AreEqual(0, missing.Value, "A missing int must not silently become a plausible reading.");

        var nullValue = decoder.String(root, "nullValue");
        Assert.IsFalse(nullValue.IsAvailable);
        Assert.IsNull(nullValue.Value);

        var wrongKind = decoder.Int(root, "wrongKind");
        Assert.IsFalse(wrongKind.IsAvailable);
        Assert.AreEqual(0, wrongKind.Value, "An unknown field must not silently become 0.");

        var badBool = decoder.Bool(root, "badBool");
        Assert.IsFalse(badBool.IsAvailable);
        Assert.IsFalse(badBool.Value, "An unknown bool must not silently become false.");

        var huge = decoder.Int(root, "huge");
        Assert.IsFalse(huge.IsAvailable);
        Assert.AreEqual(0, huge.Value);

        var notFinite = decoder.Double(root, "notFinite");
        Assert.IsFalse(notFinite.IsAvailable);
        Assert.AreEqual(0d, notFinite.Value);

        var wrongParent = decoder.String(root.GetProperty("wrongKind"), "missing");
        Assert.IsFalse(wrongParent.IsAvailable);

        var car = PolestarTelemetry.DecodeConsumerCars(Root(CarJson), decoder)[1];
        Assert.IsFalse(car.ModelName.IsAvailable, "A null model name stays unavailable.");
        Assert.IsNull(car.ModelName.Value);
        Assert.IsFalse(car.RegistrationNo.IsAvailable, "A wrong-kind field stays unavailable.");
        Assert.IsNull(car.RegistrationNo.Value);
        Assert.IsFalse(car.ModelYear.IsAvailable, "A missing StringOrInt stays unavailable.");
        Assert.IsNull(car.ModelYear.Value);
    }

    [TestMethod]
    public void FlexibleIntAcceptsWireVariantsAndRejectsUnknownOnes()
    {
        var decoder = PolestarTelemetry.Decoder(PolestarTelemetryMode.Consumer, TelemetryChannel.ConsumerGraphQL);
        using var document = JsonDocument.Parse("""
            { "whole": 42, "rounded": 42.9, "text": "2023", "overflow": 1e30, "garbage": "many" }
            """);
        var root = document.RootElement;

        Assert.AreEqual(42, decoder.FlexibleInt(root, "whole").Value);
        Assert.AreEqual(42, decoder.FlexibleInt(root, "rounded").Value, "Truncate toward zero.");
        Assert.AreEqual(2023, decoder.FlexibleInt(root, "text").Value);
        Assert.IsFalse(decoder.FlexibleInt(root, "overflow").IsAvailable, "Out-of-range numbers stay unavailable.");
        Assert.IsFalse(decoder.FlexibleInt(root, "garbage").IsAvailable);
        Assert.AreEqual(0, decoder.FlexibleInt(root, "garbage").Value);
    }

    [TestMethod]
    public void DecodeConsumerCarsToleratesMissingOrInvalidPayload()
    {
        var decoder = PolestarTelemetry.Decoder(PolestarTelemetryMode.Consumer, TelemetryChannel.ConsumerGraphQL);

        Assert.AreEqual(0, PolestarTelemetry.DecodeConsumerCars(Root("{}"), decoder).Count);
        Assert.AreEqual(0, PolestarTelemetry.DecodeConsumerCars(Root("""{"errors":[{"message":"no"}]}"""), decoder).Count);
        Assert.AreEqual(0, PolestarTelemetry.DecodeConsumerCars(Root("""{"data":{"getConsumerCarsV2":null}}"""), decoder).Count);
        Assert.AreEqual(2, PolestarTelemetry.DecodeConsumerCars(Root(CarJson), decoder).Count);
    }

    [TestMethod]
    public void ValidUncompressedFrameReturnsMessageWithoutTrailer()
    {
        var result = GrpcFrameDecoder.Decode(Frame(0, 1, 2, 3, 4));

        Assert.AreEqual(GrpcFrameStatus.Success, result.Status);
        Assert.IsTrue(result.IsSuccess);
        CollectionAssert.AreEqual(new byte[] { 1, 2, 3, 4 }, result.Message);
        Assert.IsFalse(result.HasTrailer);
    }

    [TestMethod]
    public void TrailerFlaggedFrameReportsTrailerPresence()
    {
        var trailersOnly = GrpcFrameDecoder.Decode(Frame(GrpcFrameDecoder.TrailerFlag));
        Assert.AreEqual(GrpcFrameStatus.Success, trailersOnly.Status);
        Assert.AreEqual(0, trailersOnly.Message.Length, "A trailers-only frame carries no message.");
        Assert.IsTrue(trailersOnly.HasTrailer);

        var withTrailer = GrpcFrameDecoder.Decode(Frame(GrpcFrameDecoder.TrailerFlag, 7));
        Assert.IsTrue(withTrailer.IsSuccess);
        Assert.IsTrue(withTrailer.HasTrailer);
        CollectionAssert.AreEqual(new byte[] { 7 }, withTrailer.Message);
    }

    [TestMethod]
    public void CompressedFrameIsRejected()
    {
        var result = GrpcFrameDecoder.Decode(Frame(GrpcFrameDecoder.CompressedFlag, 1, 2, 3));

        Assert.AreEqual(GrpcFrameStatus.Compressed, result.Status);
        Assert.IsFalse(result.IsSuccess);
        Assert.AreEqual(0, result.Message.Length);
    }

    [TestMethod]
    public void OversizedFrameIsRejectedBeforeItsBodyIsNeeded()
    {
        // Only the prefix is supplied: the bound must be enforced before any message is staged.
        var prefix = new byte[GrpcFrameDecoder.PrefixLength];
        var oversized = (uint)GrpcFrameDecoder.MaxFrameBytes + 1;
        prefix[1] = (byte)(oversized >> 24);
        prefix[2] = (byte)(oversized >> 16);
        prefix[3] = (byte)(oversized >> 8);
        prefix[4] = (byte)oversized;

        var result = GrpcFrameDecoder.Decode(prefix);

        Assert.AreEqual(GrpcFrameStatus.Oversized, result.Status);
        Assert.IsFalse(result.IsSuccess);
        Assert.AreEqual(0, result.Message.Length);
    }

    [TestMethod]
    public void InvalidAndIncompleteFramesAreRejected()
    {
        Assert.AreEqual(GrpcFrameStatus.Incomplete, GrpcFrameDecoder.Decode(new byte[] { 0, 0, 0 }).Status);
        Assert.AreEqual(GrpcFrameStatus.Invalid, GrpcFrameDecoder.Decode(Frame(0x40, 1)).Status);

        var truncated = Frame(0, 9, 9, 9);
        truncated[4] = 8; // Declared length exceeds the three body bytes present.
        Assert.AreEqual(GrpcFrameStatus.Incomplete, GrpcFrameDecoder.Decode(truncated).Status);
    }

    [TestMethod]
    public void BoundedFrameReaderStagesAndDrainsFrames()
    {
        var reader = new GrpcFrameReader();
        reader.Push(Frame(0, 1, 2).AsSpan(0, 4));
        Assert.IsFalse(reader.TryRead(out _), "A partial prefix is not a frame.");

        reader.Push(Frame(0, 1, 2).AsSpan(4));
        Assert.IsTrue(reader.TryRead(out var first));
        CollectionAssert.AreEqual(new byte[] { 1, 2 }, first.Message);
        Assert.AreEqual(0, reader.BufferedBytes);

        reader.Push(Frame(GrpcFrameDecoder.TrailerFlag, 3));
        Assert.IsTrue(reader.TryRead(out var second));
        Assert.IsTrue(second.HasTrailer);
        CollectionAssert.AreEqual(new byte[] { 3 }, second.Message);
        Assert.AreEqual(0, reader.BufferedBytes);
    }

    [TestMethod]
    public void QuotaExhaustedResponseDoesNotOverwriteObservedValues()
    {
        var state = new TelemetryState();
        state.Apply(new DecodedTelemetryResponse()
            .With("battery", ProvenanceValue<int>.Observed(72))
            .With("model", ProvenanceValue<string>.Observed("Polestar 2")));

        Assert.IsTrue(state.Get<int>("battery").IsObserved);
        Assert.AreEqual(72, state.Get<int>("battery").Value);

        state.Apply(new DecodedTelemetryResponse
        {
            QuotaExhausted = true
        }
            .With("battery", ProvenanceValue<int>.Observed(10))
            .With("model", ProvenanceValue<string>.Unavailable()));

        Assert.IsTrue(state.QuotaExhausted, "Exhaustion is recorded as state.");
        Assert.AreEqual(72, state.Get<int>("battery").Value, "A spent quota never overwrites a live value.");
        Assert.IsTrue(state.Get<int>("battery").IsObserved);
        Assert.AreEqual("Polestar 2", state.Get<string>("model").Value!);
    }

    [TestMethod]
    public void UnavailableAndCachedValuesNeverDowngradeObserved()
    {
        var state = new TelemetryState();
        state.Apply(new DecodedTelemetryResponse().With("soc", ProvenanceValue<int>.Observed(80)));

        state.Apply(new DecodedTelemetryResponse().With("soc", ProvenanceValue<int>.Unavailable()));
        Assert.AreEqual(80, state.Get<int>("soc").Value, "A read failure keeps the last live value.");

        state.Apply(new DecodedTelemetryResponse().With("soc", ProvenanceValue<int>.Cached(5)));
        Assert.AreEqual(80, state.Get<int>("soc").Value, "A fallback cannot masquerade as live.");
        Assert.IsTrue(state.Get<int>("soc").IsObserved);

        state.Apply(new DecodedTelemetryResponse().With("soc", ProvenanceValue<int>.Observed(77)));
        Assert.AreEqual(77, state.Get<int>("soc").Value);
        Assert.IsTrue(state.Get<int>("soc").IsObserved);
    }

    [TestMethod]
    public void CachedValuesFillGapsUntilAnObservedValueArrives()
    {
        var state = new TelemetryState();
        state.Apply(new DecodedTelemetryResponse().With("software", ProvenanceValue<string>.Cached("3.1.2")));

        var cached = state.Get<string>("software");
        Assert.IsTrue(cached.IsCached);
        Assert.IsFalse(cached.IsObserved);
        Assert.AreEqual("3.1.2", cached.Value!);

        // A usable response clears the exhaustion marker and lets a live value take over.
        state.Apply(new DecodedTelemetryResponse().With("software", ProvenanceValue<string>.Observed("3.2.0")));
        Assert.IsFalse(state.QuotaExhausted);
        Assert.AreEqual("3.2.0", state.Get<string>("software").Value!);
        Assert.IsTrue(state.Get<string>("software").IsObserved);
    }

    [TestMethod]
    public void FieldScopedGraphQLErrorsArePartialWarningsNotSessionFailures()
    {
        var result = GraphQLResponseInspector.Inspect(Root("""
            {"data":{"carTelematicsV2":[]},"errors":[
              {"message":"field restricted","path":["carTelematicsV2","battery"],"code":"FORBIDDEN"},
              {"message":"no such field","path":["odometer"]}
            ]}
            """));

        Assert.AreEqual(GraphQLErrorClass.Partial, result.Class);
        Assert.IsTrue(result.IsPartial);
        Assert.IsFalse(result.IsAuthentication);
        Assert.AreEqual(2, result.Summaries.Count);
        StringAssert.Contains(result.Summaries[0], "FORBIDDEN");
        StringAssert.Contains(result.Summaries[0], "battery");
    }

    [TestMethod]
    public void ARootAuthenticationErrorWithoutDataIsClassifiedForOneRefresh()
    {
        var result = GraphQLResponseInspector.Inspect(Root("""
            {"errors":[{"message":"Could not validate the accessToken","extensions":{"code":"UNAUTHENTICATED"}}]}
            """));

        Assert.AreEqual(GraphQLErrorClass.Authentication, result.Class);
        Assert.IsTrue(result.IsAuthentication);
        Assert.IsFalse(result.IsFatal);

        var fatal = GraphQLResponseInspector.Inspect(Root("""
            {"errors":[{"message":"schema changed"}]}
            """));
        Assert.AreEqual(GraphQLErrorClass.Fatal, fatal.Class);
        Assert.IsTrue(fatal.IsFatal);
    }

    [TestMethod]
    public void ATrailerCarriesStatusAndPercentDecodedMessage()
    {
        var trailer = GrpcTrailerDecoder.Decode(Encoding.UTF8.GetBytes(
            "grpc-status: 5\r\ngrpc-message: vehicle%20not%20found\r\n"));

        Assert.AreEqual(5, trailer.Status);
        Assert.IsFalse(trailer.IsSuccess);
        Assert.AreEqual("vehicle not found", trailer.Message);
        Assert.AreEqual("5", trailer.Fields["grpc-status"]);

        var ok = GrpcTrailerDecoder.Decode(Encoding.UTF8.GetBytes("grpc-status: 0\r\n"));
        Assert.IsTrue(ok.HasStatus);
        Assert.IsTrue(ok.IsSuccess);
        Assert.IsNull(ok.Message);
    }

    [TestMethod]
    public void AnEmptyOrOutOfRangeTrailerHasNoTerminalStatus()
    {
        Assert.IsFalse(GrpcTrailerDecoder.Decode([]).HasStatus);
        Assert.IsFalse(GrpcTrailerDecoder.Decode(Encoding.UTF8.GetBytes("grpc-status: 99")).HasStatus);
        Assert.IsFalse(GrpcTrailerDecoder.Decode(Encoding.UTF8.GetBytes("grpc-message: only-text")).HasStatus);
    }

    [TestMethod]
    public void ADailyQuotaBudgetHardStopsAndHonoursRetryAfter()
    {
        var day = new DateTimeOffset(2026, 6, 1, 8, 0, 0, TimeSpan.Zero);
        var budget = new PolestarQuotaBudget();
        for (var index = 0; index < PolestarQuotaBudget.DailyCallLimit; index++)
        {
            Assert.IsTrue(budget.TryReserve(day, out _));
        }

        Assert.AreEqual(0, budget.RemainingCalls);
        Assert.IsFalse(budget.TryReserve(day, out var untilReset));
        Assert.IsTrue(untilReset > TimeSpan.Zero);

        // A fresh UTC day refills the counter without a reset call.
        Assert.IsTrue(budget.TryReserve(day.AddDays(1), out _));
        Assert.AreEqual(1, budget.UsedCalls);

        budget.Block(TimeSpan.FromSeconds(30), day.AddDays(1));
        Assert.IsFalse(budget.TryReserve(day.AddDays(1).AddSeconds(10), out var retryAfter));
        Assert.AreEqual(TimeSpan.FromSeconds(20), retryAfter);
        Assert.IsTrue(budget.TryReserve(day.AddDays(1).AddSeconds(31), out _));
    }

    [TestMethod]
    public void AQuotaBudgetRoundTripsItsSnapshotAndKeepsTheCapturedRetryAfter()
    {
        var day = new DateTimeOffset(2026, 6, 1, 8, 0, 0, TimeSpan.Zero);
        var budget = new PolestarQuotaBudget();
        Assert.IsTrue(budget.TryReserve(day, out _));
        Assert.IsTrue(budget.TryReserve(day, out _));
        budget.Block(TimeSpan.FromSeconds(30), day);

        var snapshot = budget.Snapshot();
        var restored = new PolestarQuotaBudget(snapshot);

        Assert.AreEqual(2, restored.UsedCalls);
        Assert.AreEqual(30d, (snapshot.RetryAfterUntil!.Value - day).TotalSeconds, 1e-9);
        Assert.IsFalse(restored.TryReserve(day.AddSeconds(10), out var retryAfter));
        Assert.AreEqual(TimeSpan.FromSeconds(20), retryAfter);

        // A restored state from an earlier UTC day is refilled, not treated as spent.
        var yesterday = new PolestarQuotaBudget(new PolestarQuotaBudgetState("2026-05-31", 9_999, null));
        Assert.IsTrue(yesterday.TryReserve(day, out _));
        Assert.AreEqual(1, yesterday.UsedCalls);
    }

    [TestMethod]
    public void RefreshCallBudgetSpreadsRemainingCallsAcrossTheDay()
    {
        Assert.AreEqual(0, PolestarPortalFetchPlan.RefreshCallBudget(0, TimeSpan.FromHours(12)));
        Assert.AreEqual(14,
            PolestarPortalFetchPlan.RefreshCallBudget(10_000, TimeSpan.FromHours(12)));
        Assert.AreEqual(1,
            PolestarPortalFetchPlan.RefreshCallBudget(240, TimeSpan.FromHours(12)));
        Assert.AreEqual(2,
            PolestarPortalFetchPlan.RefreshCallBudget(720, TimeSpan.FromHours(12)));
        Assert.AreEqual(14, PolestarPortalFetchPlan.RefreshCallBudget(100, TimeSpan.Zero),
            "One remaining refresh can spend the whole remaining core allocation.");
    }

    [TestMethod]
    public void PortalFetchPlanHonoursTheEnabledFeatures()
    {
        var tyreFeatures = new HashSet<string>
        {
            AppFeatures.Id(AppFeature.TyreAndWarnings)
        };
        var tyres = PolestarPortalFetchPlan.ForBudget(tyreFeatures, PolestarPortalFetchPlan.MaximumCost, 0);
        CollectionAssert.AreEqual(new[] { "health" }, tyres.ToArray());

        var locationFeatures = new HashSet<string>
        {
            AppFeatures.Id(AppFeature.VehicleLocation)
        };
        CollectionAssert.AreEqual(new[] { "location", "charge-locations" },
            PolestarPortalFetchPlan.ForBudget(locationFeatures, PolestarPortalFetchPlan.MaximumCost, 0).ToArray());

        var chargingFeatures = new HashSet<string>
        {
            AppFeatures.Id(AppFeature.ChargingDetails)
        };
        var charging = PolestarPortalFetchPlan.ForBudget(
            chargingFeatures, PolestarPortalFetchPlan.MaximumCost, 0);
        CollectionAssert.AreEqual(new[]
        {
            "battery", "target-soc", "amp-limit", "charge-now", "charge-locations",
            "global-charge-timer"
        }, charging.ToArray());
        Assert.IsFalse(charging.Contains("exterior", StringComparer.Ordinal));

        CollectionAssert.AreEqual(Array.Empty<string>(),
            PolestarPortalFetchPlan.ForBudget(new HashSet<string>(), 14, 0).ToArray());
        CollectionAssert.AreEqual(PolestarPortalFetchPlan.ForBudget(4, 0).ToArray(),
            PolestarPortalFetchPlan.ForBudget(null, 4, 0).ToArray());
    }

    [TestMethod]
    public void PortalFetchPlanRotatesOptionalDomainsWithoutDroppingCore()
    {
        var first = PolestarPortalFetchPlan.ForBudget(4, 0);
        var rotated = PolestarPortalFetchPlan.ForBudget(4, 1);

        CollectionAssert.AreEqual(new[] { "battery", "odometer", "exterior", "health" }, first.ToArray());
        CollectionAssert.AreEqual(new[] { "battery", "odometer", "health", "location" }, rotated.ToArray());
        CollectionAssert.AreEqual(new[] { "battery" },
            PolestarPortalFetchPlan.ForBudget(1, 7).ToArray());
        Assert.AreEqual(PolestarPortalFetchPlan.MaximumCost,
            PolestarPortalFetchPlan.ForBudget(10_000, 3).Count);
    }

    private static byte[] Frame(byte flags, params byte[] payload)
    {
        var frame = new byte[GrpcFrameDecoder.PrefixLength + payload.Length];
        frame[0] = flags;
        var length = (uint)payload.Length;
        frame[1] = (byte)(length >> 24);
        frame[2] = (byte)(length >> 16);
        frame[3] = (byte)(length >> 8);
        frame[4] = (byte)length;
        payload.CopyTo(frame, GrpcFrameDecoder.PrefixLength);
        return frame;
    }
}
