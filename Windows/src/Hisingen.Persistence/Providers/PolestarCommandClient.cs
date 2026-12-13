using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Hisingen.Domain;
using Hisingen.Persistence.Commands;
using Hisingen.Persistence.Http;
using Hisingen.Persistence.Trips;

namespace Hisingen.Persistence.Providers;

/// <summary>
/// The request may have reached the car, but no answer settled it. It derives from cancellation
/// on purpose: the command authority records an unknown outcome and holds the command against a
/// blind second send. It is never reported as "not sent".
/// </summary>
public sealed class CommandOutcomeUnknownException(string message) : OperationCanceledException(message);

/// <summary>The access tokens one Polestar command needs. Vehicle invocations need the command
/// client's token; charging and timer services take the ordinary read token.</summary>
public readonly record struct PolestarCommandTokens(string AccessToken, string? CommandToken);

/// <summary>What the service answered. A refusal carries words that are safe to show.</summary>
public readonly record struct PolestarCommandResult(
    bool Accepted,
    string? Receipt,
    string? Refusal,
    Commands.ProviderCommandStage Stage = Commands.ProviderCommandStage.Delivered);

/// <summary>A vehicle read and the safe reason it failed when no payload arrived.</summary>
public readonly record struct PolestarReadResult(
    byte[]? Message, string? Refusal, int UnauthorizedStatus = 0);

public sealed record PolestarCommandProfile(
    IReadOnlySet<CommandCase> Supported, int? TargetMinimum = null,
    int? CurrentMinimum = null, int? CurrentMaximum = null, int? ClimateTimerMaximum = null,
    bool FrontSeatHeating = false, bool SteeringWheelHeating = false)
{
    public IReadOnlyDictionary<VehicleCapability, bool>? AdvertisedCapabilities { get; init; }

    /// <summary>The car's own daily target, already known to be inside the advertised range.</summary>
    public int? DailyTarget { get; init; }

    /// <summary>Rear-seat heating is a separate climate settings message from the front seats.</summary>
    public bool RearSeatHeating { get; init; }

    /// <summary>Whether the profile advertised a selectable climate temperature.</summary>
    public bool ClimateTemperature { get; init; }

    /// <summary>Whether saved locations can carry their own current limit (`Charging` 35.9.2).</summary>
    public bool? LocationAmperage { get; init; }

    /// <summary>Whether the vehicle manages optimised charging per location (`Charging` 35.4).</summary>
    public bool? LocationOptimisation { get; init; }

    /// <summary>The number of saved locations the car accepts (`Charging` 35.16), when reported.</summary>
    public int? ChargeLocationMaximum { get; init; }

    /// <summary>
    /// The identity, equipment and control facts the same GetMyCars payload carries beside the
    /// command flags. They are backend statements, never command grants.
    /// </summary>
    public CarBackendCapabilities? Backend { get; init; }
}

public sealed class PolestarCommandProfileUnavailableException(string message) : Exception(message);

public sealed record PolestarCommandCapabilitySnapshot(
    TripHistoryScope Scope, DateTimeOffset ReadAt, PolestarCommandProfile Profile)
{
    public bool CanUseFor(TripHistoryScope scope, DateTimeOffset now) =>
        Scope == scope && ReadAt <= now && now - ReadAt < TimeSpan.FromMinutes(15);

    public bool IsRefreshDue(DateTimeOffset now) => now < ReadAt || now - ReadAt >= TimeSpan.FromMinutes(5);
}

/// <summary>
/// Sends Polestar remote commands over gRPC, following the macOS adapter (PolestarGRPCRemote.swift):
/// vehicle invocations go to the C3 host found through Volvo's discovery service, and charging
/// services go to PCCS. One command is one request; nothing is retried.
/// </summary>
public sealed class PolestarCommandClient
{
    public const string DiscoveryEndpoint = "https://cnepmob.volvocars.com";
    public const string PccsEndpoint = "https://api.pccs-prod.plstr.io";

    private const string Invocation = "invocation.InvocationService";
    private const string TargetSoc = "pccs.chronos.services.v1.TargetSocService";
    private const string AmpLimit = "pccs.chronos.services.v1.AmpLimitService";
    private const string ChargeNow = "pccs.chronos.services.v1.ChargeNowService";
    private const string ChargeTimer = "pccs.chronos.services.v2.GlobalChargeTimerService";
    private const string ClimateTimer = "pccs.chronos.services.v1.ParkingClimateTimerService";
    private const string ChargeLocation = "pccs.chronos.services.v1.ChargeLocationService";
    private const string OtaDiscovery = "/ota_mobcache.OtaDiscoveryService";
    private const string OtaScheduler = "/ota_mobcache.SchedulerService";

    private const int DeadlineExceeded = 4;
    private const int MaxMessageBytes = 2 * 1024 * 1024;
    private const float AutomaticTemperature = 22f;

    private static readonly CommandCase[] InvocationCases =
    [
        CommandCase.StartClimate, CommandCase.StopClimate, CommandCase.StartPreCleaning,
        CommandCase.StopPreCleaning, CommandCase.Lock, CommandCase.Unlock, CommandCase.UnlockTrunk,
        CommandCase.OpenTailgate, CommandCase.CloseTailgate, CommandCase.OpenWindows,
        CommandCase.CloseWindows, CommandCase.FlashLights, CommandCase.HonkAndFlash, CommandCase.HonkHorn
    ];

    private static readonly CommandCase[] ChronosCases =
    [
        CommandCase.SetChargeTarget, CommandCase.SetAmpLimit, CommandCase.StartChargingOverride,
        CommandCase.StopChargingOverride, CommandCase.SetGlobalChargeTimer,
        CommandCase.SetClimateTimer, CommandCase.DeleteClimateTimer,
        CommandCase.CreateChargeLocationAtCar, CommandCase.UpdateChargeLocationAlias,
        CommandCase.UpdateChargeLocationAmpLimit, CommandCase.UpdateChargeLocationMinimumSoc,
        CommandCase.SetChargeLocationOptimisedCharging, CommandCase.DeleteChargeLocation
    ];

    private static readonly CommandCase[] OtaCases =
    [
        CommandCase.ScheduleOta, CommandCase.InstallOtaNow, CommandCase.CancelOta
    ];

    /// <summary>The commands this client can send. Software installs use the OTA scheduler with
    /// the car's primary token; Polestar has no remote engine start.</summary>
    public static IReadOnlySet<CommandCase> Supported { get; } =
        InvocationCases.Concat(ChronosCases).Concat(OtaCases).ToHashSet();

    public static bool NeedsCommandToken(CommandCase command) => InvocationCases.Contains(command);

    private readonly HttpClient http;
    private readonly Func<DateTimeOffset> now;
    private readonly TimeZoneInfo zone;
    private readonly TimeSpan deadline;
    private readonly Func<string> softwareLocale;
    private readonly ConcurrentDictionary<string, VehicleChargeBounds> chargeBoundsByVin =
        new(StringComparer.OrdinalIgnoreCase);
    private Uri? invocationHost;
    private DateTimeOffset invocationHostExpiry;

    public PolestarCommandClient(
        HttpClient http, Func<DateTimeOffset>? now = null, TimeZoneInfo? zone = null,
        TimeSpan? deadline = null, Func<string>? softwareLocale = null)
    {
        this.http = http ?? throw new ArgumentNullException(nameof(http));
        this.now = now ?? (() => DateTimeOffset.UtcNow);
        this.zone = zone ?? TimeZoneInfo.Local;
        // Climate and charge-target commands answer and then hold the stream open.
        this.deadline = deadline ?? TimeSpan.FromSeconds(15);
        this.softwareLocale = softwareLocale ?? (() => CultureInfo.CurrentUICulture.Name);
    }

    /// <summary>A client for gRPC from the shared policy: HTTP/2 exact, no redirect can carry the
    /// token elsewhere, and no overall timeout because the per-call deadline owns the stream.</summary>
    public static HttpClient CreateHttpClient() => CreateHttpClient(TypedHttpClientFactory.Default);

    public static HttpClient CreateHttpClient(TypedHttpClientFactory factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        return factory.CreateClient(ClientNames.Grpc);
    }

    public async Task<IReadOnlySet<CommandCase>> ReadCapabilitiesAsync(
        string vin, string accessToken, CancellationToken cancellationToken = default) =>
        (await ReadCommandProfileAsync(vin, accessToken, cancellationToken).ConfigureAwait(false)).Supported;

