using System.ComponentModel;
using System.Text.Json;
using Hisingen.Persistence.Commands;
using Hisingen.Persistence.Energy;
using Hisingen.Persistence.Providers;
using Hisingen.Persistence.Refresh;
using Hisingen.Persistence.Security;
using Hisingen.Persistence.Trips;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

/// <summary>
/// The silent catch sites in Persistence report through their optional diagnostic callback
/// (the PolestarProviderAdapter report pattern), keep their original outcome, and never let
/// a throwing callback surface. Null callbacks keep the pre-existing behavior.
/// </summary>
[TestClass]
public sealed class DiagnosticCallbackTests
{
    private static readonly DateTimeOffset Now = new(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);

    // TokenLifecycle: an unstored rotated token reports the persist fault and stays usable.
    [TestMethod]
    public async Task TokenLifecycleReportsAFailedPersistAndKeepsTheGrantUnstored()
    {
        var reports = new List<Exception>();

        var (outcome, persistence) = await RunFailedPersist(reports.Add);

        Assert.AreEqual(TokenLifecycle.Outcome.Refreshed, outcome);
        Assert.AreEqual(TokenLifecycle.PersistenceState.Unstored, persistence);
        Assert.AreEqual(1, reports.Count);
        Assert.IsInstanceOfType<IOException>(reports[0]);
    }

    [TestMethod]
    public async Task TokenLifecycleSwallowsAThrowingCallback()
    {
        var (outcome, persistence) = await RunFailedPersist(
            _ => throw new InvalidOperationException("Diagnostic sink failed."));

        Assert.AreEqual(TokenLifecycle.Outcome.Refreshed, outcome);
        Assert.AreEqual(TokenLifecycle.PersistenceState.Unstored, persistence);
    }

    private static async Task<(TokenLifecycle.Outcome, TokenLifecycle.PersistenceState)> RunFailedPersist(
        Action<Exception> report)
    {
        var lifecycle = new TokenLifecycle(
            new TokenLifecycle.Policy(_ => 60, TimeSpan.Zero),
            _ => throw new IOException("store unavailable"),
            report: report);

        var outcome = await lifecycle.Refresh(
            TokenLifecycle.Reason.RenewalWindow,
            Now,
            () => true,
            () => Task.FromResult(new TokenLifecycle.Grant("access-1", "refresh-1", 3600)));

        return (outcome, lifecycle.RefreshPersistence);
    }

    // PolestarProvider: a rotated token the store refuses reports once and stays unstored.
    [TestMethod]
    public async Task PolestarReportsARotatedTokenTheStoreRefused()
    {
        var reports = new List<Exception>();
        var store = new WriteFailingStore(
            new CredentialScope("polestar", "account", CredentialGrant.Read), "old-refresh");
        var provider = new PolestarProvider(
            new FixedPolestarTransport(),
            store,
            new TokenLifecycle(new TokenLifecycle.Policy(_ => 60, TimeSpan.Zero)),
            () => Now,
            report: reports.Add);

        _ = await provider.DiscoverAsync("account");

        Assert.IsTrue(provider.HasUnstoredGrant("account", CredentialGrant.Read));
        Assert.AreEqual(1, reports.Count);
        Assert.IsInstanceOfType<IOException>(reports[0]);
    }

    // PolestarProvider: a quota persist fault reports and the in-memory spend still holds.
    [TestMethod]
    public async Task PolestarReportsAQuotaPersistFault()
    {
        var reports = new List<Exception>();
        var vehicle = new TripHistoryScope(PolestarProvider.ProviderName, "account-1", "YSMVSEDE6PL147228");
        var tokens = new TokenLifecycle(new TokenLifecycle.Policy(_ => 60, TimeSpan.Zero));
        tokens.Adopt(new TokenLifecycle.Grant("access-1", null, 3600), Now);
        var provider = new PolestarProvider(
            new PortalTransport(),
            new InMemoryCredentialStore(),
            tokens,
            () => Now,
            PolestarMode.DataPortal,
            persistQuota: _ => throw new IOException("quota store unavailable"),
            report: reports.Add);

        _ = await provider.ReadTelemetryAsync(vehicle);

        Assert.AreEqual(1, reports.Count);
        Assert.IsInstanceOfType<IOException>(reports[0]);
    }

