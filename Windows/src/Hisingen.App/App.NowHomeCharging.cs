using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using Hisingen.App.Platform;
using Hisingen.App.Views;
using Hisingen.App.Views.Settings;
using Hisingen.Domain;
using Hisingen.Persistence.Commands;
using Hisingen.Persistence.Energy;
using Hisingen.Persistence.History;
using Hisingen.Persistence.Preferences;
using Hisingen.Persistence.Security;
using Hisingen.Persistence.Trips;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;

namespace Hisingen.App;

public sealed partial class App
{
    private static readonly PreferenceDescriptor<string> SavedHomeAssistantEndpoint =
        new("validated_home_assistant_endpoint", string.Empty, value => value);
    private static readonly PreferenceDescriptor<string> PairedNowCharger =
        new("now_paired_charger", string.Empty, value => value);
    private static readonly PreferenceDescriptor<string> PendingHomeChargerAction =
        new("pending_home_charger_action", string.Empty, value => value);
    private static readonly PreferenceDescriptor<string> SavedPlanRecord =
        new("home_charging_plan_record", string.Empty, value => value);
    private static readonly PreferenceDescriptor<string> DirectChargerSource =
        new("direct_charger_source", string.Empty,
            value => value is "easee" or "zaptec" or "nexblue" ? value : string.Empty);
    private static readonly PreferenceDescriptor<string> DirectEaseeAccount =
        new("direct_charger_easee_account", string.Empty, value => value.Trim());
    private static readonly PreferenceDescriptor<string> DirectZaptecAccount =
        new("direct_charger_zaptec_account", string.Empty, value => value.Trim());
    private static readonly PreferenceDescriptor<string> DirectNexBlueAccount =
        new("direct_charger_nexblue_account", string.Empty, value => value.Trim());
    private static readonly PreferenceDescriptor<string> DirectSessionImportAt =
        new("direct_charger_session_import_at", string.Empty, value => value, nonSecretIdentityKey: true);

    private sealed record NowChargerPair(
        string Id, string Name, HomeChargerEntityMap Entities, string Endpoint,
        double NetworkFeeOrePerKwh = 0, string? DirectProvider = null);
    private sealed record AwaitingCharger(ChargerAction Action, DateTimeOffset Deadline, ActionReceipt? Receipt = null);
    private sealed record DirectChargerRead(HomeChargerTelemetry Telemetry, DateTimeOffset ReadAt);
    private readonly ConcurrentDictionary<PreferenceScope, AwaitingCharger> awaitingChargers = new();
    private readonly Dictionary<string, IDirectChargerProvider> directChargerProviders =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, IReadOnlyList<DirectChargerSummary>> directChargerCatalog =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<(string Source, string ChargerId), DirectChargerRead>
        directChargerReads = new();
    private int homeChargerDispatching;
    private static readonly TimeSpan PlanStatusLifetime = TimeSpan.FromMinutes(30);
    private (NowChargerPair? Pair, HomeChargingPlanStatus? Status, DateTimeOffset ReadAt) heldPlanStatus;

    /// <summary>The plan status last read for the selected car's charger. Another pairing's status,
    /// or one Home Assistant has not confirmed for <see cref="PlanStatusLifetime"/>, reads as
    /// absent instead of as the current plan.</summary>
    private HomeChargingPlanStatus? homeChargingPlanStatus
    {
        get => session?.SelectedScope() is { } scope && heldPlanStatus.Pair == ReadNowChargerPair(scope)
            && DateTimeOffset.UtcNow - heldPlanStatus.ReadAt < PlanStatusLifetime
                ? heldPlanStatus.Status : null;
        set => heldPlanStatus = (
            session?.SelectedScope() is { } scope ? ReadNowChargerPair(scope) : null,
            value, DateTimeOffset.UtcNow);
    }

    private int homeChargingPlanDispatching;

    private static string ChargerIdentifier(string key, string fallback) => key;

    internal async Task RequestNowChargerActionAsync(string vehicleId, NowHomeChargerAction action)
    {
        if (session?.SelectedScope() is not { } scope || vehicleId != VehicleIdForCharger(scope)
            || action is not (NowHomeChargerAction.ChargeNow or NowHomeChargerAction.Resume
                or NowHomeChargerAction.Pause or NowHomeChargerAction.EditPlan))
        {
            RefuseChargerAction(
                "NowChargerSelectionChanged",
                "The selected car changed. Nothing was sent to the charger.");
            return;
        }

        if (action == NowHomeChargerAction.EditPlan)
        {
            try
            {
                await ShowHomeChargingPlanEditorAsync(vehicleId);
            }
            catch (Exception exception)
            {
                StartupLog.Write("home-charging-plan-editor", exception);
                RefuseChargerAction(
                    "NowChargerPlanUnavailable",
                    "The Home Assistant plan editor could not be opened.");
            }

            return;
        }

        if (ownerVerifier is not { } verifier
            || !TryGetPreference(PreferenceKeys.RemoteControlsConsent, false)
            || ReadNowChargerPair(scope) is not { } pair
            || preferences is not { } store)
        {
            RefuseChargerAction(
                "NowChargerActionUnavailable",
                "The charger command is unavailable. Check Home Charging settings and remote-command authorization.");
            return;
        }

        IDirectChargerProvider? directProvider = null;
        HomeAssistantSessionHost? host = null;
        Uri? endpoint = null;
        if (pair.DirectProvider is { Length: > 0 } source)
        {
            if (DirectProviderFor(source) is null)
            {
                RefuseChargerAction(
                    "NowChargerActionUnavailable",
                    "The charger account is not connected. Check Home Charging settings.");
                return;
            }

            directProvider = DirectProviderFor(source);
        }
        else if (homeAssistantSession is not { IsConfigured: true } assistant
            || !Uri.TryCreate(pair.Endpoint, UriKind.Absolute, out endpoint))
        {
            RefuseChargerAction(
                "NowChargerActionUnavailable",
                "The charger command is unavailable. Check Home Charging settings and remote-command authorization.");
            return;
        }
        else
        {
            host = assistant;
        }

        if (Interlocked.CompareExchange(ref homeChargerDispatching, 1, 0) != 0)
        {
            RefuseChargerAction(
                "NowChargerActionPending",
                "A charger action is still pending. Check its status before trying again.");
            return;
        }

        var intent = action == NowHomeChargerAction.Pause ? ChargerAction.Pause : ChargerAction.Start;
        var chargerScope = ChargerActionScope(pair);
        var admitted = false;
        try
        {
            if (PendingChargerAction(chargerScope, DateTimeOffset.UtcNow) is not null)
            {
                RefuseChargerAction(
                    "NowChargerActionPending",
                    "A charger action is still pending. Check its status before trying again.");
                return;
            }

            using var verificationTimeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            if (!await verifier.VerifyAsync(verificationTimeout.Token))
            {
                var state = (verifier as WindowsHelloOwnerVerifier)?.LastResult.State;
                RefuseChargerAction(state switch
                {
                    OwnerVerificationState.Unavailable => "NowChargerHelloUnavailable",
                    OwnerVerificationState.Cancelled => "NowChargerHelloCancelled",
                    OwnerVerificationState.Error => "NowChargerHelloFailed",
                    _ => "NowChargerHelloRefused"
                }, state switch
                {
                    OwnerVerificationState.Unavailable =>
                        "Windows Hello is unavailable on this device. Nothing was sent.",
                    OwnerVerificationState.Cancelled =>
                        "Owner verification was cancelled. Nothing was sent.",
                    OwnerVerificationState.Error =>
                        "Windows Hello could not be completed. Nothing was sent.",
                    _ => "Owner verification did not complete. Nothing was sent."
                });
                return;
            }

            if (session?.SelectedScope() != scope
                || !TryGetPreference(PreferenceKeys.RemoteControlsConsent, false)
                || ReadNowChargerPair(scope) != pair)
            {
                RefuseChargerAction(
                    "NowChargerSelectionChanged",
                    "The car, account or authorization changed. Nothing was sent to the charger.");
                return;
            }

            if (ReadChargerSnapshot(pair) is not { } current
                || !CanActOnCharger(current, intent, DateTimeOffset.UtcNow))
            {
                RefuseChargerAction(
                    "NowChargerCannotAct",
                    "The charger is not ready for that action. Its latest state is still shown.");
                return;
            }

            var at = DateTimeOffset.UtcNow;
            var pending = new AwaitingCharger(intent, at + HomeChargingConfirmation.Window);
            store.Set(PendingHomeChargerAction, JsonSerializer.Serialize(pending), chargerScope);
            awaitingChargers[chargerScope] = pending;
            admitted = true;
            Enqueue(PresentSettingsChange);
            using var transportTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            if (directProvider is not null)
            {
                var telemetry = directChargerReads.TryGetValue((pair.DirectProvider!, pair.Id), out var read)
                    ? read.Telemetry : await directProvider.TelemetryAsync(pair.Id, at, transportTimeout.Token);
                await directProvider.SendAsync(
                    intent == ChargerAction.Pause ? HomeChargerCommandKind.Pause : HomeChargerCommandKind.Start,
                    pair.Id, telemetry, transportTimeout.Token).ConfigureAwait(false);
                awaitingChargers[chargerScope] = pending;
            }
            else
            {
                var receipt = await host!.SendPairedChargerActionAsync(
                    pair.Id, pair.Entities, intent, transportTimeout.Token, endpoint!).ConfigureAwait(false);
                awaitingChargers[chargerScope] = pending with { Receipt = receipt };
            }

            Enqueue(OnRefreshRequested);
        }
        catch (Exception exception) when (admitted && IsDefinitiveChargerRefusal(exception))
        {
            ClearChargerAction(chargerScope);
            StartupLog.Write(
                ChargerIdentifier("now-charger-action", "home charger action"), exception);
            RefuseChargerAction(
                "NowChargerActionRefused",
                "The charger service refused the action. Nothing is confirmed.");
        }
        catch (OperationCanceledException) when (admitted)
        {
            StartupLog.Write(
                ChargerIdentifier("now-charger-action", "home charger action"), new TimeoutException(
                "The charger action did not receive a final reply."));
            RefuseChargerAction(
                "NowChargerActionUncertain",
                "The request may have reached the charger. Check its state before trying again.");
        }
        catch (Exception exception)
        {
            StartupLog.Write(
                ChargerIdentifier("now-charger-action", "home charger action"), exception);
            if (admitted)
            {
                Enqueue(OnRefreshRequested);
                RefuseChargerAction(
                    "NowChargerActionUncertain",
                    "The request may have reached the charger. Check its state before trying again.");
            }
        }
        finally
        {
            Interlocked.Exchange(ref homeChargerDispatching, 0);
            Enqueue(PresentSettingsChange);
        }
    }