    public async Task<PolestarCommandProfile> ReadCommandProfileAsync(
        string vin, string accessToken, CancellationToken cancellationToken = default)
        => await ReadCommandProfileAsync(vin, accessToken, null, cancellationToken).ConfigureAwait(false);

    public async Task<PolestarCommandProfile> ReadCommandProfileAsync(
        string vin, string accessToken, string? alternateAccessToken, CancellationToken cancellationToken = default)
    {
        var host = await InvocationHostAsync(accessToken, alternateAccessToken, cancellationToken)
            .ConfigureAwait(false);
        if (host is null)
        {
            throw new PolestarCommandProfileUnavailableException("Polestar's command discovery service could not be reached.");
        }

        var request = new ProtoWriter().String(1, Guid.NewGuid().ToString()).String(2, vin);
        var reply = await ReadCommandProfileReplyAsync(host, request, vin, accessToken, cancellationToken)
            .ConfigureAwait(false);
        if (reply.Message is null && !string.IsNullOrWhiteSpace(alternateAccessToken)
            && !string.Equals(alternateAccessToken, accessToken, StringComparison.Ordinal))
        {
            invocationHost = null;
            invocationHostExpiry = default;
            var alternateHost = await InvocationHostAsync(alternateAccessToken, cancellationToken)
                .ConfigureAwait(false);
            if (alternateHost is not null)
            {
                reply = await ReadCommandProfileReplyAsync(
                    alternateHost, request, vin, accessToken, cancellationToken).ConfigureAwait(false);
            }
        }

        if (reply.Message is { } body)
        {
            var profile = Capabilities(body, vin);
            // The command-surface profile is the only place these limits are advertised, so keep
            // them beside the client that will validate the write.
            chargeBoundsByVin[vin] = VehicleChargeBounds.From(
                profile.TargetMinimum, profile.CurrentMinimum, profile.CurrentMaximum, profile.DailyTarget);
            return profile;
        }

        // A gRPC refusal settles the read as unusable: a data frame before a nonzero trailer is
        // never a command profile. Keep the distinction from discovery failure, but advertise no
        // command rather than trusting a partial answer.
        return reply.Refusal is not null
            ? new PolestarCommandProfile(new HashSet<CommandCase>())
            : throw new PolestarCommandProfileUnavailableException("Polestar did not return a command profile.");
    }

    private Task<(byte[]? Message, string? Refusal, int UnauthorizedStatus)> ReadCommandProfileReplyAsync(
        Uri host, ProtoWriter request, string vin, string accessToken, CancellationToken cancellationToken) =>
        CallAsync(new Uri(host, "/car_information.CarInformation/GetMyCars"),
            request, vin, accessToken, cancellationToken, RpcCompletion.UnaryRead);

    internal Task<Uri?> ResolveReadHostAsync(string accessToken, CancellationToken token) =>
        InvocationHostAsync(accessToken, token);

    /// <summary>Read-host discovery that can fall back to the command grant when the read token
    /// is not allowlisted for the C3 host, matching the command-profile ladder.</summary>
    internal Task<Uri?> ResolveReadHostAsync(
        string accessToken, string? alternateToken, CancellationToken token) =>
        InvocationHostAsync(accessToken, alternateToken, token);

    internal async Task<PolestarReadResult> ReadVehicleReplyAsync(
        Uri host, string path, string vin, string accessToken, ProtoWriter request, CancellationToken token)
    {
        var method = path[(path.LastIndexOf('/') + 1)..];
        var completion = method is "GetHealth" or "GetOdometer" or "GetPreCleaning" or "GetLatestAvailability"
            or "GetTargetSoc" or "GetAmpLimit" or "GetGlobalChargeTimerStream" or "GetTimers" or "GetSoftwareInfo"
            or "GetSchedule"
            ? RpcCompletion.FirstSnapshot : RpcCompletion.UnaryRead;
        var result = await CallAsync(new Uri(host, path), request, vin, accessToken, token, completion)
            .ConfigureAwait(false);
        return new PolestarReadResult(result.Message, result.Refusal, result.UnauthorizedStatus);
    }