    // VolvoProvider: a rotated read token the store refuses reports once and stays unstored.
    [TestMethod]
    public async Task VolvoReportsARotatedTokenTheStoreRefused()
    {
        var reports = new List<Exception>();
        var store = new WriteFailingStore(
            new CredentialScope("volvo", "account", CredentialGrant.Read), "old-refresh");
        var provider = new VolvoProvider(
            new FixedVolvoTransport(),
            store,
            new TokenLifecycle(new TokenLifecycle.Policy(_ => 60, TimeSpan.Zero)),
            () => Now,
            report: reports.Add);

        _ = await provider.DiscoverAsync(new VolvoRequestScope("account"));

        Assert.IsTrue(provider.HasUnstoredGrant("account", CredentialGrant.Read));
        Assert.AreEqual(1, reports.Count);
        Assert.IsInstanceOfType<IOException>(reports[0]);
    }

    // VolvoProvider: deleting the retired command grant after a failed rotation reports the
    // delete fault, and the send still fails closed as credential preparation.
    [TestMethod]
    public async Task VolvoReportsAFailedRetiredGrantDelete()
    {
        var reports = new List<Exception>();
        var scope = new TripHistoryScope("volvo", "account", "YV1TEST0000000001");
        var store = new WriteAndDeleteFailingStore();
        store.Seed(
            new CredentialScope(scope.Provider, scope.AccountId, CredentialGrant.Identity), "subject");
        store.Seed(
            new CredentialScope(scope.Provider, scope.AccountId, CredentialGrant.Write),
            JsonSerializer.Serialize(new
            {
                RefreshToken = "old-command-refresh",
                Subject = "subject",
                Scopes = new[] { "conve:lock" }
            }));
        var tokens = new TokenLifecycle(new TokenLifecycle.Policy(_ => 60, TimeSpan.Zero));
        tokens.Adopt(new TokenLifecycle.Grant("read-access", "read-refresh", 3600), Now);
        var provider = new VolvoProvider(
            new RotatingVolvoCommandTransport(), store, tokens, () => Now, report: reports.Add);

        var result = await provider.CreateCommandSink().SendAsync(
            CommandCase.Lock, scope, new Dictionary<string, string>(),
            CredentialGrant.Write, CancellationToken.None);

        Assert.IsFalse(result.Accepted);
        Assert.AreEqual("credential_preparation_failed", result.Error);
        Assert.AreEqual(1, reports.Count);
        Assert.IsInstanceOfType<IOException>(reports[0]);
        Assert.AreEqual("credential delete unavailable", reports[0].Message);
    }

    // VolvoProviderAdapter mirrors the Polestar adapter: report the read fault, then rethrow.
    [TestMethod]
    public async Task VolvoAdapterReportsTheReadFaultAndRethrows()
    {
        var reports = new List<Exception>();
        var provider = ThrowingVolvoProvider();
        var adapter = new VolvoProviderAdapter(provider, report: reports.Add);
        var scope = new TripHistoryScope("volvo", "account-1", "YV1FIXTURE0000001");

        var fault = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => adapter.ReadTelemetryAsync(scope, CancellationToken.None));