    private void RefuseChargerAction(string key, string fallback) =>
        ReportFailure(ChargerIdentifier(
            "now-charger-action", "home charger action"), Localized(key, fallback));

    private static bool IsDefinitiveChargerRefusal(Exception exception) => exception is InvalidOperationException
        || (exception is HomeAssistantException assistant && assistant.Error.Kind is HomeAssistantFailure.InvalidAddress
            or HomeAssistantFailure.Unauthorized or HomeAssistantFailure.Forbidden or HomeAssistantFailure.NotFound)
        || (exception is HomeAssistantException
        { Error: { Kind: HomeAssistantFailure.Rejected, StatusCode: >= 400 and < 500 and not 408 } })
        || (exception is DirectChargerException direct
            && (direct.Failure is DirectChargerFailure.Unauthorized or DirectChargerFailure.Forbidden
                or DirectChargerFailure.NotFound
                || (direct.Failure == DirectChargerFailure.Rejected
                    && direct.StatusCode is >= 400 and < 500)));

    private static PreferenceScope ChargerActionScope(NowChargerPair pair) =>
        pair.DirectProvider is { Length: > 0 } source
            ? new PreferenceScope(PreferenceScopeKind.Vehicle, JsonSerializer.Serialize(new[]
            {
                "direct-charger", source, pair.Id
            }))
            : ChargerActionScopeFor(pair.Endpoint, pair.Id);

    private static PreferenceScope ChargerActionScopeFor(string endpoint, string chargerId) =>
        new(PreferenceScopeKind.Vehicle, JsonSerializer.Serialize(new[]
        {
            Uri.TryCreate(endpoint, UriKind.Absolute, out var uri)
                ? uri.GetLeftPart(UriPartial.Path).TrimEnd('/')
                : endpoint.TrimEnd('/'),
            chargerId
        }));

    private AwaitingCharger? PendingChargerAction(PreferenceScope chargerScope, DateTimeOffset now)
    {
        if (!awaitingChargers.TryGetValue(chargerScope, out var pending)
            && preferences?.Get(PendingHomeChargerAction, chargerScope) is { Length: > 0 } stored)
        {
            try
            {
                pending = JsonSerializer.Deserialize<AwaitingCharger>(stored);
            }
            catch (JsonException)
            {
                return null;
            }
        }

        return pending is { } action && now < action.Deadline ? action : null;
    }

    private void ClearChargerAction(PreferenceScope chargerScope)
    {
        preferences?.Set(PendingHomeChargerAction, string.Empty, chargerScope);
        awaitingChargers.TryRemove(chargerScope, out _);
    }

    private static string VehicleIdForCharger(TripHistoryScope scope) =>
        string.Join((char)31, scope.Provider, scope.AccountId, scope.Vin);

    private static bool CanActOnCharger(HomeAssistantChargerSnapshot snapshot, ChargerAction action, DateTimeOffset now) =>
        snapshot.HasVerifiedControl && snapshot.HasStatus && snapshot.HasReportedTime
        && VehicleFreshness.IsFresh(snapshot.ObservedAt, false, now)
        && (action == ChargerAction.Pause ? snapshot.State == ChargerState.Charging
            : snapshot.State is ChargerState.PluggedIn or ChargerState.WaitingForPower
                or ChargerState.WaitingForVehicle or ChargerState.DelayedStart or ChargerState.Finished);

    private static PreferenceScope ChargerScope(TripHistoryScope scope) =>
        new(PreferenceScopeKind.Vehicle, JsonSerializer.Serialize(new[] { scope.Provider, scope.AccountId, scope.Vin }));

    private NowChargerPair? ReadNowChargerPair(TripHistoryScope? scope)
    {
        if (scope is null || preferences is not { } store)
        {
            return null;
        }

        var payload = store.Get(PairedNowCharger, ChargerScope(scope));
        NowChargerPair? pair;
        try
        {
            pair = string.IsNullOrWhiteSpace(payload) ? null : JsonSerializer.Deserialize<NowChargerPair>(payload);
        }
        catch (JsonException)
        {
            return null;
        }

        if (pair is null)
        {
            pair = DirectChargerPairCandidate();
            if (pair is null)
            {
                return null;
            }

            store.Set(PairedNowCharger, JsonSerializer.Serialize(pair), ChargerScope(scope));
            return pair with { NetworkFeeOrePerKwh = CurrentHomeChargingNetworkFee() };
        }

        if (pair.DirectProvider is { Length: > 0 } source)
        {
            if (DirectProviderFor(source) is null
                || (!directChargerCatalog.TryGetValue(source, out var chargers)
                    || !chargers.Any(charger => charger.Id == pair.Id)))
            {
                return null;
            }

            return pair with { NetworkFeeOrePerKwh = CurrentHomeChargingNetworkFee() };
        }

        return pair.Endpoint == store.Get(SavedHomeAssistantEndpoint)
            ? pair with { NetworkFeeOrePerKwh = CurrentHomeChargingNetworkFee() }
            : null;
    }

    private double CurrentHomeChargingNetworkFee() =>
        preferences?.Get(SettingsPreferences.HomeChargingNetworkFee) ?? 0;

    /// <summary>
    /// Builds the direct vendor clients from the accounts already in protected storage. A source
    /// with no account or an unreadable credential adds no client, so every charger path stays
    /// fail-closed until a reader connects one.
    /// </summary>
    private void RestoreDirectChargers()
    {
        directChargerProviders.Clear();
        directChargerCatalog.Clear();
        directChargerReads.Clear();
        if (credentials is not { } store || preferences is not { } settings)
        {
            return;
        }

        TryAddDirectProvider("easee", settings.Get(DirectEaseeAccount), store);
        TryAddDirectProvider("zaptec", settings.Get(DirectZaptecAccount), store);
        TryAddDirectProvider("nexblue", settings.Get(DirectNexBlueAccount), store);
        if (directChargerProviders.Count > 0)
        {
            AsyncFaults.FireAndForget("load-direct-charger-catalog", () => LoadDirectChargerCatalogAsync());
        }
    }