    private static PolestarCommandProfile Capabilities(byte[] body, string vin)
    {
        static ProtoMessage? Nested(ProtoMessage? message, int field) =>
            message?.Data(field) is { } data ? ProtoMessage.TryParse(data) : null;

        static int? Limit(ProtoMessage? settings, int field, ulong minimum, ulong maximum) =>
            settings?.Number(field) is { } raw && raw >= minimum && raw <= maximum ? (int)raw : null;

        var result = new HashSet<CommandCase>();
        var response = ProtoMessage.TryParse(body);
        foreach (var data in response?.RepeatedData(1) ?? [])
        {
            var myCar = ProtoMessage.TryParse(data);
            var car = Nested(myCar, 1);
            if (car?.Data(1) is not { } reported
                || !string.Equals(Encoding.UTF8.GetString(reported), vin, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var locks = Nested(car, 36);
            var charging = Nested(car, 35);
            var climate = Nested(car, 37);
            var timers = Nested(climate, 13);
            var honkFlash = car.Number(16);
            var frontSeats = climate?.Number(8);
            var rearSeats = climate?.Number(9);

            void Add(bool supported, params CommandCase[] commands)
            {
                if (supported)
                {
                    result.UnionWith(commands);
                }
            }

            Add(locks?.Number(1) is 2 or 3, CommandCase.Lock);
            Add(locks?.Number(2) == 3, CommandCase.Unlock);
            Add(locks?.Number(10) == 1 || locks?.Number(2) == 2, CommandCase.UnlockTrunk);
            Add(locks?.Number(7) == 1, CommandCase.OpenTailgate, CommandCase.CloseTailgate);
            Add(locks?.Number(5) == 1, CommandCase.OpenWindows, CommandCase.CloseWindows);
            Add(climate?.Number(1) is 2 or 3, CommandCase.StartClimate, CommandCase.StopClimate);
            Add(timers?.Number(2) == 1 || timers?.Number(8) == 1,
                CommandCase.SetClimateTimer, CommandCase.DeleteClimateTimer);
            Add(Nested(car, 34)?.Number(1) == 1, CommandCase.StartPreCleaning, CommandCase.StopPreCleaning);
            Add(honkFlash is 2 or 3, CommandCase.HonkAndFlash);
            Add(honkFlash is 3 or 4, CommandCase.FlashLights);
            Add(honkFlash is 3 or 5, CommandCase.HonkHorn);
            var targetSettings = Nested(charging, 8);
            var currentSettings = Nested(charging, 9);
            var locationMaximum = charging?.Number(16);
            var timerType = charging?.Number(10);
            var supportsLocations = locationMaximum is > 0
                || timerType == 3
                || (locationMaximum is null or 0 && timerType is null or 0
                    && charging?.Number(1) == 1);
            Add(ChargingScheduleSupported(charging) == true, CommandCase.SetGlobalChargeTimer);
            Add((targetSettings?.Number(1) ?? charging?.Number(8)) == 1, CommandCase.SetChargeTarget);
            Add((currentSettings?.Number(1) ?? charging?.Number(9)) == 1, CommandCase.SetAmpLimit);
            Add(charging?.Number(15) == 1, CommandCase.StartChargingOverride, CommandCase.StopChargingOverride);
            Add(supportsLocations, CommandCase.CreateChargeLocationAtCar,
                CommandCase.UpdateChargeLocationAlias, CommandCase.UpdateChargeLocationAmpLimit,
                CommandCase.UpdateChargeLocationMinimumSoc,
                CommandCase.SetChargeLocationOptimisedCharging, CommandCase.DeleteChargeLocation);
            Add(car.Number(33) == 1, CommandCase.ScheduleOta, CommandCase.InstallOtaNow,
                CommandCase.CancelOta);
            return new(result,
                Limit(targetSettings, 2, 20, 100),
                Limit(currentSettings, 3, 2, 64),
                Limit(currentSettings, 4, 2, 64),
                Limit(timers, 7, 1, 32),
                frontSeats is > 0 || Nested(climate, 8)?.Number(1) is > 0,
                climate?.Number(10) == 1)
            {
                RearSeatHeating = rearSeats is > 0 || Nested(climate, 9)?.Number(1) is > 0,
                ClimateTemperature = Nested(climate, 6)?.Number(1) == 1
                    || climate?.Number(6) == 1,
                DailyTarget = targetSettings?.Number(6) is > 0
                    ? Limit(targetSettings, 5, 1, 100)
                    : null,
                LocationAmperage = currentSettings?.Number(2) is { } locationAmperage
                    ? locationAmperage != 0 : null,
                LocationOptimisation = charging?.Number(4) is { } locationOptimisation
                    ? locationOptimisation != 0 : null,
                ChargeLocationMaximum = locationMaximum is > 0 and <= int.MaxValue
                    ? (int)locationMaximum : null,
                AdvertisedCapabilities = ReadAdvertisedCapabilities(car),
                Backend = BackendCapabilities(myCar, car, charging, climate, locks, targetSettings,
                    currentSettings, timers)
            };
        }

        return new(result);
    }

    /// <summary>
    /// Projects the identity, equipment and control rows the Car inspector shows. Only fields the
    /// payload carried are emitted; a missing value is not turned into "No".
    /// </summary>
    private static CarBackendCapabilities BackendCapabilities(
        ProtoMessage? myCar,
        ProtoMessage car,
        ProtoMessage? charging,
        ProtoMessage? climate,
        ProtoMessage? locks,
        ProtoMessage? targetSettings,
        ProtoMessage? currentSettings,
        ProtoMessage? timers)
    {
        static string? Text(ProtoMessage? message, int field) =>
            message?.Data(field) is { } data && data.Length > 0
                ? Encoding.UTF8.GetString(data)
                : null;

        static bool? Flag(ProtoMessage? message, int field) =>
            message?.Number(field) is { } value ? value != 0 : null;

        static int? Count(ProtoMessage? message, int field, int minimum, int maximum) =>
            message?.Number(field) is { } raw && raw >= (ulong)minimum && raw <= (ulong)maximum
                ? (int)raw : null;

        static string? Label(ProtoMessage? message, int field,
            params (int Value, string Label)[] labels) =>
            message?.Number(field) is { } raw && raw != 0
                ? labels.FirstOrDefault(entry => (ulong)entry.Value == raw).Label
                : null;

        static ProtoMessage? Nested(ProtoMessage? message, int field) =>
            message?.Data(field) is { } data ? ProtoMessage.TryParse(data) : null;

        var propulsion = Nested(car, 40);
        var key = Nested(car, 39);
        var infotainment = Nested(car, 42);
        var restricted = Nested(car, 74);
        var equipment = new List<CarHandoverField>();
        void Add(string title, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                equipment.Add(new CarHandoverField(title, value.Trim()));
            }
        }

        Add("Vehicle type", Text(car, 5));
        Add("Drivetrain", Label(propulsion, 1, (1, "AWD"), (2, "RWD"), (3, "FWD")));
        Add("Engine", Label(propulsion, 6, (1, "Electric"), (2, "Diesel"), (3, "Petrol"),
            (4, "Petrol hybrid"), (5, "Diesel hybrid")));
        Add("Driver side", Label(car, 46, (1, "Left"), (2, "Right")));
        Add("Infotainment", Label(infotainment, 6, (1, "None"), (2, "MCA Sensus"),
            (3, "SPA/CMA Sensus"), (4, "Android"), (5, "Geely Android")));
        Add("Doors", Count(car, 43, 1, 10)?.ToString(CultureInfo.InvariantCulture));
        Add("Charge port", Label(charging, 2, (1, "None"), (2, "Left"), (3, "Right")));
        Add("Battery capacity",
            propulsion?.Number(5) is { } capacity && capacity > 0
                ? ((double)capacity / 10d).ToString("0.#", CultureInfo.InvariantCulture) + " kWh"
                : null);
        Add("Gross weight",
            car.Number(44) is { } weight && weight > 0
                ? weight.ToString("0", CultureInfo.InvariantCulture) + " kg"
                : null);
        Add("Digital key", Label(key, 1, (1, "None"), (2, "Polestar 1"), (3, "Polestar 2"),
            (4, "CCC")));
        Add("NFC reader", Label(car, 68, (1, "None"), (2, "Door handle"), (3, "B-pillar")));
        var phoneFlags = Nested(key, 3);
        if (phoneFlags is not null)
        {
            string[] phoneNames =
                ["Apple", "Google", "Samsung", "Huawei", "Xiaomi", "Vivo", "Oppo", "Motorola", "OnePlus"];
            var phones = phoneNames
                .Where((_, index) => phoneFlags.Number(index + 1) == 1)
                .ToArray();
            Add("Compatible phones", phones.Length == 0 ? null : string.Join(", ", phones));
        }

        if (Flag(targetSettings, 6) == true && Count(targetSettings, 5, 1, 100) is { } daily)
        {
            Add("Daily charge target", daily.ToString(CultureInfo.InvariantCulture) + " %");
        }

        Add("Automatic battery preconditioning",
            Flag(charging, 36) is { } preconditioning ? (preconditioning ? "Supported" : "Not supported") : null);
        Add("Restricted software", Text(restricted, 6));
        if (Text(car, 47) is { } content && content.Length > 0)
        {
            Add("Factory content codes", string.Join(" · ", content.Split('-')));
        }

        var controls = new CarControlSettings(
            ChargeLocationMaximum: Count(charging, 16, 1, int.MaxValue),
            TimersPerLocationMaximum: Count(charging, 13, 1, int.MaxValue),
            DepartureTimesPerLocationMaximum: Count(charging, 18, 1, int.MaxValue),
            ClimateTimerMaximum: Count(timers, 7, 1, 32),
            LocationDepartureTimes: Flag(charging, 17),
            LocationAmperage: Flag(currentSettings, 2),
            LocationOptimisation: Flag(charging, 4),
            TemperatureMinimum: Count(Nested(climate, 6), 3, -50, 100),
            TemperatureMaximum: Count(Nested(climate, 6), 2, -50, 100),
            FrontSeatSettings: Flag(climate, 8),
            RearSeatSettings: Flag(climate, 9),
            SteeringWheelSettings: Flag(climate, 10));

        return new CarBackendCapabilities(
            AccountLinked: Flag(myCar, 2),
            AccountOwner: Flag(myCar, 3),
            RegistrationPlate: Text(myCar, 4),
            InstalledSoftwareVersion: Text(car, 9),
            BatterySerial: Text(charging, 3),
            ModelName: Text(car, 6),
            ModelYear: Text(car, 7),
            Market: Text(car, 10),
            PerformanceSoftwareUpgrade: Flag(car, 70) == true,
            SunroofControl: Flag(locks, 6),
            PlugAndCharge: Flag(charging, 29),
            Equipment: equipment,
            ControlSettings: controls,
            RawFields: RawCapabilityFields(car));
    }

    private static readonly HashSet<int> DecodedCarFields =
    [
        1, 2, 5, 6, 7, 9, 10, 16, 17, 20, 22, 26, 27, 29, 32, 33, 34, 35, 36, 37, 38, 39,
        40, 42, 43, 44, 46, 47, 50, 51, 53, 55, 57, 62, 63, 68, 70, 73, 74, 79, 87
    ];

    private static readonly IReadOnlyDictionary<int, HashSet<int>> DecodedNestedCarFields =
        new Dictionary<int, HashSet<int>>
        {
            [34] = [1, 2, 3, 7, 8],
            [35] = [1, 2, 3, 4, 5, 7, 8, 9, 10, 11, 13, 15, 16, 17, 18, 20, 27, 29, 36, 40, 41],
            [36] = [1, 2, 5, 6, 7, 10],
            [37] = [1, 2, 3, 6, 8, 9, 10, 12, 13],
            [38] = [1, 2],
            [39] = [1, 3],
            [40] = [1, 5, 6],
            [42] = [6],
            [63] = [1, 2, 3],
            [74] = [6]
        };

    /// <summary>
    /// Keeps the wire fields this inspector does not understand as readable raw rows, including
    /// their parent number (for example "35.5"), so a newer backend cannot lose data silently.
    /// </summary>
    private static IReadOnlyList<string>? RawCapabilityFields(ProtoMessage car)
    {
        var rows = new List<string>();
        static string Render(ProtoMessageEntries entry) => entry.Wire switch
        {
            0 => entry.Number.ToString(CultureInfo.InvariantCulture),
            1 when entry.Data is { Length: 8 } fixed64 => BinaryPrimitives.ReadDoubleLittleEndian(fixed64)
                .ToString("0.######", CultureInfo.InvariantCulture),
            5 when entry.Data is { Length: 4 } fixed32 => BinaryPrimitives.ReadSingleLittleEndian(fixed32)
                .ToString("0.######", CultureInfo.InvariantCulture),
            2 when entry.Data is { Length: > 0 } bytes => LengthDelimited(bytes),
            _ => entry.Data is { Length: > 0 } bytes ? Convert.ToHexString(bytes) : string.Empty
        };

        static string LengthDelimited(byte[] bytes)
        {
            try
            {
                var text = new UTF8Encoding(false, true).GetString(bytes);
                return text.Any(char.IsControl) ? Convert.ToHexString(bytes) : text;
            }
            catch (DecoderFallbackException)
            {
                return Convert.ToHexString(bytes);
            }
        }

        foreach (var entry in car.Entries)
        {
            if (!DecodedCarFields.Contains(entry.Field))
            {
                rows.Add($"{entry.Field}: {Render(entry)}");
            }
        }

        foreach (var (parent, known) in DecodedNestedCarFields.OrderBy(entry => entry.Key))
        {
            if (car.Data(parent) is not { } data || ProtoMessage.TryParse(data) is not { } nested)
            {
                continue;
            }

            foreach (var entry in nested.Entries)
            {
                if (!known.Contains(entry.Field))
                {
                    rows.Add($"{parent}.{entry.Field}: {Render(entry)}");
                }
            }
        }

        return rows.Count == 0 ? null : rows;
    }

    private readonly record struct ProtoMessageEntries(int Field, int Wire, ulong Number, byte[]? Data)
    {
        public static implicit operator ProtoMessageEntries(
            (int Field, int Wire, ulong Number, byte[]? Data) value) => new(
            value.Field, value.Wire, value.Number, value.Data);
    }

    /// <summary>
    /// macOS reads the charging-schedule capability from <c>Charging.11</c>. Older payloads only
    /// carried the charging-functions flag in <c>Charging.1</c>; keep that as a fallback when 11 is
    /// absent, but never when <c>Charging.10</c> says timers live on saved locations. An explicit
    /// 11 wins even when it disagrees with 1, so the advertised capability and the supported
    /// command set stay aligned.
    /// </summary>
    internal static bool? ChargingScheduleSupported(ProtoMessage? charging)
    {
        if (charging?.Number(11) is { } current)
        {
            return current != 0;
        }

        if (charging?.Number(10) == 3)
        {
            return false;
        }

        return charging?.Number(1) is { } legacy ? legacy != 0 : null;
    }

    internal static IReadOnlyDictionary<VehicleCapability, bool> ReadAdvertisedCapabilities(ProtoMessage car)
    {
        static ProtoMessage? Nested(ProtoMessage? parent, int field) =>
            parent?.Data(field) is { } data ? ProtoMessage.TryParse(data) : null;

        var locks = Nested(car, 36);
        var charging = Nested(car, 35);
        var climate = Nested(car, 37);
        var targetSettings = Nested(charging, 8);
        var currentSettings = Nested(charging, 9);
        var timers = Nested(climate, 13);
        var advertised = new Dictionary<VehicleCapability, bool>();
        void Record(VehicleCapability capability, ulong? flag)
        {
            if (flag is { } known)
            {
                advertised[capability] = known != 0;
            }
        }

        Record(VehicleCapability.ChargeTarget, targetSettings?.Number(1));
        Record(VehicleCapability.ChargingCurrentLimit, currentSettings?.Number(1));
        if (ChargingScheduleSupported(charging) is { } chargingSchedule)
        {
            advertised[VehicleCapability.ChargingSchedule] = chargingSchedule;
        }
        Record(VehicleCapability.ChargingScheduleOverride, charging?.Number(15));
        Record(VehicleCapability.ClimateTimers,
            timers?.Number(2) is { } repeated ? repeated
                : timers?.Number(8));
        var locationMaximum = charging?.Number(16);
        var timerType = charging?.Number(10);
        advertised[VehicleCapability.ChargeLocations] = locationMaximum is > 0
            || timerType == 3
            || (locationMaximum is null or 0 && timerType is null or 0
                && charging?.Number(1) == 1);
        Record(VehicleCapability.Windows, locks?.Number(5));
        Record(VehicleCapability.PreCleaning, Nested(car, 34)?.Number(1));
        Record(VehicleCapability.TyrePressureValues, car.Number(50));
        Record(VehicleCapability.ServiceWarnings, car.Number(87));
        Record(VehicleCapability.EngineStart, car.Number(27));
        Record(VehicleCapability.SoftwareStatus, car.Number(32));
        Record(VehicleCapability.SoftwareInstallControl, car.Number(33));
        if (locks?.Number(1) is { } lockType)
        {
            advertised[VehicleCapability.ReducedGuardLock] = lockType == 3;
        }
        Record(VehicleCapability.ClimateTemperature, Nested(climate, 6)?.Number(1));
        var frontSeats = climate?.Number(8);
        var rearSeats = climate?.Number(9);
        if (frontSeats is > 0 || rearSeats is > 0 || (frontSeats == 0 && rearSeats == 0))
        {
            advertised[VehicleCapability.SeatHeating] = frontSeats is > 0 || rearSeats is > 0;
        }
        Record(VehicleCapability.SteeringWheelHeating, climate?.Number(10));
        return advertised;
    }

    public async Task<PolestarCommandResult> SendAsync(
        CommandCase command,
        string vin,
        IReadOnlyDictionary<string, string> parameters,
        PolestarCommandTokens tokens,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(vin);
        ArgumentNullException.ThrowIfNull(parameters);
        if (!Supported.Contains(command))
        {
            return Refused("Hisingen for Windows cannot send this command yet.");
        }

        if (NeedsCommandToken(command))
        {
            if (string.IsNullOrWhiteSpace(tokens.CommandToken))
            {
                return Refused("Authorize remote commands in Settings first.");
            }

            var (method, message) = InvocationRequest(command, vin, parameters);
            if (message is null)
            {
                return Refused(method);
            }

            var host = await InvocationHostAsync(tokens.CommandToken, cancellationToken).ConfigureAwait(false);
            if (host is null)
            {
                return Refused("Polestar's command service could not be found. Nothing was sent.");
            }

            var (replyMessage, replyRefusal, _) = await CallAsync(new Uri(host, $"/{Invocation}/{method}"), message, vin,
                tokens.CommandToken, cancellationToken).ConfigureAwait(false);
            return replyRefusal is { } refusal ? Refused(refusal) : InvocationResult(replyMessage!);
        }

        if (OtaCases.Contains(command))
        {
            return await OtaAsync(command, vin, parameters, tokens.AccessToken, cancellationToken)
                .ConfigureAwait(false);
        }

        return await ChronosAsync(command, vin, parameters, tokens.AccessToken, cancellationToken)
            .ConfigureAwait(false);
    }

    // MARK: - Vehicle invocations

    private static (string Method, ProtoWriter? Message) InvocationRequest(
        CommandCase command, string vin, IReadOnlyDictionary<string, string> parameters)
    {
        ProtoWriter Request() => new ProtoWriter().Message(1, new ProtoWriter().String(1, vin));
        switch (command)
        {
            case CommandCase.StartClimate:
                var temperature = AutomaticTemperature;
                if (parameters.TryGetValue("temperature", out var text))
                {
                    if (!CommandParameters.IsClimateTemperature(text)
                        || !float.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var degrees))
                    {
                        return ("Choose a climate temperature between 16 and 30 degrees in half-degree steps.", null);
                    }

                    temperature = degrees;
                }

                var climate = Request().Int(2, 1).Float(3, temperature);
                foreach (var (name, field) in new[]
                {
                    ("frontRightSeat", 4), ("frontLeftSeat", 5), ("rearRightSeat", 6),
                    ("rearLeftSeat", 7), ("steeringWheel", 8)
                })
                {
                    if (!parameters.TryGetValue(name, out var raw)) continue;
                    if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var level)
                        || level is < 0 or > 3)
                    {
                        return ("Choose a heating level between off and high.", null);
                    }
                    climate.Int(field, level + 1);
                }
                return ("ClimatizationStart", climate);
            case CommandCase.StopClimate:
                return ("ClimatizationStop", Request());
            case CommandCase.StartPreCleaning:
                return ("PreCleaning", Request().Int(2, 1));
            case CommandCase.StopPreCleaning:
                return ("PreCleaning", Request().Int(2, 0));
            case CommandCase.Lock:
                return ("Lock", Request().Int(2, 0));
            case CommandCase.Unlock:
                return ("Unlock", Request().Int(2, 0));
            case CommandCase.UnlockTrunk:
                return ("Unlock", Request().Int(2, 1));
            case CommandCase.OpenTailgate:
                return ("TailgateControl", Request().Int(2, 1));
            case CommandCase.CloseTailgate:
                return ("TailgateControl", Request().Int(2, 2));
            case CommandCase.OpenWindows:
                return ("WindowControl", Request().Int(2, 1));
            case CommandCase.CloseWindows:
                return ("WindowControl", Request().Int(2, 2));
            case CommandCase.HonkAndFlash:
                return ("HonkFlash", Request().Int(2, 0));
            case CommandCase.HonkHorn:
                return ("HonkFlash", Request().Int(2, 1));
            case CommandCase.FlashLights:
                return ("HonkFlash", Request().Int(2, 2));
            default:
                return ("Hisingen for Windows cannot send this command yet.", null);
        }
    }

    private static PolestarCommandResult InvocationResult(byte[] body)
    {
        var outer = ProtoMessage.TryParse(body) ?? throw Unknown("The reply could not be read.");
        var response = outer.Number(3) is null && outer.Data(1) is { } nested
            ? ProtoMessage.TryParse(nested) ?? throw Unknown("The reply could not be read.")
            : outer;
        return response.Number(3) switch
        {
            1 => Accepted("invocation"),
            4 => Delivered("invocation"),
            6 => Completed("invocation"),
            9 => Refused("The car's privacy setting prevented this command."),
            10 => Refused("The car is in a mode that prevents this command."),
            12 => Refused("Another command for the car conflicts with this one."),
            _ => throw Unknown("The reply did not say whether the car acted.")
        };
    }

    // MARK: - Charging and timer services

    private async Task<PolestarCommandResult> ChronosAsync(
        CommandCase command, string vin, IReadOnlyDictionary<string, string> parameters,
        string accessToken, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(accessToken))
        {
            return Refused("Sign in again before sending this command.");
        }

        var requestId = Guid.NewGuid().ToString();
        var offsetMinutes = (long)zone.GetUtcOffset(now()).TotalMinutes;
        var request = new ProtoWriter().Message(1, new ProtoWriter()
            .String(1, requestId)
            .String(2, vin)
            .String(3, "RCS")
            .Message(4, new ProtoWriter().Int(1, offsetMinutes)));

        string path;
        int statusField;
        switch (command)
        {
            case CommandCase.SetChargeTarget:
                // The car enforces its own narrower range and says so when it refuses.
                var targetBounds = ChargeBoundsFor(vin);
                if (!Whole(parameters, "percent", 1, 100, out var percent)
                    || !targetBounds.AllowsTarget(percent))
                {
                    return Refused(
                        $"Choose a charge target between {targetBounds.TargetRange.Lower} and {targetBounds.TargetRange.Upper} percent.");
                }

                // Setting type 3 (custom) is the one that changes the car's target.
                request.Int(2, percent).Int(3, 3);
                (path, statusField) = ($"/{TargetSoc}/SetTargetSoc", 3);
                break;
            case CommandCase.SetAmpLimit:
                var ampBounds = ChargeBoundsFor(vin);
                if (!Whole(parameters, "amps", 1, 64, out var amps)
                    || !ampBounds.AllowsAmperage(amps))
                {
                    return Refused(
                        $"Choose a charging current between {ampBounds.AmperageRange.Lower} and {ampBounds.AmperageRange.Upper} amps.");
                }

                request.Int(2, amps);
                (path, statusField) = ($"/{AmpLimit}/SetAmpLimit", 3);
                break;
            case CommandCase.StartChargingOverride:
                (path, statusField) = ($"/{ChargeNow}/StartOverrideChargeTimer", 3);
                break;
            case CommandCase.StopChargingOverride:
                (path, statusField) = ($"/{ChargeNow}/StopOverrideChargeTimer", 3);
                break;
            case CommandCase.SetGlobalChargeTimer:
                if (!TimerParameters(parameters, out var start, out var stop, out var active, out var days, true)
                    || stop is null || days.Length != 0)
                {
                    return Refused("Choose valid start and stop times for the daily charging timer.");
                }

                request.Message(2, new ProtoWriter().Message(1, DailyTime(start, offsetMinutes))
                    .Message(2, DailyTime(stop.Value, offsetMinutes)).Int(3, active ? 1 : 0)).Int(3, 0);
                (path, statusField) = ($"/{ChargeTimer}/SetGlobalChargeTimer", 2);
                break;
            case CommandCase.SetClimateTimer:
                if (!TimerParameters(parameters, out var ready, out _, out var enabled, out var weekdays, false)
                    || (parameters.TryGetValue("index", out _) && !Whole(parameters, "index", 0, 31, out _)))
                {
                    return Refused("Choose a valid climate timer and weekdays.");
                }

                var timer = new ProtoWriter();
                if (parameters.TryGetValue("id", out var timerId) && !string.IsNullOrWhiteSpace(timerId))
                {
                    timer.String(1, timerId);
                }
                var index = Whole(parameters, "index", 0, 31, out var parsedIndex) ? parsedIndex : 0;
                timer.Int(2, index).Message(3, DailyTime(ready, offsetMinutes)).Int(4, enabled ? 1 : 0)
                    .Int(5, weekdays.Length > 0 ? 1 : 0);
                if (weekdays.Length > 0)
                {
                    timer.Bytes(6, weekdays);
                }
                request.Message(2, timer);
                (path, statusField) = ($"/{ClimateTimer}/SetTimers", 3);
                break;
            case CommandCase.DeleteClimateTimer:
                if (!parameters.TryGetValue("id", out var id) || string.IsNullOrWhiteSpace(id))
                {
                    return Refused("Choose the timer to delete.");
                }

                request.String(2, id);
                (path, statusField) = ($"/{ClimateTimer}/DeleteTimer", 1);
                break;
            case CommandCase.CreateChargeLocationAtCar:
                if (!parameters.TryGetValue("alias", out var alias) || string.IsNullOrWhiteSpace(alias))
                {
                    return Refused("Enter a name for the saved place.");
                }

                // The backend pins the location to the car's current GPS position.
                request.String(2, alias.Trim());
                if (parameters.TryGetValue("amps", out _))
                {
                    if (!Whole(parameters, "amps", 0, 64, out var createAmps))
                    {
                        return Refused("Choose a valid charging current for the saved place.");
                    }

                    if (createAmps > 0)
                    {
                        var createBounds = ChargeBoundsFor(vin);
                        if (!createBounds.AllowsAmperage(createAmps))
                        {
                            return Refused(
                                $"Choose a charging current between {createBounds.AmperageRange.Lower} and {createBounds.AmperageRange.Upper} amps.");
                        }

                        request.Int(3, createAmps);
                    }
                }

                if (Whole(parameters, "soc", 0, 100, out var createSoc) && createSoc > 0)
                {
                    request.Int(4, createSoc);
                }

                if (parameters.TryGetValue("optimisedCharging", out var optimisedText)
                    && bool.TryParse(optimisedText, out var optimised) && optimised)
                {
                    request.Int(5, 1);
                }

                (path, statusField) = ($"/{ChargeLocation}/CreateAtTheCarLocation", 1);
                break;
            case CommandCase.UpdateChargeLocationAlias:
                if (!ChargeLocationId(parameters, out var renameId)
                    || !parameters.TryGetValue("alias", out var renamed) || string.IsNullOrWhiteSpace(renamed))
                {
                    return Refused("Choose the saved place and enter a new name.");
                }

                request.String(2, renameId).String(3, renamed.Trim());
                (path, statusField) = ($"/{ChargeLocation}/UpdateAlias", 1);
                break;
            case CommandCase.UpdateChargeLocationAmpLimit:
                var locationBounds = ChargeBoundsFor(vin);
                if (!ChargeLocationId(parameters, out var ampId)
                    || !Whole(parameters, "amps", 0, 64, out var locationAmps)
                    || (locationAmps > 0 && !locationBounds.AllowsAmperage(locationAmps)))
                {
                    return Refused(
                        $"Choose 0 (no limit) or a current between {locationBounds.AmperageRange.Lower} and {locationBounds.AmperageRange.Upper} amps.");
                }

                request.String(2, ampId).Int(3, locationAmps);
                (path, statusField) = ($"/{ChargeLocation}/UpdateAmpLimit", 1);
                break;
            case CommandCase.UpdateChargeLocationMinimumSoc:
                if (!ChargeLocationId(parameters, out var socId)
                    || !Whole(parameters, "percent", 0, 100, out var locationSoc))
                {
                    return Refused("Choose a minimum charge between 0 and 100 percent.");
                }

                request.String(2, socId).Int(3, locationSoc);
                (path, statusField) = ($"/{ChargeLocation}/UpdateMinimumSoc", 1);
                break;
            case CommandCase.SetChargeLocationOptimisedCharging:
                if (!ChargeLocationId(parameters, out var optimisedId)
                    || !parameters.TryGetValue("enabled", out var enabledText)
                    || !bool.TryParse(enabledText, out var optimisedEnabled))
                {
                    return Refused("Choose whether optimised charging is on.");
                }

                request.String(2, optimisedId).Int(3, optimisedEnabled ? 1 : 0);
                (path, statusField) = ($"/{ChargeLocation}/UpdateOptimizedSetting", 1);
                break;
            case CommandCase.DeleteChargeLocation:
                if (!ChargeLocationId(parameters, out var deleteId))
                {
                    return Refused("Choose the saved place to delete.");
                }

                request.String(2, deleteId);
                (path, statusField) = ($"/{ChargeLocation}/DeleteLocation", 1);
                break;
            default:
                return Refused("Hisingen for Windows cannot send this command yet.");
        }

        var (chronosMessage, chronosRefusal, _) = await CallAsync(new Uri(new Uri(PccsEndpoint), path), request, vin, accessToken,
            cancellationToken).ConfigureAwait(false);
        if (chronosRefusal is { } refusal)
        {
            return Refused(refusal);
        }

        var message = ProtoMessage.TryParse(chronosMessage!) ?? throw Unknown("The reply could not be read.");
        if (command == CommandCase.DeleteClimateTimer)
        {
            return message.Number(1) is > 0 ? Completed(requestId) : throw Unknown("The timer was not confirmed.");
        }

        if (command is CommandCase.StartChargingOverride or CommandCase.StopChargingOverride
            && message.Number(1) is > 0)
        {
            return Accepted(requestId);
        }

        return message.Number(statusField) switch
        {
            1 => Accepted(requestId),
            2 => Delivered(requestId),
            3 or 4 or 8 => Completed(requestId),
            5 => Refused("The car is offline. Try again when it wakes up."),
            6 => Refused("The car reported an error with this command."),
            7 => Refused("The command failed. Try again."),
            _ => throw Unknown("The reply did not say whether the car acted.")
        };
    }

    // MARK: - Software scheduler

    /// <summary>
    /// Schedules, installs or cancels a software update. All three writes address the update by
    /// the id the car's software read returns; the scheduler accepts installs only once the
    /// download has finished, so a state the scheduler would reject is refused before any send.
    /// </summary>
    private async Task<PolestarCommandResult> OtaAsync(
        CommandCase command, string vin, IReadOnlyDictionary<string, string> parameters,
        string accessToken, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(accessToken))
        {
            return Refused("Sign in again before sending this command.");
        }

        var host = await InvocationHostAsync(accessToken, cancellationToken).ConfigureAwait(false);
        if (host is null)
        {
            return Refused("Polestar's command service could not be found. Nothing was sent.");
        }

        var software = await ReadSoftwareAsync(host, vin, accessToken, cancellationToken)
            .ConfigureAwait(false);
        if (software.Id is null)
        {
            return Refused(command == CommandCase.CancelOta
                ? "No scheduled software installation was found."
                : software.Refusal ?? "No software update is waiting to be installed on this vehicle.");
        }

        var installable = software.State is 3 or 10 or 12;
        if (command != CommandCase.CancelOta && !installable)
        {
            return Refused(SoftwareNotInstallable(software.State));
        }

        var request = new ProtoWriter().String(1, vin);
        string method;
        switch (command)
        {
            case CommandCase.ScheduleOta:
                if (!Whole(parameters, "minutes", 2, 10_080, out var minutes))
                {
                    return Refused("A software installation can only be scheduled between 2 minutes and 7 days from now.");
                }

                request.Int(2, minutes).String(3, software.Id);
                method = "Schedule";
                break;
            case CommandCase.InstallOtaNow:
                request.String(2, software.Id);
                method = "InstallNow";
                break;
            default:
                request.String(2, software.Id);
                method = "CancelSchedule";
                break;
        }

        var (reply, refusal, _) = await CallAsync(new Uri(host, $"{OtaScheduler}/{method}"),
            request, vin, accessToken, cancellationToken, RpcCompletion.UnaryRead).ConfigureAwait(false);
        if (refusal is not null)
        {
            return Refused(refusal);
        }

        var outer = reply is null ? null : ProtoMessage.TryParse(reply);
        var scheduler = outer?.Data(1) is { } nested ? ProtoMessage.TryParse(nested) : null;
        return scheduler?.Number(1) switch
        {
            1 or 2 => Completed("ota-" + Guid.NewGuid().ToString("N")),
            3 => Delivered("ota-" + Guid.NewGuid().ToString("N")),
            _ => throw Unknown("The software scheduler did not confirm the request.")
        };
    }

    /// <summary>
    /// Reads the update id from GetSoftwareInfo and, when that read has nothing to report, from
    /// the scheduler's own schedule. A missing id is reported as an absent update, never guessed.
    /// </summary>
    private async Task<(string? Id, ulong? State, DateTimeOffset? ScheduledAt, string? Refusal)>
        ReadSoftwareAsync(Uri host, string vin, string accessToken, CancellationToken cancellationToken)
    {
        string? id = null;
        ulong? state = null;
        DateTimeOffset? scheduledAt = null;

        var (infoBody, infoRefusal, _) = await CallAsync(
            new Uri(host, OtaDiscovery + "/GetSoftwareInfo"),
            new ProtoWriter().String(1, vin).String(2, SoftwareLocale()),
            vin, accessToken, cancellationToken, RpcCompletion.FirstSnapshot).ConfigureAwait(false);
        if (infoBody is not null
            && ProtoMessage.TryParse(infoBody)?.Data(1) is { } payloadData
            && ProtoMessage.TryParse(payloadData) is { } payload)
        {
            if (payload.Data(1) is { } idBytes)
            {
                id = Encoding.UTF8.GetString(idBytes).Trim();
            }

            state = payload.Number(4);
        }

        var (scheduleBody, scheduleRefusal, _) = await CallAsync(
            new Uri(host, OtaScheduler + "/GetSchedule"),
            new ProtoWriter().String(1, vin),
            vin, accessToken, cancellationToken, RpcCompletion.FirstSnapshot).ConfigureAwait(false);
        if (scheduleBody is not null
            && ProtoMessage.TryParse(scheduleBody)?.Data(1) is { } schedulerData
            && ProtoMessage.TryParse(schedulerData) is { } scheduler)
        {
            if (id is null && scheduler.Data(4) is { } scheduledId)
            {
                id = Encoding.UTF8.GetString(scheduledId).Trim();
            }

            if (scheduler.Number(1) == 2 && state is null)
            {
                state = 12;
            }

            if (scheduler.Data(3) is { } timestampData)
            {
                scheduledAt = Timestamp(ProtoMessage.TryParse(timestampData));
            }
        }

        return (string.IsNullOrWhiteSpace(id) ? null : id, state, scheduledAt,
            id is null && infoRefusal is not null && scheduleRefusal is not null ? infoRefusal : null);
    }

    private string SoftwareLocale()
    {
        try
        {
            var locale = softwareLocale()?.Trim();
            return string.IsNullOrEmpty(locale) ? "en" : locale;
        }
        catch (InvalidOperationException)
        {
            return "en";
        }
    }

    private static DateTimeOffset? Timestamp(ProtoMessage? message)
    {
        if (message?.Number(1) is not { } seconds || seconds > 253402300799)
        {
            return null;
        }

        return DateTimeOffset.FromUnixTimeSeconds((long)seconds);
    }

    private static string SoftwareNotInstallable(ulong? state) => state switch
    {
        1 => "The update is offered but has not downloaded yet. The car downloads it on its own; installation can only start afterwards.",
        2 => "The update is still downloading to the vehicle. Try again once it has finished.",
        4 => "The download failed. The vehicle retries on its own; installation can only start once it completes.",
        5 or 6 or 13 => "The vehicle is already installing this update.",
        15 => "The update has been announced but not authorized for download yet. Installation can only start afterwards.",
        _ => "The vehicle cannot install a software update right now."
    };

    private static bool ChargeLocationId(IReadOnlyDictionary<string, string> parameters, out string id)
    {
        id = parameters.TryGetValue("id", out var value) ? value.Trim() : string.Empty;
        return id.Length > 0;
    }

    private static ProtoWriter DailyTime((int Hour, int Minute) time, long offsetMinutes) => new ProtoWriter().Int(1, time.Hour).Int(2, time.Minute)
            .Message(3, new ProtoWriter().Int(1, offsetMinutes));

    private static bool TimerParameters(IReadOnlyDictionary<string, string> parameters,
        out (int Hour, int Minute) start, out (int Hour, int Minute)? stop,
        out bool active, out byte[] weekdays, bool requireStop)
    {
        start = default;
        stop = null;
        active = true;
        weekdays = [];
        if (parameters.TryGetValue("active", out var activeText) && !bool.TryParse(activeText, out active))
        {
            return false;
        }

        if (parameters.TryGetValue("start", out var startText))
        {
            if (!Time(startText, out start)) return false;
        }
        else if (Whole(parameters, "hour", 0, 23, out var hour)
            && Whole(parameters, "minute", 0, 59, out var minute))
        {
            start = ((int)hour, (int)minute);
        }
        else return false;

        if (parameters.TryGetValue("stop", out var stopText))
        {
            if (!Time(stopText, out var parsed)) return false;
            stop = parsed;
        }
        else if (requireStop) return false;

        if (parameters.TryGetValue("weekdays", out var days) && !string.IsNullOrWhiteSpace(days))
        {
            var parsed = new List<byte>();
            foreach (var day in days.Split(','))
            {
                var number = day.Trim().ToLowerInvariant() switch
                {
                    "mon" => 1,
                    "tue" => 2,
                    "wed" => 3,
                    "thu" => 4,
                    "fri" => 5,
                    "sat" => 6,
                    "sun" => 7,
                    _ => 0
                };
                if (number == 0 || parsed.Contains((byte)number)) return false;
                parsed.Add((byte)number);
            }
            weekdays = parsed.ToArray();
        }
        return true;
    }

    private static bool Time(string value, out (int Hour, int Minute) time)
    {
        time = default;
        var parts = value.Split(':');
        if (parts.Length != 2 || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var hour)
            || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var minute)
            || hour is < 0 or > 23 || minute is < 0 or > 59) return false;
        time = (hour, minute);
        return true;
    }

    // MARK: - Transport

    private enum RpcCompletion { Command, UnaryRead, FirstSnapshot }

    private async Task<(byte[]? Message, string? Refusal, int UnauthorizedStatus)> CallAsync(
        Uri uri, ProtoWriter message, string vin, string token, CancellationToken cancellationToken,
        RpcCompletion completion = RpcCompletion.Command)
    {
        var body = message.ToArray();
        var frame = new byte[GrpcFrameDecoder.PrefixLength + body.Length];
        BinaryPrimitives.WriteUInt32BigEndian(frame.AsSpan(1, 4), (uint)body.Length);
        body.CopyTo(frame, GrpcFrameDecoder.PrefixLength);

        using var request = new HttpRequestMessage(HttpMethod.Post, uri)
        {
            Version = HttpVersion.Version20,
            VersionPolicy = HttpVersionPolicy.RequestVersionExact,
            Content = new ByteArrayContent(frame)
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/grpc");
        request.Headers.TryAddWithoutValidation("User-Agent", "grpc-java-okhttp/1.68.2");
        request.Headers.TE.Add(new TransferCodingWithQualityHeaderValue("trailers"));
        request.Headers.TryAddWithoutValidation("grpc-accept-encoding", "identity");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.TryAddWithoutValidation("vin", vin);

        cancellationToken.ThrowIfCancellationRequested();
        using var timer = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timer.CancelAfter(deadline);
        byte[]? last = null;
        try
        {
            using var response = await http
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timer.Token)
                .ConfigureAwait(false);
            if (response.StatusCode != HttpStatusCode.OK)
            {
                if (response.StatusCode is HttpStatusCode.RequestTimeout or HttpStatusCode.GatewayTimeout
                    || (int)response.StatusCode >= 500)
                {
                    throw Unknown("Polestar did not confirm the command.");
                }

                return (null, $"Polestar refused the request (HTTP {(int)response.StatusCode}).",
                    response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden
                        ? (int)response.StatusCode : 0);
            }

            // A refusal with no messages arrives as headers only.
            if (Status(response.Headers) is { } early and not 0)
            {
                return (null, Refusal(early, Detail(response.Headers), completion != RpcCompletion.Command),
                    early == 16 ? 401 : 0);
            }

            await using var stream = await response.Content.ReadAsStreamAsync(timer.Token).ConfigureAwait(false);
            var prefix = new byte[GrpcFrameDecoder.PrefixLength];
            while (await ReadExactlyAsync(stream, prefix, timer.Token).ConfigureAwait(false))
            {
                var length = BinaryPrimitives.ReadUInt32BigEndian(prefix.AsSpan(1, 4));
                if (prefix[0] != 0 || length > MaxMessageBytes)
                {
                    throw Unknown("The reply could not be read.");
                }

                var next = new byte[length];
                if (length > 0 && !await ReadExactlyAsync(stream, next, timer.Token).ConfigureAwait(false))
                {
                    throw Unknown("The reply was cut short.");
                }

                last = next;
                if (completion == RpcCompletion.FirstSnapshot)
                {
                    return (last, null, 0);
                }
            }

            var status = Status(response.TrailingHeaders) ?? Status(response.Headers);
            if (status is { } final && final != 0
                && !(completion == RpcCompletion.Command && final == DeadlineExceeded && last is not null))
            {
                var detail = Detail(response.TrailingHeaders) ?? Detail(response.Headers);
                return (null, Refusal(final, detail, completion != RpcCompletion.Command),
                    final == 16 ? 401 : 0);
            }

            return last is not null && status is not null
                ? (last, null, 0)
                : throw Unknown("The service closed without a result.");
        }
        catch (CommandOutcomeUnknownException)
        {
            throw;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // Our own deadline. A reply that already arrived carries the command's status.
            return completion == RpcCompletion.Command && last is not null
                ? (last, null, 0) : throw Unknown("No answer arrived in time.");
        }
        catch (HttpRequestException exception) when (exception.HttpRequestError
            is HttpRequestError.NameResolutionError
                or HttpRequestError.SecureConnectionError or HttpRequestError.VersionNegotiationError)
        {
            return (null, "Polestar could not be reached. Nothing was sent.", 0);
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException)
        {
            throw Unknown("The connection dropped before a result arrived.");
        }
    }

    private async Task<Uri?> InvocationHostAsync(string token, CancellationToken cancellationToken)
        => await InvocationHostAsync(token, null, cancellationToken).ConfigureAwait(false);

    private async Task<Uri?> InvocationHostAsync(
        string token, string? alternateToken, CancellationToken cancellationToken)
    {
        if (invocationHost is { } cached && now() < invocationHostExpiry)
        {
            return cached;
        }

        var tokens = string.IsNullOrWhiteSpace(alternateToken)
            || string.Equals(token, alternateToken, StringComparison.Ordinal)
            ? new[] { token }
            : new[] { token, alternateToken };
        foreach (var candidate in tokens)
        {
            foreach (var accept in new[]
            {
                "application/volvo.cloud.cnepmob.v2+json", "application/volvo.cloud.cnepmob.v1+json"
            })
            {
                try
                {
                    using var request = new HttpRequestMessage(HttpMethod.Get, DiscoveryEndpoint);
                    request.Headers.TryAddWithoutValidation("Accept", accept);
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", candidate);
                    using var timer = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    timer.CancelAfter(deadline);
                    using var response = await http.SendAsync(request, timer.Token).ConfigureAwait(false);
                    if (!response.IsSuccessStatusCode)
                    {
                        continue;
                    }

                    var json = await response.Content.ReadAsStringAsync(timer.Token).ConfigureAwait(false);
                    if (HostFrom(json) is { } host)
                    {
                        invocationHost = host;
                        invocationHostExpiry = now() + TimeSpan.FromHours(12);
                        return host;
                    }
                }
                catch (Exception exception) when (exception is HttpRequestException or JsonException
                    or OperationCanceledException && !cancellationToken.IsCancellationRequested)
                {
                    // Nothing has been sent to the car yet, so the next version is safe to try.
                }
            }
        }

        return null;
    }

    private static Uri? HostFrom(string json)
    {
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Object
            || !document.RootElement.TryGetProperty("c3", out var c3)
            || c3.ValueKind != JsonValueKind.Object
            || !c3.TryGetProperty("grpcHost", out var host) || host.ValueKind != JsonValueKind.String
            || !c3.TryGetProperty("grpcPort", out var port) || !port.TryGetInt32(out var number)
            || number is < 1 or > 65_535
            || host.GetString() is not { Length: > 0 } name
            || Uri.CheckHostName(name) == UriHostNameType.Unknown
            || !name.All(character => char.IsAsciiLetterOrDigit(character) || character is '.' or '-'))
        {
            return null;
        }

        return new UriBuilder(Uri.UriSchemeHttps, name, number).Uri;
    }

    private static async Task<bool> ReadExactlyAsync(
        Stream stream, byte[] buffer, CancellationToken cancellationToken)
    {
        var read = 0;
        while (read < buffer.Length)
        {
            var count = await stream.ReadAsync(buffer.AsMemory(read), cancellationToken).ConfigureAwait(false);
            if (count == 0)
            {
                return read == 0 ? false : throw Unknown("The reply was cut short.");
            }

            read += count;
        }

        return true;
    }

    private static int? Status(HttpHeaders headers) =>
        headers.TryGetValues("grpc-status", out var values)
        && int.TryParse(values.FirstOrDefault(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var status)
            ? status : null;

    /// <summary>
    /// Provider trailers are an untrusted carrier. Only deliberately fixed, human-readable
    /// phrases are eligible for display; opaque values are never echoed.
    /// </summary>
    private static string? Detail(HttpHeaders headers)
    {
        if (!headers.TryGetValues("grpc-message", out var values)
            || values.FirstOrDefault() is not { Length: > 0 } text)
        {
            return null;
        }

        string decoded;
        try
        {
            decoded = Uri.UnescapeDataString(text);
        }
        catch (UriFormatException)
        {
            return null;
        }

        return string.Equals(decoded.Trim(), "The car is driving", StringComparison.Ordinal)
            ? "The car is driving"
            : null;
    }

    /// <summary>
    /// A failed read cannot have changed the car, so an unrecognized or deadline status is still a
    /// refusal. A command without a settled reply keeps an unknown outcome instead.
    /// </summary>
    private static string Refusal(int status, string? detail, bool read = false) => status switch
    {
        3 => detail ?? (read ? "Polestar rejected the read as invalid." : "Polestar rejected the request as invalid."),
        4 when read => detail ?? "Polestar did not answer in time.",
        5 => detail ?? (read ? "Polestar found nothing to read." : "Polestar found nothing for this command to act on."),
        7 => detail ?? (read
            ? "Your Polestar account is not permitted to read this vehicle."
            : "Your Polestar account is not permitted to run this command."),
        9 => detail ?? (read
            ? "The car is not in a state where this reading is available."
            : "The car is not in a state where this command can run now."),
        12 => read ? "This car's service does not offer this reading." : "This car's service does not offer the command.",
        16 => detail ?? (read
            ? "Polestar did not accept the authorization. Authorize the account again."
            : "Polestar did not accept the authorization. Authorize remote commands again."),
        _ when read => detail ?? "Polestar could not complete the read.",
        _ => throw Unknown("The service did not say whether the car acted.")
    };

    private static CommandOutcomeUnknownException Unknown(string message) => new(message);

    private static PolestarCommandResult Accepted(string reference) =>
        Succeeded(reference, Commands.ProviderCommandStage.Accepted);

    private static PolestarCommandResult Delivered(string reference) =>
        Succeeded(reference, Commands.ProviderCommandStage.Delivered);

    private static PolestarCommandResult Completed(string reference) =>
        Succeeded(reference, Commands.ProviderCommandStage.Completed);

    private static PolestarCommandResult Succeeded(string reference, Commands.ProviderCommandStage stage) =>
        new(true, "polestar-" + (reference == "invocation" ? Guid.NewGuid().ToString("N") : reference), null, stage);

    private static PolestarCommandResult Refused(string reason) => new(false, null, reason);

    private VehicleChargeBounds ChargeBoundsFor(string vin) =>
        chargeBoundsByVin.TryGetValue(vin, out var bounds) ? bounds : VehicleChargeBounds.Fallback;

    private static bool Whole(
        IReadOnlyDictionary<string, string> parameters, string name, int minimum, int maximum, out int value)
    {
        value = 0;
        return parameters.TryGetValue(name, out var text)
            && int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value)
            && value >= minimum && value <= maximum;
    }
}