        Assert.AreEqual("volvo transport down", fault.Message);
        Assert.AreEqual(1, reports.Count);
        Assert.AreSame(fault, reports[0]);
    }

    [TestMethod]
    public async Task VolvoAdapterSwallowsAThrowingCallbackAndRethrowsTheFault()
    {
        var adapter = new VolvoProviderAdapter(
            ThrowingVolvoProvider(),
            report: _ => throw new InvalidOperationException("Diagnostic sink failed."));
        var scope = new TripHistoryScope("volvo", "account-1", "YV1FIXTURE0000001");

        var fault = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => adapter.ReadTelemetryAsync(scope, CancellationToken.None));

        Assert.AreEqual("volvo transport down", fault.Message);
    }

    private static VolvoProvider ThrowingVolvoProvider()
    {
        var credentials = new InMemoryCredentialStore();
        credentials.Write(
            new CredentialScope("volvo", "account-1", CredentialGrant.Read), "refresh-0");
        return new VolvoProvider(
            new ThrowingVolvoTransport(),
            credentials,
            new TokenLifecycle(new TokenLifecycle.Policy(_ => 60, TimeSpan.Zero)),
            () => Now);
    }

    // VehicleRefreshCoordinator: a faulted fetch reports once and retains the failure state.
    [TestMethod]
    public async Task CoordinatorReportsAFaultedFetchAndRetainsAfterFailure()
    {
        var reports = new List<Exception>();
        var scope = new TripHistoryScope("volvo", "account-1", "VIN-1");
        var coordinator = new VehicleRefreshCoordinator(now: () => Now, report: reports.Add);
        coordinator.Select("volvo", "account-1", "VIN-1");

        var result = await coordinator.RefreshAsync(
            scope, _ => Task.FromException<ReadingSnapshot>(new InvalidOperationException("fetch failed")));

        Assert.AreEqual(RefreshStatus.Failed, result.Status);
        Assert.AreEqual(1, reports.Count);
        Assert.AreEqual("fetch failed", reports[0].Message);
    }

    [TestMethod]
    public async Task CoordinatorSwallowsAThrowingCallbackAndUnwiredKeepsRetaining()
    {
        var scope = new TripHistoryScope("volvo", "account-1", "VIN-1");
        var throwing = new VehicleRefreshCoordinator(
            now: () => Now,
            report: _ => throw new InvalidOperationException("Diagnostic sink failed."));
        throwing.Select("volvo", "account-1", "VIN-1");

        var swallowed = await throwing.RefreshAsync(
            scope, _ => Task.FromException<ReadingSnapshot>(new InvalidOperationException("fetch failed")));
        Assert.AreEqual(RefreshStatus.Failed, swallowed.Status);

        var unwired = new VehicleRefreshCoordinator(now: () => Now);
        unwired.Select("volvo", "account-1", "VIN-1");
        var retained = await unwired.RefreshAsync(
            scope, _ => Task.FromException<ReadingSnapshot>(new InvalidOperationException("fetch failed")));
        Assert.AreEqual(RefreshStatus.Failed, retained.Status);
    }

    // RefreshScheduler: a faulted attempt reports once and still applies the failure backoff.
    [TestMethod]
    public async Task SchedulerReportsAFaultedAttemptAndAppliesFailureBackoff()
    {
        var reports = new List<Exception>();
        using var scheduler = FaultingScheduler(reports.Add);

        scheduler.RequestRefresh();
        var attempt = scheduler.CurrentAttempt;
        Assert.IsNotNull(attempt);
        await attempt!;

        Assert.AreEqual(1, scheduler.FailureCount);
        Assert.AreEqual(1, reports.Count);
        Assert.AreEqual("attempt failed", reports[0].Message);
    }

    [TestMethod]
    public async Task SchedulerSwallowsAThrowingCallback()
    {
        using var scheduler = FaultingScheduler(
            _ => throw new InvalidOperationException("Diagnostic sink failed."));

        scheduler.RequestRefresh();
        var attempt = scheduler.CurrentAttempt;
        Assert.IsNotNull(attempt);
        await attempt!;

        Assert.AreEqual(1, scheduler.FailureCount);
    }

    private static RefreshScheduler FaultingScheduler(Action<Exception> report) => new(
        () => Now,
        _ => Task.FromException<RefreshOutcome>(new InvalidOperationException("attempt failed")),
        (wait, cancellationToken) => Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken),
        () => 0.0,
        report: report);

    // CommandAuthority: filing an unknown-outcome receipt against a vanished store reports
    // the fault, and the in-memory hold still blocks a resend.
    [TestMethod]
    public async Task CommandAuthorityReportsAFailedUnknownReceiptFiling()
    {
        var reports = new List<Exception>();
        var directory = Path.Combine(
            Path.GetTempPath(), "hisingen-diag-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var store = new CommandReceiptStore(Path.Combine(directory, "receipts.sqlite3"), () => Now);
            var vehicle = new TripHistoryScope("volvo", "account-1", "VIN-1");
            var authority = new CommandAuthority(
                () => Now, TimeSpan.FromMilliseconds(30), receiptStore: store, report: reports.Add);
            authority.Select("volvo", "account-1", "VIN-1");
            authority.SetOptIn(CommandAuthority.RemoteCommandsFeature, true);
            authority.SetCapability(vehicle, nameof(CommandCase.Lock), true);
            Directory.Delete(directory, recursive: true);

            var transport = new SlowTransport();
            var request = new CommandRequest(
                CommandCase.Lock, vehicle, new Dictionary<string, string>(),
                CommandAuthority.RemoteCommandsFeature, nameof(CommandCase.Lock), false);

            var result = await authority.ExecuteAsync(request, new AlwaysVerifier(), transport);

            Assert.AreEqual(CommandStatus.UnknownOutcome, result.Status);
            Assert.AreEqual(1, reports.Count);
            Assert.IsTrue(
                reports[0] is IOException or Microsoft.Data.Sqlite.SqliteException,
                $"Unexpected filing fault type {reports[0].GetType().Name}");

            var retry = await authority.ExecuteAsync(request, new AlwaysVerifier(), transport);
            Assert.AreEqual(CommandStatus.DeniedCooldown, retry.Status);
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    // HomeAssistantWebSocket: connect, send and receive faults report once each and convert
    // to the closed-socket outcome instead of throwing across the seam.
    [TestMethod]
    public async Task HomeAssistantSocketReportsConnectSendAndReceiveFaults()
    {
        var url = new Uri("https://ha.example.invalid:8123/api/websocket");

        var connectReports = new List<Exception>();
        using (var socket = new HomeAssistantWebSocket(
            url, "token",
            new FakeSocketConnection(connectFault: new InvalidOperationException("connect failed")),
            connectReports.Add))
        {
            Assert.IsNull(await socket.ReceiveAsync(CancellationToken.None));
        }

        Assert.AreEqual(1, connectReports.Count);
        Assert.AreEqual("connect failed", connectReports[0].Message);

        var sendReports = new List<Exception>();
        using (var socket = new HomeAssistantWebSocket(
            url, "token",
            new FakeSocketConnection(sendFault: new InvalidOperationException("send failed")),
            sendReports.Add))
        {
            await socket.SendAsync("frame", CancellationToken.None);
        }

        Assert.AreEqual(1, sendReports.Count);
        Assert.AreEqual("send failed", sendReports[0].Message);

        var receiveReports = new List<Exception>();
        using (var socket = new HomeAssistantWebSocket(
            url, "token",
            new FakeSocketConnection(receiveFault: new InvalidOperationException("receive failed")),
            receiveReports.Add))
        {
            Assert.IsNull(await socket.ReceiveAsync(CancellationToken.None));
        }

        Assert.AreEqual(1, receiveReports.Count);
        Assert.AreEqual("receive failed", receiveReports[0].Message);
    }

    [TestMethod]
    public async Task HomeAssistantSocketSwallowsAThrowingCallback()
    {
        var url = new Uri("https://ha.example.invalid:8123/api/websocket");
        using var socket = new HomeAssistantWebSocket(
            url, "token",
            new FakeSocketConnection(sendFault: new InvalidOperationException("send failed")),
            _ => throw new InvalidOperationException("Diagnostic sink failed."));

        await socket.SendAsync("frame", CancellationToken.None);
    }

    // HomeAssistantHttpTransport: the report supplied at construction reaches the socket the
    // transport opens, so a refused connect is reported instead of swallowed silently. The
    // loopback discard port refuses the connect; the bounded token only caps a hung handshake.
    [TestMethod]
    public async Task HomeAssistantTransportReportsFaultsFromItsOpenedSocket()
    {
        var reports = new List<Exception>();
        var baseUri = new Uri("http://127.0.0.1:9/");
        using var transport = new HomeAssistantHttpTransport(baseUri, "token", report: reports.Add);
        using var socket = transport.OpenSocket(HomeAssistantHttpTransport.WebSocketUri(baseUri));
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        Assert.IsNull(await socket.ReceiveAsync(cancellation.Token));

        Assert.AreEqual(1, reports.Count);
    }

    [TestMethod]
    public async Task HomeAssistantTransportSwallowsAThrowingSocketCallback()
    {
        var baseUri = new Uri("http://127.0.0.1:9/");
        using var transport = new HomeAssistantHttpTransport(
            baseUri, "token",
            report: _ => throw new InvalidOperationException("Diagnostic sink failed."));
        using var socket = transport.OpenSocket(HomeAssistantHttpTransport.WebSocketUri(baseUri));
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        Assert.IsNull(await socket.ReceiveAsync(cancellation.Token));
    }

    // OAuthCallbackAuthority: a fault inside validation reports its type and keeps the exact
    // rejection reason and the live-flow restore semantics.
    [TestMethod]
    public void OAuthCallbackReportsAValidationFaultAndKeepsTheRejectReason()
    {
        var reports = new List<Exception>();

        var (result, pending) = RunOAuthValidationFault(reports.Add);

        Assert.IsFalse(result.Accepted);
        Assert.AreEqual("invalid-callback", result.Reason);
        Assert.AreEqual(1, reports.Count);
        Assert.IsInstanceOfType<InvalidOperationException>(reports[0]);
        Assert.IsTrue(pending, "A faulted live flow is restored for the genuine callback.");
    }

    [TestMethod]
    public void OAuthCallbackSwallowsAThrowingCallback()
    {
        var (result, _) = RunOAuthValidationFault(
            _ => throw new InvalidOperationException("Diagnostic sink failed."));

        Assert.IsFalse(result.Accepted);
        Assert.AreEqual("invalid-callback", result.Reason);
    }

    private static (OAuthCallbackAuthority.CallbackResult Result, bool Pending) RunOAuthValidationFault(
        Action<Exception> report)
    {
        const string redirect = "http://127.0.0.1:49152/callback";
        var calls = 0;
        var throwOnCall = int.MaxValue;

        DateTimeOffset Clock()
        {
            calls++;
            if (calls == throwOnCall)
            {
                throw new InvalidOperationException("Clock fault during validation.");
            }

            return Now;
        }

        var authority = new OAuthCallbackAuthority(Clock, report: report);
        authority.RegisterRedirect("volvo", redirect);
        var request = authority.Begin("volvo", "account");

        // The prune at Complete entry is call 1; the expiry check inside validation is
        // call 2; the finally restore is call 3 and must succeed again.
        calls = 0;
        throwOnCall = 2;
        var result = authority.Complete(
            "volvo", "account",
            new Uri($"{redirect}?code=abc&state={request.State}"),
            verifier: "verifier-that-will-not-be-reached");

        return (result, authority.IsFlowPending(request.State));
    }

    // DpapiCredentialStore: a blob protected under another entropy reads absent and reports
    // the decrypt fault instead of failing silently.
    [TestMethod]
    [OSCondition(OperatingSystems.Windows)]
    public void DpapiReportsADecryptFaultAndReadsAbsent()
    {
        var directory = Path.Combine(
            Path.GetTempPath(), "hisingen-diag-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var scope = new CredentialScope("volvo", "account-1", CredentialGrant.Read);
            new DpapiCredentialStore(directory).Write(scope, "secret");

            var reports = new List<Exception>();
            var other = new DpapiCredentialStore(
                directory, "other-entropy"u8.ToArray(), reports.Add);
            Assert.IsNull(other.Read(scope));
            Assert.AreEqual(1, reports.Count);
            Assert.IsInstanceOfType<Win32Exception>(reports[0]);

            var throwing = new DpapiCredentialStore(
                directory, "other-entropy"u8.ToArray(),
                _ => throw new InvalidOperationException("Diagnostic sink failed."));
            Assert.IsNull(throwing.Read(scope), "A throwing callback never surfaces from Read.");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private sealed class WriteFailingStore : IProtectedCredentialStore
    {
        private readonly Dictionary<CredentialScope, string> values = [];

        public WriteFailingStore(CredentialScope scope, string value) => values[scope] = value;

        public void Write(CredentialScope scope, string secret) =>
            throw new IOException("store unavailable");

        public string? Read(CredentialScope scope) => values.GetValueOrDefault(scope);
        public bool Delete(CredentialScope scope) => values.Remove(scope);
        public int DeleteAccount(string provider, string accountId) => 0;
    }

    private sealed class WriteAndDeleteFailingStore : IProtectedCredentialStore
    {
        private readonly Dictionary<CredentialScope, string> values = [];

        public void Seed(CredentialScope scope, string secret) => values[scope] = secret;

        public void Write(CredentialScope scope, string secret) =>
            throw new IOException("command store unavailable");

        public string? Read(CredentialScope scope) => values.GetValueOrDefault(scope);

        public bool Delete(CredentialScope scope) =>
            throw new IOException("credential delete unavailable");

        public int DeleteAccount(string provider, string accountId) => 0;
    }

    private sealed class FixedPolestarTransport : IPolestarTransport
    {
        public Task<PolestarHttpResponse> SendAsync(
            Uri uri, IReadOnlyDictionary<string, string> headers, string? body,
            CancellationToken cancellationToken) =>
            Task.FromResult(PolestarHttpResponse.Json(
                200,
                uri.AbsolutePath.EndsWith("/token.oauth2", StringComparison.Ordinal)
                    ? """{"access_token":"new-access","refresh_token":"new-refresh","expires_in":3600}"""
                    : """{"data":{"getConsumerCarsV2":[]}}"""));
    }

    private sealed class PortalTransport : IPolestarTransport
    {
        public Task<PolestarHttpResponse> SendAsync(
            Uri uri, IReadOnlyDictionary<string, string> headers, string? body,
            CancellationToken cancellationToken)
        {
            if (uri.AbsolutePath.EndsWith("/telemetry/battery", StringComparison.Ordinal))
            {
                return Task.FromResult(PolestarHttpResponse.Json(200,
                    """{"data":{"vin":"YSMVSEDE6PL147228","batteryChargeLevelPercentage":78.5,"estimatedDistanceToEmptyKm":340,"chargingPowerWatts":48500,"chargingStatusV2":"FAST_CHARGING"},"meta":{"vin":"YSMVSEDE6PL147228","domain":"battery"}}"""));
            }

            if (uri.AbsolutePath.EndsWith("/telemetry/odometer", StringComparison.Ordinal))
            {
                return Task.FromResult(PolestarHttpResponse.Json(200,
                    """{"data":{"vin":"YSMVSEDE6PL147228","odometerMeters":42150800},"meta":{"vin":"YSMVSEDE6PL147228","domain":"odometer"}}"""));
            }

            throw new InvalidOperationException("Unmapped URI; live calls are disabled.");
        }
    }

    private sealed class FixedVolvoTransport : IVolvoTransport
    {
        public Task<VolvoHttpResponse> SendAsync(
            string path, IReadOnlyDictionary<string, string> headers, string? body,
            CancellationToken cancellationToken) =>
            Task.FromResult(new VolvoHttpResponse(
                200,
                path == "/oauth/token"
                    ? """{"data":{"access_token":"new-access","refresh_token":"new-refresh","expires_in":3600}}"""
                    : """{"data":[]}"""));
    }

    private sealed class ThrowingVolvoTransport : IVolvoTransport
    {
        public Task<VolvoHttpResponse> SendAsync(
            string path, IReadOnlyDictionary<string, string> headers, string? body,
            CancellationToken cancellationToken) =>
            throw new InvalidOperationException("volvo transport down");
    }

    private sealed class RotatingVolvoCommandTransport : IVolvoTransport
    {
        public Task<VolvoHttpResponse> SendAsync(
            string path, IReadOnlyDictionary<string, string> headers, string? body,
            CancellationToken cancellationToken)
        {
            var json = path switch
            {
                "/command-list" => """{"data":[{"command":"lock"}]}""",
                "/oauth/token" => """{"access_token":"write-access","refresh_token":"new-command-refresh","expires_in":3600,"scope":"conve:lock"}""",
                "/oauth/userinfo" => """{"sub":"subject"}""",
                "/command/lock" => """{"data":{"invokeStatus":"COMPLETED"}}""",
                _ => throw new InvalidOperationException("Unexpected Volvo test request.")
            };
            return Task.FromResult(new VolvoHttpResponse(200, json));
        }
    }

    private sealed class AlwaysVerifier : IOwnerVerifier
    {
        public Task<bool> VerifyAsync(CancellationToken cancellationToken) => Task.FromResult(true);
    }

    private sealed class SlowTransport : ICommandTransport
    {
        public async Task<bool> SendAsync(
            CommandRequest request, string receiptId, CancellationToken cancellationToken)
        {
            await Task.Delay(TimeSpan.FromSeconds(5), cancellationToken).ConfigureAwait(false);
            return true;
        }
    }

    private sealed class FakeSocketConnection(
        Exception? connectFault = null,
        Exception? sendFault = null,
        Exception? receiveFault = null) : IHomeAssistantWebSocketConnection
    {
        public Task ConnectAsync(Uri url, string token, CancellationToken cancellationToken) =>
            connectFault is null ? Task.CompletedTask : Task.FromException(connectFault);

        public Task SendAsync(string frame, CancellationToken cancellationToken) =>
            sendFault is null ? Task.CompletedTask : Task.FromException(sendFault);

        public Task<string?> ReceiveAsync(int maxBytes, CancellationToken cancellationToken) =>
            receiveFault is null
                ? Task.FromResult<string?>("""{"type":"result"}""")
                : Task.FromException<string?>(receiveFault);

        public void Dispose()
        {
        }
    }
}