    private void TryAddDirectProvider(string source, string accountId, IProtectedCredentialStore store)
    {
        if (string.IsNullOrWhiteSpace(accountId))
        {
            return;
        }

        try
        {
            if (source == "nexblue")
            {
                var grant = new CredentialScope(source, accountId, CredentialGrant.ApiKey);
                if (store.Read(grant) is { Length: > 0 } token)
                {
                    var current = token;
                    directChargerProviders[source] = new NexBlueProvider(
                        EnergyTransport, token,
                        persistRefreshToken: rotated =>
                        {
                            // Atomic compare-and-swap: a late rotation from an old provider must
                            // not overwrite a newer token or resurrect a deleted grant. A losing
                            // rotation aborts the grant before its bearer is used.
                            if (!store.TryWriteIfUnchanged(grant, current, rotated))
                            {
                                throw new IOException(
                                    AppStrings.Get("Parity.TheNexblueRefreshTokenChangedWhileItWasBeingRota", "The NexBlue refresh token changed while it was being rotated."));
                            }

                            current = rotated;
                        });
                }

                return;
            }

            var raw = store.Read(new CredentialScope(source, accountId, CredentialGrant.Password));
            if (string.IsNullOrWhiteSpace(raw))
            {
                return;
            }

            var stored = JsonSerializer.Deserialize<StoredDirectCredentials>(raw);
            if (stored is null || string.IsNullOrWhiteSpace(stored.Username)
                || string.IsNullOrWhiteSpace(stored.Password))
            {
                return;
            }

            var directCredentials = new DirectChargerCredentials(stored.Username, stored.Password);
            directChargerProviders[source] = source switch
            {
                "easee" => new EaseeProvider(directCredentials, EnergyTransport),
                "zaptec" => new ZaptecProvider(directCredentials, EnergyTransport),
                _ => directChargerProviders.GetValueOrDefault(source)!
            };
        }
        catch (Exception exception)
        {
            StartupLog.Write("direct-charger-restore", exception);
        }
    }

    private async Task LoadDirectChargerCatalogAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        foreach (var source in directChargerProviders.Keys.ToArray())
        {
            try
            {
                directChargerCatalog[source] = await directChargerProviders[source]
                    .ChargersAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                StartupLog.Write("direct-charger-catalog", exception);
            }
        }