/// <summary>
/// The provider sink the app sends Polestar commands through. It fetches the tokens a command
/// needs, sends it once and reports what the service said. Consent, capability, owner checks and
/// receipts stay with the command authority and router.
/// </summary>
public sealed class PolestarLiveCommandSink : IProviderCommandSink
{
    private readonly PolestarCommandClient client;
    private readonly Func<string, bool, CancellationToken, Task<PolestarCommandTokens>> tokens;

    /// <param name="tokens">Given an account id and whether the command client is needed, returns
    /// the tokens to use. It leaves the command token null when that grant is missing.</param>
    public PolestarLiveCommandSink(
        PolestarCommandClient client,
        Func<string, bool, CancellationToken, Task<PolestarCommandTokens>> tokens)
    {
        this.client = client ?? throw new ArgumentNullException(nameof(client));
        this.tokens = tokens ?? throw new ArgumentNullException(nameof(tokens));
    }

    public async Task<ProviderDelivery> SendAsync(
        CommandCase command,
        Trips.TripHistoryScope scope,
        IReadOnlyDictionary<string, string> parameters,
        Security.CredentialGrant grant,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        cancellationToken.ThrowIfCancellationRequested();
        if (!string.Equals(scope.Provider, PolestarProvider.ProviderName, StringComparison.OrdinalIgnoreCase))
        {
            return new ProviderDelivery(false, null, "wrong_provider");
        }

        var requiredGrant = ProviderCommandCatalog.Binding(
            PolestarProvider.ProviderName, command)?.Grant ?? Security.CredentialGrant.Write;
        if (!ProviderCommandCatalog.SatisfiesGrant(grant, requiredGrant))
        {
            return new ProviderDelivery(false, null, requiredGrant == Security.CredentialGrant.Write
                ? "write_grant_required"
                : "read_grant_required");
        }

        if (!Supports(command, scope))
        {
            return new ProviderDelivery(false, null, $"unsupported:{scope.Provider}:{command}");
        }

        PolestarCommandTokens held;
        try
        {
            held = await tokens(scope.AccountId, PolestarCommandClient.NeedsCommandToken(command),
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException or TimeoutException)
        {
            return new ProviderDelivery(false, null,
                "rejected:Polestar could not be reached to renew sign-in. Nothing was sent.");
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return new ProviderDelivery(false, null,
                "rejected:Polestar sign-in could not be renewed. Nothing was sent.");
        }

        var result = await client.SendAsync(command, scope.Vin, parameters, held, cancellationToken)
            .ConfigureAwait(false);
        return result.Accepted
            ? new ProviderDelivery(true, result.Receipt, null, result.Stage)
            : new ProviderDelivery(false, null, "rejected:" + result.Refusal);
    }

    public bool Supports(CommandCase command, Trips.TripHistoryScope scope) =>
        string.Equals(scope.Provider, PolestarProvider.ProviderName, StringComparison.OrdinalIgnoreCase)
        && PolestarCommandClient.Supported.Contains(command);
}
