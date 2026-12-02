using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using Hisingen.App.Platform;
using Hisingen.App.Views;
using Hisingen.App.Views.Settings;
using Hisingen.Domain;
using Hisingen.Persistence.Commands;
using Hisingen.Persistence.Energy;
using Hisingen.Persistence.Preferences;
using Hisingen.Persistence.Trips;

namespace Hisingen.App;

public sealed partial class App
{
    private static readonly PreferenceDescriptor<string> SavedHomeAssistantEndpoint =
        new("validated_home_assistant_endpoint", string.Empty, value => value);
    private static readonly PreferenceDescriptor<string> PairedNowCharger =
        new("now_paired_charger", string.Empty, value => value);
    private static readonly PreferenceDescriptor<string> PendingHomeChargerAction =
        new("pending_home_charger_action", string.Empty, value => value);

    private sealed record NowChargerPair(string Id, string Name, HomeChargerEntityMap Entities, string Endpoint);
    private sealed record AwaitingCharger(ChargerAction Action, DateTimeOffset Deadline, ActionReceipt? Receipt = null);
    private readonly ConcurrentDictionary<PreferenceScope, AwaitingCharger> awaitingChargers = new();
    private int homeChargerDispatching;

    private static string ChargerIdentifier(string key, string fallback) => key;

    internal async Task RequestNowChargerActionAsync(string vehicleId, NowHomeChargerAction action)
    {
        if (session?.SelectedScope() is not { } scope || vehicleId != VehicleIdForCharger(scope)
            || action is not (NowHomeChargerAction.ChargeNow or NowHomeChargerAction.Resume
                or NowHomeChargerAction.Pause))
        {
            RefuseChargerAction(
                "NowChargerSelectionChanged",
                "The selected car changed. Nothing was sent to the charger.");
            return;
        }

        if (homeAssistantSession is not { IsConfigured: true } host
            || ownerVerifier is not { } verifier
            || !TryGetPreference(PreferenceKeys.RemoteControlsConsent, false)
            || ReadNowChargerPair(scope) is not { } pair
            || !Uri.TryCreate(pair.Endpoint, UriKind.Absolute, out var endpoint)
            || preferences is null)
        {
            RefuseChargerAction(
                "NowChargerActionUnavailable",
                "The charger command is unavailable. Check Home Charging settings and remote-command authorization.");
            return;
        }

        if (Interlocked.CompareExchange(ref homeChargerDispatching, 1, 0) != 0)
        {
            RefuseChargerAction(
                "NowChargerActionPending",
                "A charger action is still pending. Check its status before trying again.");
            return;
        }

        var intent = action == NowHomeChargerAction.Pause ? ChargerAction.Pause : ChargerAction.Start;
        var chargerScope = ChargerActionScope(endpoint, pair.Id);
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

            if (host.ReadPairedCharger(pair.Id, pair.Entities, endpoint) is not { } current
                || !CanActOnCharger(current, intent, DateTimeOffset.UtcNow))
            {
                RefuseChargerAction(
                    "NowChargerCannotAct",
                    "The charger is not ready for that action. Its latest state is still shown.");
                return;
            }

            var at = DateTimeOffset.UtcNow;
            var pending = new AwaitingCharger(intent, at + HomeChargingConfirmation.Window);
            preferences.Set(PendingHomeChargerAction, JsonSerializer.Serialize(pending), chargerScope);
            awaitingChargers[chargerScope] = pending;
            admitted = true;
            Enqueue(PresentSettingsChange);
            using var transportTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var receipt = await host.SendPairedChargerActionAsync(
                pair.Id, pair.Entities, intent, transportTimeout.Token, endpoint);
            awaitingChargers[chargerScope] = pending with { Receipt = receipt };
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
        { Error: { Kind: HomeAssistantFailure.Rejected, StatusCode: >= 400 and < 500 and not 408 } });

    private static PreferenceScope ChargerActionScope(Uri endpoint, string chargerId) =>
        new(PreferenceScopeKind.Vehicle, JsonSerializer.Serialize(new[]
        {
            endpoint.GetLeftPart(UriPartial.Path).TrimEnd('/'), chargerId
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
        try
        {
            var pair = string.IsNullOrWhiteSpace(payload) ? null : JsonSerializer.Deserialize<NowChargerPair>(payload);
            return pair?.Endpoint == store.Get(SavedHomeAssistantEndpoint) ? pair : null;
        }
        catch (JsonException)
        {
            return null;
        }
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
        catch (HomeAssistantException)
        {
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
            if (homeAssistantSession is { IsConfigured: true } host && ReadNowChargerPair(scope) is not null)
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromSeconds(4));
                await host.RefreshChargerStatesAsync(timeout.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
        }
        catch (HomeAssistantException)
        {
        }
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
        Enqueue(PresentSettingsChange);
        return Task.FromResult(SettingsActionResult.Ok(
            Localized("NowChargerPaired", "The charger is paired with this car.")));
    }

    private HomeChargerViewModel? HomeChargerViewModelOf(
        TripHistoryScope? scope, string? modelName, DateTimeOffset now)
    {
        if (string.IsNullOrEmpty(TryGetPreference(SavedHomeAssistantEndpoint, string.Empty))
            || ReadNowChargerPair(scope) is not { } pair)
        {
            return null;
        }

        var model = new HomeChargerViewModel
        {
            TitleText = pair.Name,
            VehicleLineText = modelName ?? string.Empty,
            ShowsScheduleActions = false,
            CanSendCommands = false,
            CanEditPlan = false
        };
        var snapshot = Uri.TryCreate(pair.Endpoint, UriKind.Absolute, out var endpoint)
            ? homeAssistantSession?.ReadPairedCharger(pair.Id, pair.Entities, endpoint) : null;
        if (snapshot is null)
        {
            model.NeedsSavedLogin = homeAssistantSession?.IsConfigured != true;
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
        var chargerScope = ChargerActionScope(endpoint!, pair.Id);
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
                && homeAssistantSession?.ConfirmChargerAction(sent, snapshot) == SessionConfirmation.Confirmed)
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
}