        Enqueue(PresentSettingsChange);
    }

    private IDirectChargerProvider? DirectProviderFor(string? source) =>
        source is { Length: > 0 } && directChargerProviders.TryGetValue(source, out var provider)
            ? provider : null;

    private NowChargerPair? DirectChargerPairCandidate()
    {
        if (preferences is not { } settings)
        {
            return null;
        }

        var preferred = settings.Get(DirectChargerSource);
        var order = new[] { preferred, "nexblue", "easee", "zaptec" }
            .Where(source => source.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase);
        foreach (var source in order)
        {
            if (directChargerCatalog.TryGetValue(source, out var chargers) && chargers.Count > 0)
            {
                var charger = chargers[0];
                return new NowChargerPair(
                    charger.Id, charger.Name, new HomeChargerEntityMap(), string.Empty,
                    CurrentHomeChargingNetworkFee(), source);
            }
        }

        return null;
    }

    private sealed record StoredDirectCredentials(string Username, string Password)
    {
        public override string ToString() => "StoredDirectCredentials(redacted)";
    }

    private async Task RestoreHomeAssistantAsync()
    {
        try
        {
            if (homeAssistantSession is { } host
                && Uri.TryCreate(TryGetPreference(SavedHomeAssistantEndpoint, string.Empty), UriKind.Absolute, out var endpoint))
            {
                await host.RestoreAsync(endpoint);
                Enqueue(PresentSettingsChange);
            }
        }
        catch (HomeAssistantException exception)
        {
            StartupLog.Write("home-charger-restore", exception);
            Enqueue(PresentSettingsChange);
        }
        catch (Exception exception)
        {
            StartupLog.Write("home-charger-restore", exception);
        }
    }

    private async Task RefreshHomeChargerAsync(TripHistoryScope scope, CancellationToken token)
    {
        try
        {
            if (ReadNowChargerPair(scope) is { } pair)
            {
                if (pair.DirectProvider is { Length: > 0 } source
                    && DirectProviderFor(source) is { } provider)
                {
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                    timeout.CancelAfter(TimeSpan.FromSeconds(6));
                    var telemetry = await provider.TelemetryAsync(
                        pair.Id, DateTimeOffset.UtcNow, timeout.Token).ConfigureAwait(false);
                    directChargerReads[(source, pair.Id)] = new DirectChargerRead(
                        telemetry, DateTimeOffset.UtcNow);
                    await ImportDirectChargerSessionsAsync(scope, pair, provider, token)
                        .ConfigureAwait(false);
                }
                else if (homeAssistantSession is { IsConfigured: true } host
                    && Uri.TryCreate(pair.Endpoint, UriKind.Absolute, out var endpoint)
                    && host.PlansFor(endpoint) is not null)
                {
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                    timeout.CancelAfter(TimeSpan.FromSeconds(4));
                    await host.RefreshChargerStatesAsync(timeout.Token, pair.Entities).ConfigureAwait(false);
                }
            }

            if (session?.SelectedScope() is { } selected && ReadNowChargerPair(selected) is { } paired
                && paired.DirectProvider is null
                && Uri.TryCreate(paired.Endpoint, UriKind.Absolute, out var planEndpoint)
                && homeAssistantSession is { IsConfigured: true } planHost
                && planHost.PlansFor(planEndpoint) is not null)
            {
                using var planTimeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                planTimeout.CancelAfter(TimeSpan.FromSeconds(4));
                await RefreshHomeChargingPlanStatusAsync(
                    VehicleIdForCharger(selected), planTimeout.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException exception) when (!token.IsCancellationRequested)
        {
            // The inner linked timeouts fired while the outer token is still live: a slow or
            // unreachable charger past its bound is expected, not a fault. A type-only INFO
            // line keeps the timed-out refresh diagnosable without fault-level spam.
            StartupLog.Info("home-charger-refresh", exception.GetType().Name);
        }
        catch (Exception exception) when (exception is HomeAssistantException or HomeChargingPlanException)
        {
            StartupLog.Write("home-charger-refresh", exception);
        }
        catch (Exception exception)
        {
            StartupLog.Write("home-charger-refresh", exception);
        }

        await RefreshEnergyAuxiliaryAsync(scope, token).ConfigureAwait(false);
    }

    /// <summary>
    /// Imports the vendor's finished sessions into this car's history. The import window starts
    /// where the previous successful pass stopped, with a short overlap that the sink's import set
    /// absorbs; a failed read leaves the marker alone so the next refresh asks again.
    /// </summary>
    private async Task ImportDirectChargerSessionsAsync(
        TripHistoryScope scope, NowChargerPair pair, IDirectChargerProvider provider, CancellationToken token)
    {
        // Charging history is an explicit opt-in. With it off the vendor sessions are not read
        // into this store, and no import marker is advanced either.
        if (history is not { } store || preferences is not { } settings
            || !settings.Get(PreferenceKeys.StoreChargingHistory))
        {
            return;
        }

        var now = DateTimeOffset.UtcNow;
        var earliest = now - provider.SessionLookback;
        var recordScope = DirectSessionImportScope(pair);
        var last = settings.Get(DirectSessionImportAt, recordScope);
        var from = DateTimeOffset.TryParse(last, CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind, out var saved)
            ? saved - TimeSpan.FromDays(2)
            : now - TimeSpan.FromDays(7);
        if (from < earliest)
        {
            from = earliest;
        }

        var sink = new HistoryChargingSessionSink(store, scope);
        var result = await DirectChargerSessionImport.ImportAsync(
            provider, pair.Id, from, now, sink, () => now, token).ConfigureAwait(false);
        if (!result.Failed)
        {
            settings.Set(DirectSessionImportAt, now.ToString("O", CultureInfo.InvariantCulture), recordScope);
        }
    }

    private static PreferenceScope DirectSessionImportScope(NowChargerPair pair) =>
        new(PreferenceScopeKind.Vehicle, JsonSerializer.Serialize(new[]
        {
            "direct-charger-import", pair.DirectProvider ?? string.Empty, pair.Id
        }));

    private sealed class HistoryChargingSessionSink(
        VehicleHistoryStore store, TripHistoryScope scope) : IChargingSessionSink
    {
        public bool Commit(NormalizedChargingSession session) => store.ImportChargingSession(scope, session);
    }

    private async Task<SettingsActionResult> HandleHomeAssistant(HomeAssistantRequestArgs request)
    {
        if (homeAssistantSession is not { } host || preferences is not { } store)
        {
            return SettingsActionResult.Fail(Localized("NowHomeAssistantUnavailable", "Home Assistant is unavailable."));
        }

        try
        {
            switch (request.Action)
            {
                case SettingsHomeAssistantAction.Connect when string.IsNullOrWhiteSpace(request.Token):
                    if (!Uri.TryCreate(store.Get(SavedHomeAssistantEndpoint), UriKind.Absolute, out var saved)
                        || !await host.RestoreAsync(saved))
                    {
                        return SettingsActionResult.Fail(Localized("NowChargerSignInFirst", "Connect to Home Assistant first."));
                    }

                    break;
                case SettingsHomeAssistantAction.Connect when request.Address is { } address:
                    await host.ConnectAsync(address, request.Token);
                    store.Set(SavedHomeAssistantEndpoint, address.AbsoluteUri);
                    break;
                case SettingsHomeAssistantAction.RefreshDiscovery:
                    if (await host.RefreshDiscoveryAsync() is null)
                    {
                        return SettingsActionResult.Fail(Localized("NowChargerSignInFirst", "Connect to Home Assistant first."));
                    }

                    break;
                case SettingsHomeAssistantAction.Erase:
                    host.SignOut();
                    store.Set(SavedHomeAssistantEndpoint, string.Empty);
                    homeChargingPlanStatus = null;
                    if (session?.SelectedScope() is { } scope)
                    {
                        store.Set(PairedNowCharger, string.Empty, ChargerScope(scope));
                    }

                    break;
                default:
                    return SettingsActionResult.Fail(Localized("NowHomeAssistantUnavailable", "Home Assistant is unavailable."));
            }

            Enqueue(PresentSettingsChange);
            return SettingsActionResult.Ok(Localized("NowChargerConnectionUpdated", "Home charging updated."));
        }
        catch (HomeAssistantException exception)
        {
            return SettingsActionResult.Fail(exception.Error.Description);
        }
    }

    private Task<SettingsActionResult> HandleHomeAssistantPair(HomeAssistantPairArgs request)
    {
        if (preferences is not { } store || session?.SelectedScope() is not { } scope
            || homeAssistantSession is not { IsConfigured: true } host
            || store.Get(SavedHomeAssistantEndpoint) is not { Length: > 0 } endpoint
            || host.DiscoveredChargers.FirstOrDefault(item => item.Id == request.ChargerId) is not { } charger
            || !request.Entities.IsUsable
            || request.Entities.AllEntityIds.Any(id => host.LastDiscovery?.Entities.Any(entity => entity.Id == id) != true))
        {
            return Task.FromResult(SettingsActionResult.Fail(
                Localized("NowChargerPairInvalid", "Select a car and a charger with its required readings.")));
        }

        store.Set(PairedNowCharger,
            JsonSerializer.Serialize(new NowChargerPair(charger.Id, charger.Name, request.Entities, endpoint)),
            ChargerScope(scope));
        homeChargingPlanStatus = null;
        Enqueue(PresentSettingsChange);
        return Task.FromResult(SettingsActionResult.Ok(
            Localized("NowChargerPaired", "The charger is paired with this car.")));
    }

    private HomeChargerViewModel? HomeChargerViewModelOf(
        TripHistoryScope? scope, string? modelName, DateTimeOffset now)
    {
        var tibberLiveLine = TibberLiveLine(now);
        if (ReadNowChargerPair(scope) is not { } pair)
        {
            // No charger is paired for this car. The Tibber reader's home power is not a
            // charger reading, so it still presents on its own; the solar and carbon lines
            // stay with the paired card below.
            return tibberLiveLine is null ? null
                : TibberLiveOnlyModel(modelName,
                    Localized("NowChargerHomePower", "Home power"), tibberLiveLine);
        }

        var model = new HomeChargerViewModel
        {
            TitleText = pair.Name,
            VehicleLineText = modelName ?? string.Empty,
            ShowsScheduleActions = false,
            CanSendCommands = false
        };
        var planCapable = PlanClientFor(pair) is not null;
        model.CanEditPlan = planCapable;
        model.ShowEditPlan = planCapable;
        if (HomeChargingPlanLine(pair, now) is { } planLine)
        {
            model.HasPlan = true;
            model.PlanText = planLine;
            model.PlanAutomationName = planLine;
        }

        ApplyHomeChargerAuxiliaryLines(model,
            SolarForecastLine(now), GridCarbonLine(), tibberLiveLine);
        var snapshot = ReadChargerSnapshot(pair);
        if (snapshot is null)
        {
            model.NeedsSavedLogin = pair.DirectProvider is null && homeAssistantSession?.IsConfigured != true;
            model.NoticeText = Localized("NowChargerReadingUnavailable", "Charger readings are unavailable.");
            return model;
        }

        model.IsStale = !snapshot.HasReportedTime || !VehicleFreshness.IsFresh(snapshot.ObservedAt, false, now);
        model.IsCharging = snapshot.State == ChargerState.Charging && !model.IsStale;
        model.ChargerStateText = snapshot.HasStatus
            ? Localized("NowChargerState." + snapshot.State, snapshot.State switch
            {
                ChargerState.Unplugged => "Unplugged",
                ChargerState.PluggedIn => "Plugged in",
                ChargerState.Charging => "Charging",
                ChargerState.Finished => "Charging complete",
                ChargerState.Error => "Charger fault",
                ChargerState.WaitingForPower => "Waiting for power",
                ChargerState.DelayedStart => "Scheduled",
                ChargerState.WaitingForVehicle => "Waiting for the car",
                _ => "Unavailable"
            }) : string.Empty;
        model.IsWallPowerMeasured = snapshot.PowerKw is not null
            && VehicleFreshness.IsFresh(snapshot.PowerReportedAt, false, now);
        model.IsSessionEnergyMeasured = snapshot.SessionEnergyKwh is not null
            && VehicleFreshness.IsFresh(snapshot.SessionEnergyReportedAt, false, now);
        model.WallPowerText = model.IsWallPowerMeasured && snapshot.PowerKw is { } power
            ? string.Format(CultureInfo.CurrentCulture, "{0:0.##} kW", power) : string.Empty;
        model.SessionEnergyText = model.IsSessionEnergyMeasured && snapshot.SessionEnergyKwh is { } energy
            ? string.Format(CultureInfo.CurrentCulture, "{0:0.##} kWh", energy) : string.Empty;
        model.FreshnessText = AgePhrase(snapshot.HasReportedTime ? snapshot.ObservedAt : null, now);
        model.PhaseLineText = VehicleFreshness.IsFresh(snapshot.CurrentLimitReportedAt, false, now)
            && snapshot.CurrentLimitAmps is { } limit
            ? Localized("NowChargerCurrentLimit", "Charger limit {0}", string.Format(CultureInfo.CurrentCulture, "{0:0.#} A", limit))
            : string.Empty;
        var chargerScope = ChargerActionScope(pair);
        var pending = PendingChargerAction(chargerScope, now);
        var consent = TryGetPreference(PreferenceKeys.RemoteControlsConsent, false);
        var canSend = snapshot.HasVerifiedControl && consent;
        if (!snapshot.HasVerifiedControl)
        {
            model.NoticeText = Localized(
                "NowChargerControlsUnavailable",
                "This charger does not expose a verified control. Its readings remain available.");
        }
        else if (!consent)
        {
            model.NoticeText = Localized(
                "NowChargerAuthorizationRequired",
                "Turn on remote commands in Settings before controlling this charger.");
        }

        if (pending is not null)
        {
            if (pending.Receipt is { } sent
                && ChargerActionConfirmed(pair, sent, snapshot) == SessionConfirmation.Confirmed)
            {
                ClearChargerAction(chargerScope);
            }
            else if (now < pending.Deadline)
            {
                model.IsStartPending = pending.Action == ChargerAction.Start;
                model.IsPausePending = pending.Action == ChargerAction.Pause;
                model.NoticeText = pending.Receipt is null
                    ? Localized("NowChargerUncertain", "The request may have reached the charger. Check it before trying again.")
                    : Localized("NowChargerWaiting", "Waiting for the charger to confirm.");
                canSend = false;
            }
        }

        model.CanSendCommands = canSend;
        model.ShowsScheduleActions = true;
        model.ShowPause = model.IsPausePending || CanActOnCharger(snapshot, ChargerAction.Pause, now);
        model.ShowResume = snapshot.State == ChargerState.WaitingForPower && CanActOnCharger(snapshot, ChargerAction.Start, now);
        model.ShowChargeNow = model.IsStartPending
            || (snapshot.State != ChargerState.WaitingForPower && CanActOnCharger(snapshot, ChargerAction.Start, now));
        return model;
    }

    /// <summary>The charger path's current snapshot: Home Assistant's live table or the direct
    /// vendor's last poll. A pair with neither stays unreadable instead of borrowing a state.</summary>
    private HomeAssistantChargerSnapshot? ReadChargerSnapshot(NowChargerPair pair)
    {
        if (pair.DirectProvider is { Length: > 0 } source)
        {
            return directChargerReads.TryGetValue((source, pair.Id), out var read)
                ? SnapshotOfDirectTelemetry(
                    read.Telemetry, DirectProviderFor(source)?.Kind ?? ChargerKind.HomeAssistant,
                    pair.Id, read.ReadAt)
                : null;
        }

        return Uri.TryCreate(pair.Endpoint, UriKind.Absolute, out var endpoint)
            ? homeAssistantSession?.ReadPairedCharger(pair.Id, pair.Entities, endpoint)
            : null;
    }

    private static HomeAssistantChargerSnapshot SnapshotOfDirectTelemetry(
        HomeChargerTelemetry telemetry, ChargerKind kind, string chargerId, DateTimeOffset readAt)
    {
        var state = telemetry.State switch
        {
            HomeChargerStatus.Unplugged => ChargerState.Unplugged,
            HomeChargerStatus.PluggedIn => ChargerState.PluggedIn,
            HomeChargerStatus.Charging => ChargerState.Charging,
            HomeChargerStatus.Finished => ChargerState.Finished,
            HomeChargerStatus.Error => ChargerState.Error,
            HomeChargerStatus.WaitingForPower => ChargerState.WaitingForPower,
            HomeChargerStatus.DelayedStart => ChargerState.DelayedStart,
            HomeChargerStatus.WaitingForVehicle => ChargerState.WaitingForVehicle,
            HomeChargerStatus.Unavailable => ChargerState.Unavailable,
            _ => ChargerState.Unrecognised
        };
        var hasStatus = telemetry.Status is not null;
        return new HomeAssistantChargerSnapshot(
            chargerId, kind, state,
            telemetry.PowerKw?.Value, telemetry.SessionEnergyKwh?.Value, telemetry.LifetimeEnergyKwh?.Value,
            telemetry.Status?.Timestamp ?? readAt, hasStatus, Array.Empty<string>(), 0,
            HasReportedTime: hasStatus,
            CurrentLimitAmps: telemetry.CurrentLimitAmps?.Value,
            HasVerifiedControl: hasStatus && state is not (ChargerState.Unavailable or ChargerState.Unrecognised),
            ControlSwitchOn: telemetry.ChargingEnabled?.Value,
            PowerReportedAt: telemetry.PowerKw?.Timestamp,
            SessionEnergyReportedAt: telemetry.SessionEnergyKwh?.Timestamp,
            CurrentLimitReportedAt: telemetry.CurrentLimitAmps?.Timestamp);
    }

    private SessionConfirmation ChargerActionConfirmed(
        NowChargerPair pair, ActionReceipt receipt, HomeAssistantChargerSnapshot snapshot) =>
        pair.DirectProvider is not null
            ? ConfirmDirectChargerAction(receipt, snapshot, DateTimeOffset.UtcNow)
            : homeAssistantSession?.ConfirmChargerAction(receipt, snapshot) ?? SessionConfirmation.Unconfirmed;

    private static SessionConfirmation ConfirmDirectChargerAction(
        ActionReceipt receipt, HomeAssistantChargerSnapshot snapshot, DateTimeOffset now)
    {
        if (!receipt.IsFreshAt(now))
        {
            return SessionConfirmation.Stale;
        }

        if (snapshot.ObservedAt < receipt.IssuedAt
            || snapshot.State is ChargerState.Unavailable or ChargerState.Unrecognised)
        {
            return SessionConfirmation.Unconfirmed;
        }

        var achieved = receipt.Action == ChargerAction.Pause
            ? !ChargerStates.IsChargingEnabled(snapshot.State)
            : ChargerStates.IsChargingEnabled(snapshot.State) || snapshot.State == ChargerState.Finished;
        return achieved ? SessionConfirmation.Confirmed : SessionConfirmation.Unconfirmed;
    }

    private HomeChargingPlanClient? PlanClientFor(NowChargerPair pair)
    {
        if (pair.DirectProvider is not null
            || !Uri.TryCreate(pair.Endpoint, UriKind.Absolute, out var endpoint)
            || homeAssistantSession is not { IsConfigured: true } host)
        {
            return null;
        }

        return host.PlansFor(endpoint);
    }

    /// <summary>One line for the plan line on the card. The phase and target come from the
    /// component's status; a submitted plan whose status is not readable yet says only what the
    /// saved record knows.</summary>
    private string? HomeChargingPlanLine(NowChargerPair pair, DateTimeOffset now)
    {
        if (PlanClientFor(pair) is null)
        {
            return null;
        }

        if (homeChargingPlanStatus is { } status)
        {
            var parts = new List<string>
            {
                Localized("NowChargerPlanPhase." + status.Phase, status.Phase switch
                {
                    HomePlanPhase.Idle => "Idle",
                    HomePlanPhase.Scheduled => "Scheduled",
                    HomePlanPhase.Charging => "Charging to plan",
                    HomePlanPhase.WaitingForPower => "Waiting for power",
                    HomePlanPhase.Delayed => "Delayed",
                    HomePlanPhase.Holding => "Plan paused",
                    HomePlanPhase.Override => "Manual override",
                    HomePlanPhase.Complete => "Plan complete",
                    HomePlanPhase.Unlikely => "Target unlikely",
                    HomePlanPhase.Attention => "Needs attention",
                    HomePlanPhase.Cancelled => "Plan cancelled",
                    HomePlanPhase.Expired => "Plan expired",
                    _ => "Plan"
                })
            };
            if (status.Target is { } target)
            {
                parts.Add(target.Kind == HomePlanTargetKind.AddKwh
                    ? string.Format(CultureInfo.CurrentCulture, "{0:0.#} kWh", target.Value)
                    : string.Format(CultureInfo.CurrentCulture, "{0:0}%", target.Value));
            }

            if (status.Deadline is { } deadline)
            {
                parts.Add(Localized("NowChargerPlanDue", "due {0}",
                    TimeZoneInfo.ConvertTime(deadline, AppHomeTimeZone().Zone)
                        .ToString("g", CultureInfo.CurrentCulture)));
            }
            else if (status.ExpectedFinish is { } finish)
            {
                parts.Add(Localized("NowChargerPlanFinish", "finishes {0}",
                    TimeZoneInfo.ConvertTime(finish, AppHomeTimeZone().Zone)
                        .ToString("t", CultureInfo.CurrentCulture)));
            }

            if (status.IsHeld)
            {
                parts.Add(Localized("NowChargerPlanHeld", "paused"));
            }

            if (status.Warnings.Count > 0)
            {
                parts.Add(status.Warnings[0]);
            }

            return string.Join(" · ", parts);
        }

        return preferences is { } store && ReadPlanRecord(pair, store) is { EndedAt: null } record
            ? Localized("NowChargerPlanSubmitted", "Plan submitted · due {0}",
                TimeZoneInfo.ConvertTime(record.Deadline, AppHomeTimeZone().Zone)
                    .ToString("g", CultureInfo.CurrentCulture))
            : null;
    }

    private string? SolarForecastLine(DateTimeOffset now)
    {
        if (LiveSolarForecast is not { IsEmpty: false } forecast)
        {
            return null;
        }

        var points = forecast.PointsBetween(now, now.AddHours(12));
        if (points.Count == 0)
        {
            return null;
        }

        var peak = points.Max(point => point.TiltedWattsPerSquareMeter ?? point.WattsPerSquareMeter);
        return string.Format(CultureInfo.CurrentCulture,
            Localized("NowChargerSolarForecast", "Solar forecast: up to {0:0} W/m² in the next 12 hours"),
            peak);
    }

    private string? GridCarbonLine()
    {
        if (LiveGridCarbon is not { } reading || !reading.IsUsable)
        {
            return null;
        }

        var band = Localized("NowChargerCarbonBand." + reading.Band, reading.Band switch
        {
            GridCarbonBand.VeryLow => "very low",
            GridCarbonBand.Low => "low",
            GridCarbonBand.Moderate => "moderate",
            GridCarbonBand.High => "high",
            _ => "very high"
        });
        return string.Format(CultureInfo.CurrentCulture,
            Localized("NowChargerGridCarbon", "Grid carbon: {0:0} g CO₂/kWh ({1})"),
            reading.GramsCO2PerKwh, band);
    }

    /// <summary>One line for the home power the Tibber reader measured this refresh, when the
    /// frame is still current. It is read before the charger pairing is consulted, because the
    /// reader belongs to the home, not to a paired wallbox.</summary>
    private string? TibberLiveLine(DateTimeOffset now) =>
        TibberLiveLineFor(LiveTibberMeasurement, now,
            Localized("NowChargerTibberHomeImport", "Home power: {0} kW imported now"),
            Localized("NowChargerTibberHomeExport", "Home power: {0} kW exported now"),
            Localized("NowChargerTibberHomeProduction", "{0} kW produced now"),
            CultureInfo.CurrentCulture);

    /// <summary>The Tibber live line for one measurement, or null when there is none to show:
    /// no measurement this refresh, a frame older than its own freshness window, or a power
    /// that is not a usable number. Production from the same frame joins the line.</summary>
    internal static string? TibberLiveLineFor(
        TibberLiveMeasurement? measurement, DateTimeOffset now,
        string importFormat, string exportFormat, string productionFormat, CultureInfo culture)
    {
        ArgumentNullException.ThrowIfNull(culture);
        if (measurement is null || !measurement.IsCurrent(now)
            || !double.IsFinite(measurement.PowerW))
        {
            return null;
        }

        var line = TibberLivePowerLine(measurement, importFormat, exportFormat, culture);
        if (line.Length == 0)
        {
            return null;
        }

        if (measurement.ProductionW is { } production && double.IsFinite(production) && production >= 0)
        {
            line += " · " + string.Format(culture, productionFormat,
                measurement.ProductionKw!.Value.ToString("0.##", culture));
        }

        return line;
    }

    /// <summary>The card for a car with no paired charger whose Tibber reader measured this
    /// refresh: the home-power heading and line only, with no charger figures, state, plan or
    /// sign-in prompt to invent. Schedule actions stay on, so the summary keeps its Plan link
    /// and the full card (already on Plan) draws none.</summary>
    internal static HomeChargerViewModel TibberLiveOnlyModel(
        string? modelName, string titleText, string tibberLiveLine)
    {
        ArgumentNullException.ThrowIfNull(titleText);
        ArgumentNullException.ThrowIfNull(tibberLiveLine);
        return new HomeChargerViewModel
        {
            TitleText = titleText,
            TitleAutomationName = titleText,
            VehicleLineText = modelName ?? string.Empty,
            ShowsScheduleActions = true,
            CanSendCommands = false,
            CanEditPlan = false,
            ShowEditPlan = false,
            IsTibberLiveOnly = true,
            TibberLiveText = tibberLiveLine
        };
    }

    /// <summary>The paired card's three auxiliary lines, each in its own field: the carbon
    /// sentence stays carbon alone, and the Tibber line is never merged into it.</summary>
    internal static void ApplyHomeChargerAuxiliaryLines(
        HomeChargerViewModel model, string? solarLine, string? carbonLine, string? tibberLiveLine)
    {
        ArgumentNullException.ThrowIfNull(model);
        model.SolarText = solarLine ?? string.Empty;
        model.CarbonText = carbonLine ?? string.Empty;
        model.TibberLiveText = tibberLiveLine ?? string.Empty;
    }

    // MARK: - Home Assistant plans

    /// <summary>
    /// The plan editor: target, deadline and the component's own controls. Every button calls the
    /// plan client and shows the status or refusal it answered with; nothing is filled in locally.
    /// </summary>
    private async Task ShowHomeChargingPlanEditorAsync(string vehicleId)
    {
        if (session?.SelectedScope() is not { } scope || VehicleIdForCharger(scope) != vehicleId
            || ReadNowChargerPair(scope) is not { } pair || PlanClientFor(pair) is null
            || (window?.Content as UIElement)?.XamlRoot is not { } root)
        {
            RefuseChargerAction(
                "NowChargerPlanUnavailable",
                "The Home Assistant plan editor is unavailable for this charger.");
            return;
        }

        try
        {
            await RefreshHomeChargingPlanStatusAsync(vehicleId).ConfigureAwait(true);
        }
        catch (HomeChargingPlanException exception)
        {
            StartupLog.Write("home-charging-plan-open", exception);
        }
        catch (Exception exception)
        {
            StartupLog.Write("home-charging-plan-open", exception);
        }

        var status = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Text = DescribeHomeChargingPlan(homeChargingPlanStatus)
        };
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        var kind = new ComboBox { MinWidth = 220 };
        kind.Items.Add(new ComboBoxItem
        {
            Content = Localized("NowChargerPlanAddEnergy", "Add energy (kWh)"),
            Tag = HomePlanTargetKinds.RawValue(HomePlanTargetKind.AddKwh)
        });
        kind.Items.Add(new ComboBoxItem
        {
            Content = Localized("NowChargerPlanReachPercent", "Reach battery percentage"),
            Tag = HomePlanTargetKinds.RawValue(HomePlanTargetKind.ReachPercent)
        });
        kind.SelectedIndex = 0;
        var value = new NumberBox
        {
            Minimum = 0.1,
            Maximum = 500,
            SmallChange = 0.5,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact,
            Value = 10
        };
        var date = new DatePicker { Date = DateTimeOffset.Now.Date.AddDays(1) };
        var time = new TimePicker
        {
            ClockIdentifier = preferences?.Get(PreferenceKeys.TimeFormat) == "12h"
                ? "12HourClock" : "24HourClock",
            SelectedTime = new TimeSpan(7, 0, 0)
        };
        if (homeChargingPlanStatus is
            { Target: { } existingTarget, Deadline: { } existingDeadline })
        {
            kind.SelectedIndex = existingTarget.Kind == HomePlanTargetKind.ReachPercent ? 1 : 0;
            value.Value = existingTarget.Value;
            var local = TimeZoneInfo.ConvertTime(existingDeadline, AppHomeTimeZone().Zone);
            date.Date = local.Date;
            time.SelectedTime = local.TimeOfDay;
        }

        kind.SelectionChanged += (_, _) =>
        {
            var addingEnergy = SelectedPlanTargetKind(kind) == HomePlanTargetKind.AddKwh;
            value.Minimum = addingEnergy ? 0.1 : 1;
            value.Maximum = addingEnergy ? 500 : 100;
            value.Header = addingEnergy
                ? Localized("NowChargerPlanKwh", "Energy to add (kWh)")
                : Localized("NowChargerPlanPercent", "Battery target (%)");
        };
        value.Header = Localized("NowChargerPlanKwh", "Energy to add (kWh)");
        var planId = Guid.NewGuid().ToString("N");

        HomeChargingPlanRequest? BuildRequest()
        {
            if (SelectedPlanTargetKind(kind) is not { } targetKind
                || !double.IsFinite(value.Value)
                || value.Value <= 0)
            {
                status.Text = Localized("NowChargerPlanTargetRequired",
                    "Choose a target that can be met.");
                return null;
            }

            var wall = date.Date.Date + (time.SelectedTime ?? TimeSpan.Zero);
            var deadline = GridTariffZones.ResolveWallTime(
                DateTime.SpecifyKind(wall, DateTimeKind.Unspecified), AppHomeTimeZone().Zone);
            if (deadline <= DateTimeOffset.Now)
            {
                status.Text = Localized("NowChargerPlanDeadlineRequired",
                    "Choose a deadline in the future.");
                return null;
            }

            return new HomeChargingPlanRequest
            {
                PlanId = planId,
                ChargerId = pair.Id,
                Target = new HomePlanTarget(targetKind, value.Value),
                Deadline = deadline,
                TimeZoneIdentifier = HomeTimeZoneIdentifier(AppHomeTimeZone().Zone),
                VehicleName = lastSnapshot?.Build?.ModelName ?? string.Empty,
                UsableCapacityKwh = lastSnapshot?.CarDetails?.ConfiguredUsableBatteryCapacityKwh
                    ?? lastSnapshot?.CarDetails?.HealthState?.ReportedBatteryCapacityKwh ?? 0,
                ChargingLossFactor = 1.1,
                TibberHome = TryGetPreference(SettingsPreferences.ElectricityProvider, "other") == "tibber"
                    ? TryGetPreference(TibberHomeId, string.Empty) : null,
                NetworkFeeOrePerKwh = CurrentHomeChargingNetworkFee(),
                RateHintKw = TryGetPreference(SettingsPreferences.ChargerPower, 7.4)
            };
        }

        var buttons = new List<Button>();
        var busy = false;
        async Task Run(Func<Task<HomeChargingPlanStatus?>> action)
        {
            if (busy)
            {
                return;
            }

            busy = true;
            foreach (var button in buttons)
            {
                button.IsEnabled = false;
            }

            try
            {
                status.Text = DescribeHomeChargingPlan(await action().ConfigureAwait(true));
            }
            catch (HomeChargingPlanException exception)
            {
                StartupLog.Write("home-charging-plan-action", exception);
                status.Text = PlanFailureText(exception);
            }
            catch (OperationCanceledException exception)
            {
                // The timeout is already shown in the status text; a type-only INFO keeps it diagnosable.
                StartupLog.Info("home-charging-plan-action", exception.GetType().Name);
                status.Text = Localized("NowChargerPlanTimeout",
                    "Home Assistant did not answer. Nothing was changed.");
            }
            catch (Exception exception)
            {
                StartupLog.Write("home-charging-plan-action", exception);
                status.Text = Localized("NowChargerPlanFailed",
                    "The plan action could not be completed.");
            }
            finally
            {
                busy = false;
                foreach (var button in buttons)
                {
                    button.IsEnabled = true;
                }
            }
        }

        Button PlanButton(string key, string fallback)
        {
            var button = new Button { Content = Localized(key, fallback) };
            buttons.Add(button);
            return button;
        }

        var preview = PlanButton("NowChargerPlanPreview", "Preview");
        preview.Click += async (_, _) =>
        {
            if (BuildRequest() is { } request)
            {
                await Run(() => PreviewHomeChargingPlanAsync(vehicleId, request));
            }
        };
        var submit = PlanButton("NowChargerPlanStart", "Start plan");
        submit.Click += async (_, _) =>
        {
            if (BuildRequest() is { } request)
            {
                await Run(async () =>
                {
                    var answer = await SubmitHomeChargingPlanAsync(vehicleId, request).ConfigureAwait(true);
                    planId = Guid.NewGuid().ToString("N");
                    return answer;
                });
            }
        };
        var pause = PlanButton("NowChargerPlanPause", "Pause");
        pause.Click += async (_, _) => await Run(() => PauseHomeChargingPlanAsync(vehicleId));
        var resume = PlanButton("NowChargerPlanResume", "Resume");
        resume.Click += async (_, _) => await Run(() => ResumeHomeChargingPlanAsync(vehicleId));
        var cancel = PlanButton("NowChargerPlanCancel", "Cancel plan");
        cancel.Click += async (_, _) => await Run(() => CancelHomeChargingPlanAsync(vehicleId));
        var refresh = PlanButton("NowChargerPlanRefresh", "Refresh status");
        refresh.Click += async (_, _) => await Run(() => RefreshHomeChargingPlanStatusAsync(vehicleId));

        var actions = new NowWrapPanel();
        foreach (var button in new[] { preview, submit, pause, resume, cancel, refresh })
        {
            actions.Children.Add(button);
        }

        var content = new StackPanel { Spacing = 10, MinWidth = 320 };
        content.Children.Add(status);
        content.Children.Add(new TextBlock
        {
            Text = Localized("NowChargerPlanTargetLabel", "Target"),
            Style = ResourceStyle("HisLabelTextStyle")
        });
        content.Children.Add(kind);
        content.Children.Add(value);
        content.Children.Add(new TextBlock
        {
            Text = Localized("NowChargerPlanDeadlineLabel", "Deadline"),
            Style = ResourceStyle("HisLabelTextStyle")
        });
        var deadlineRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        deadlineRow.Children.Add(date);
        deadlineRow.Children.Add(time);
        content.Children.Add(deadlineRow);
        content.Children.Add(actions);
        var dialog = new ContentDialog
        {
            XamlRoot = root,
            PrimaryButtonStyle = (Style)Application.Current.Resources["HisPrimaryButtonStyle"],
            CloseButtonStyle = (Style)Application.Current.Resources["HisOutlinedButtonStyle"],
            Title = Localized("NowChargerPlanTitle", "Home charging plan"),
            Content = content,
            CloseButtonText = Localized("Close", "Close")
        };
        DialogTheme.Apply(dialog);
        try
        {
            await dialog.ShowAsync();
        }
        catch (Exception exception)
        {
            StartupLog.Write("home-charging-plan-dialog", exception);
        }
    }

    private static HomePlanTargetKind? SelectedPlanTargetKind(ComboBox kind) =>
        kind.SelectedItem is ComboBoxItem { Tag: string raw } ? HomePlanTargetKinds.FromRaw(raw) : null;

    private static Style? ResourceStyle(string key) =>
        Application.Current.Resources.TryGetValue(key, out var value) ? value as Style : null;

    /// <summary>IANA identifiers are what the Home Assistant component expects; a Windows zone id
    /// is converted where the platform can, and otherwise sent as it is.</summary>
    private static string HomeTimeZoneIdentifier(TimeZoneInfo zone) =>
        TimeZoneInfo.TryConvertWindowsIdToIanaId(zone.Id, out var iana) ? iana : zone.Id;

    private string DescribeHomeChargingPlan(HomeChargingPlanStatus? status)
    {
        if (status is null)
        {
            return Localized("NowChargerPlanNone", "No plan is running.");
        }

        var parts = new List<string>
        {
            Localized("NowChargerPlanPhase." + status.Phase, status.Phase.ToString())
        };
        if (status.Target is { } target)
        {
            parts.Add(target.Kind == HomePlanTargetKind.AddKwh
                ? string.Format(CultureInfo.CurrentCulture, "{0:0.#} kWh", target.Value)
                : string.Format(CultureInfo.CurrentCulture, "{0:0}%", target.Value));
        }

        if (status.Deadline is { } deadline)
        {
            parts.Add(Localized("NowChargerPlanDue", "due {0}",
                TimeZoneInfo.ConvertTime(deadline, AppHomeTimeZone().Zone)
                    .ToString("g", CultureInfo.CurrentCulture)));
        }

        if (status.DeliveredKwh is { } delivered)
        {
            parts.Add(string.Format(CultureInfo.CurrentCulture,
                Localized("NowChargerPlanDelivered", "delivered {0:0.#} kWh"), delivered));
        }

        if (status.RemainingKwh is { } remaining)
        {
            parts.Add(string.Format(CultureInfo.CurrentCulture,
                Localized("NowChargerPlanRemaining", "{0:0.#} kWh remaining"), remaining));
        }

        if (status.ExpectedFinish is { } finish)
        {
            parts.Add(Localized("NowChargerPlanFinish", "finishes {0}",
                TimeZoneInfo.ConvertTime(finish, AppHomeTimeZone().Zone)
                    .ToString("g", CultureInfo.CurrentCulture)));
        }

        if (status.EstimatedCost is { } cost)
        {
            parts.Add(string.Format(CultureInfo.CurrentCulture,
                Localized("NowChargerPlanCost", "estimated {0:0.00} {1}"),
                cost, status.Currency ?? string.Empty).Trim());
        }

        if (status.Windows.Count > 0)
        {
            parts.Add(string.Format(CultureInfo.CurrentCulture,
                Localized("NowChargerPlanWindows", "{0} planned windows"), status.Windows.Count));
        }

        if (status.Warnings.Count > 0)
        {
            parts.Add(status.Warnings[0]);
        }

        if (status.Message is { Length: > 0 } message)
        {
            parts.Add(message);
        }

        return string.Join(" · ", parts);
    }

    private static string PlanFailureText(HomeChargingPlanException exception) => exception.Failure switch
    {
        HomeChargingPlanFailure.NeedsHomeAssistant =>
            AppStrings.Get("Parity.OnlyAHomeAssistantChargerCanRunAHomeAssistantPla", "Only a Home Assistant charger can run a Home Assistant plan."),
        HomeChargingPlanFailure.NotPaired =>
            AppStrings.Get("Parity.ThePlanBelongsToADifferentVehicleOrChargerThanTh", "The plan belongs to a different vehicle or charger than the one paired."),
        HomeChargingPlanFailure.ComponentNotInstalled =>
            AppStrings.Get("Parity.TheHisingenHomeChargingComponentIsNotInstalledIn", "The Hisingen Home Charging component is not installed in Home Assistant."),
        HomeChargingPlanFailure.Unreachable => AppStrings.Get("Parity.HomeAssistantCouldNotBeReached", "Home Assistant could not be reached."),
        HomeChargingPlanFailure.MalformedResponse =>
            AppStrings.Get("Parity.HomeAssistantAnsweredButNotWithAPlanStatusThisAp", "Home Assistant answered, but not with a plan status this app can read."),
        _ => exception.Message
    };

    /// <summary>The last plan status Home Assistant reported for the selected charger.</summary>
    internal HomeChargingPlanStatus? CurrentChargingPlan => homeChargingPlanStatus;

    /// <summary>Whether Home Assistant currently owns charging for this vehicle, so the vehicle
    /// side must keep deferring. A plan belongs to the charger that was paired with this car.</summary>
    internal bool HomeAssistantOwnsCharging(string vehicleId)
    {
        var scope = session?.SelectedScope();
        if (scope is null || VehicleIdForCharger(scope) != vehicleId || ReadNowChargerPair(scope) is not { } pair
            || preferences is not { } store)
        {
            return false;
        }

        return HomeChargingOwnership.IsHomeAssistantOwned(
            scope.Vin, ReadPlanRecord(pair, store), DateTimeOffset.UtcNow);
    }

    /// <summary>
    /// The preview Home Assistant would run, without starting it. The pair must still be the
    /// selected car's charger and belong to the same Home Assistant endpoint.
    /// </summary>
    internal async Task<HomeChargingPlanStatus?> PreviewHomeChargingPlanAsync(
        string vehicleId, HomeChargingPlanRequest request, CancellationToken cancellationToken = default)
    {
        var (pair, client) = RequirePlanContext(vehicleId, request);
        var status = await client.PreviewPlanAsync(request, pair.Entities, cancellationToken)
            .ConfigureAwait(false);
        if (IsSelectedPlanContext(vehicleId, pair))
        {
            homeChargingPlanStatus = status;
            Enqueue(PresentSettingsChange);
        }

        return status;
    }

    /// <summary>
    /// Hands the plan to Home Assistant and records it only after the component answered with a
    /// plan status. An accepted request with no readable status is a failure, never a success.
    /// </summary>
    internal async Task<HomeChargingPlanStatus> SubmitHomeChargingPlanAsync(
        string vehicleId, HomeChargingPlanRequest request, CancellationToken cancellationToken = default)
    {
        var (pair, client) = RequirePlanContext(vehicleId, request);
        if (request.Deadline <= DateTimeOffset.UtcNow)
        {
            throw new HomeChargingPlanException(HomeChargingPlanFailure.Rejected,
                AppStrings.Get("Parity.ThePlanDeadlineHasAlreadyPassed", "The plan deadline has already passed."));
        }

        if (string.IsNullOrWhiteSpace(request.PlanId) || !request.Target.IsUsable)
        {
            throw new HomeChargingPlanException(HomeChargingPlanFailure.Rejected,
                AppStrings.Get("Parity.ThePlanNeedsAnIdAndATargetThatCanBeMet", "The plan needs an id and a target that can be met."));
        }

        if (EnterPlanAction() is false)
        {
            throw new HomeChargingPlanException(HomeChargingPlanFailure.Rejected,
                AppStrings.Get("Parity.APlanActionIsStillPending", "A plan action is still pending."));
        }

        try
        {
            var status = await client.SubmitPlanAsync(request, pair.Entities, cancellationToken)
                .ConfigureAwait(false)
                ?? throw new HomeChargingPlanException(HomeChargingPlanFailure.MalformedResponse);
            if (session?.SelectedScope() is { } scope && IsSelectedPlanContext(vehicleId, pair))
            {
                var now = DateTimeOffset.UtcNow;
                var record = new HomeChargingPlanRecord
                {
                    PlanId = request.PlanId,
                    Vin = scope.Vin,
                    ChargerId = request.ChargerId,
                    Deadline = request.Deadline,
                    SubmittedAt = now
                };
                StorePlanRecord(pair, record);
                homeChargingPlanStatus = status;
                Enqueue(PresentSettingsChange);
                Enqueue(OnRefreshRequested);
            }

            return status;
        }
        finally
        {
            ExitPlanAction();
        }
    }

    /// <summary>Cancels the plan the component is running. Only the component's answer is reported.</summary>
    internal async Task<HomeChargingPlanStatus?> CancelHomeChargingPlanAsync(
        string vehicleId, CancellationToken cancellationToken = default)
    {
        var (pair, client) = RequirePlanContext(vehicleId, null);
        if (EnterPlanAction() is false)
        {
            throw new HomeChargingPlanException(HomeChargingPlanFailure.Rejected,
                AppStrings.Get("Parity.APlanActionIsStillPending", "A plan action is still pending."));
        }

        try
        {
            var status = await client.CancelPlanAsync(pair.Id, cancellationToken).ConfigureAwait(false);
            if (preferences is { } store && IsSelectedPlanContext(vehicleId, pair)
                && ReadPlanRecord(pair, store) is { } record && record.EndedAt is null)
            {
                StorePlanRecord(pair, record with { EndedAt = DateTimeOffset.UtcNow });
            }

            if (IsSelectedPlanContext(vehicleId, pair))
            {
                homeChargingPlanStatus = status;
                Enqueue(PresentSettingsChange);
            }

            return status;
        }
        finally
        {
            ExitPlanAction();
        }
    }

    /// <summary>Puts the running plan on hold without ending it.</summary>
    internal Task<HomeChargingPlanStatus?> PauseHomeChargingPlanAsync(
        string vehicleId, CancellationToken cancellationToken = default) =>
        ChangePlanHoldAsync(vehicleId, pause: true, cancellationToken);

    /// <summary>Lets a held plan continue.</summary>
    internal Task<HomeChargingPlanStatus?> ResumeHomeChargingPlanAsync(
        string vehicleId, CancellationToken cancellationToken = default) =>
        ChangePlanHoldAsync(vehicleId, pause: false, cancellationToken);

    /// <summary>Reads the component's status and closes the stored record on a terminal phase.</summary>
    internal async Task<HomeChargingPlanStatus?> RefreshHomeChargingPlanStatusAsync(
        string vehicleId, CancellationToken cancellationToken = default)
    {
        var (pair, client) = RequirePlanContext(vehicleId, null);
        HomeChargingPlanStatus? status;
        try
        {
            status = await client.GetStatusAsync(pair.Id, cancellationToken).ConfigureAwait(false);
        }
        catch (HomeChargingPlanException error) when (error.Failure == HomeChargingPlanFailure.ComponentNotInstalled)
        {
            if (IsSelectedPlanContext(vehicleId, pair))
            {
                homeChargingPlanStatus = null;
                Enqueue(PresentSettingsChange);
            }

            return null;
        }

        if (IsSelectedPlanContext(vehicleId, pair))
        {
            homeChargingPlanStatus = status;
            if (preferences is { } store && ReadPlanRecord(pair, store) is { } record)
            {
                var updated = HomeChargingOwnership.Updated(record, status, DateTimeOffset.UtcNow);
                if (updated is { } next && next != record)
                {
                    StorePlanRecord(pair, next);
                }
            }

            Enqueue(PresentSettingsChange);
        }

        return status;
    }

    private async Task<HomeChargingPlanStatus?> ChangePlanHoldAsync(
        string vehicleId, bool pause, CancellationToken cancellationToken)
    {
        var (pair, client) = RequirePlanContext(vehicleId, null);
        if (EnterPlanAction() is false)
        {
            throw new HomeChargingPlanException(HomeChargingPlanFailure.Rejected,
                AppStrings.Get("Parity.APlanActionIsStillPending", "A plan action is still pending."));
        }

        try
        {
            var status = pause
                ? await client.PausePlanAsync(pair.Id, cancellationToken).ConfigureAwait(false)
                : await client.ResumePlanAsync(pair.Id, cancellationToken).ConfigureAwait(false);
            if (IsSelectedPlanContext(vehicleId, pair))
            {
                homeChargingPlanStatus = status;
                Enqueue(PresentSettingsChange);
                Enqueue(OnRefreshRequested);
            }

            return status;
        }
        finally
        {
            ExitPlanAction();
        }
    }

    /// <summary>
    /// Resolves the one charger a plan may act on: the car selected in the app, its paired charger,
    /// the same Home Assistant endpoint, a usable entity map and a configured plan service.
    /// </summary>
    private (NowChargerPair Pair, HomeChargingPlanClient Client) RequirePlanContext(
        string vehicleId, HomeChargingPlanRequest? request)
    {
        if (session?.SelectedScope() is not { } scope || VehicleIdForCharger(scope) != vehicleId)
        {
            throw new HomeChargingPlanException(HomeChargingPlanFailure.NotPaired);
        }

        if (ReadNowChargerPair(scope) is not { } pair
            || !pair.Entities.IsUsable
            || !Uri.TryCreate(pair.Endpoint, UriKind.Absolute, out var endpoint)
            || (request is not null && !string.Equals(request.ChargerId, pair.Id, StringComparison.Ordinal))
            || homeAssistantSession is not { IsConfigured: true } host
            || host.PlansFor(endpoint) is not { } client)
        {
            throw new HomeChargingPlanException(HomeChargingPlanFailure.NotPaired);
        }

        return (pair, client);
    }

    private bool IsSelectedPlanContext(string vehicleId, NowChargerPair pair) =>
        session?.SelectedScope() is { } scope && VehicleIdForCharger(scope) == vehicleId
        && ReadNowChargerPair(scope) == pair
        && homeAssistantSession is { IsConfigured: true };

    private bool EnterPlanAction() => Interlocked.CompareExchange(ref homeChargingPlanDispatching, 1, 0) == 0;

    private void ExitPlanAction() => Interlocked.Exchange(ref homeChargingPlanDispatching, 0);

    private static HomeChargingPlanRecord? ReadPlanRecord(NowChargerPair pair, PreferencesStore store)
    {
        var payload = store.Get(SavedPlanRecord, PlanScope(pair));
        if (string.IsNullOrWhiteSpace(payload))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<HomeChargingPlanRecord>(payload);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private void StorePlanRecord(NowChargerPair pair, HomeChargingPlanRecord record) =>
        preferences?.Set(SavedPlanRecord, JsonSerializer.Serialize(record), PlanScope(pair));

    private static PreferenceScope PlanScope(NowChargerPair pair) => new(
        PreferenceScopeKind.Vehicle,
        JsonSerializer.Serialize(new[] { "home-charging-plan", pair.Endpoint, pair.Id }));
}
