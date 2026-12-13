using System.Security.Cryptography;
using System.Text;

namespace Hisingen.Persistence.Security;

/// <summary>A refresh token that was already rotated was presented again: fail closed.</summary>
public sealed class TokenReplayException(string message) : InvalidOperationException(message);

public static class TokenLifetimePolicy
{
    public const double MinimumSeconds = 1d;
    public const double MaximumSeconds = 31_536_000d;

    public static bool IsValid(double value) =>
        double.IsFinite(value) && value >= MinimumSeconds && value <= MaximumSeconds;
}

/// <summary>
/// One provider's refresh-token lifetime: single-flight renewal, rotate-on-use persistence,
/// dead-grant classification and epoch-checked adoption. The provider owns the wire transport
/// and its own error vocabulary; this class owns the invariants shared by every provider.
/// </summary>
public sealed class TokenLifecycle
{
    public readonly record struct Grant(string AccessToken, string? RefreshToken, double ExpiresIn);

    public enum Reason
    {
        RenewalWindow,
        ServerRefused
    }

    public enum Outcome
    {
        Refreshed,
        NotNeeded,
        DeadGrant
    }

    public enum PersistenceState
    {
        NotConfigured,
        Durable,
        Unstored
    }

    public sealed record Policy(Func<double, double> RenewalMargin, TimeSpan MinimumRegrantInterval);

    private const int AppliedFlightMemory = 8;
    private const int RetiredTokenMemory = 8;
    private static readonly TimeSpan DefaultRefreshLockTimeout = TimeSpan.FromSeconds(30);
    private readonly object gate = new();
    private readonly Policy policy;
    private readonly Action<string>? persist;
    private readonly Action<Exception>? report;
    private readonly Func<Exception, bool>? isDeadGrant;
    private readonly Func<string?>? readPersisted;
    private readonly TimeSpan refreshLockTimeout;
    private readonly List<string> retiredTokens = [];
    private long generation;
    private bool replayDetected;
    private string? accessToken;
    private string? refreshToken;
    private string? unstoredRefreshToken;
    private DateTimeOffset? tokenExpiry;
    private double tokenLifetime;
    private DateTimeOffset? lastGrantAt;
    private Guid? inFlightId;
    private Task<Grant>? inFlightTask;
    private CancellationTokenSource? inFlightCancellation;
    private PersistenceState persistenceState = PersistenceState.NotConfigured;
    private readonly HashSet<Guid> carriedFlights = [];
    private readonly List<Guid> appliedFlights = [];

    public TokenLifecycle(
        Policy policy,
        Action<string>? persist = null,
        Func<Exception, bool>? isDeadGrant = null,
        Func<string?>? readPersisted = null,
        TimeSpan? refreshLockTimeout = null,
        Action<Exception>? report = null)
    {
        this.policy = policy ?? throw new ArgumentNullException(nameof(policy));
        this.persist = persist;
        this.report = report;
        this.isDeadGrant = isDeadGrant;
        this.readPersisted = readPersisted;
        this.refreshLockTimeout = refreshLockTimeout ?? DefaultRefreshLockTimeout;
        if (this.refreshLockTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(refreshLockTimeout));
        }
    }

    /// <summary>
    /// Builds a lifecycle from the protected store: a rotated refresh token is written to
    /// <paramref name="scope"/> immediately, and a grant the provider classifies as permanently
    /// dead drops the stored copy so a restart cannot replay it. The classifier belongs to the
    /// provider's own error vocabulary; the purge is shared.
    /// </summary>
    public static TokenLifecycle ForProtectedStore(
        Policy policy,
        IProtectedCredentialStore store,
        CredentialScope scope,
        Func<Exception, bool> isDeadGrant,
        Action<Exception>? report = null)
    {
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(isDeadGrant);
        TokenLifecycle? created = null;
        created = new TokenLifecycle(
            policy,
            token => store.Write(scope, token),
            exception =>
            {
                if (!isDeadGrant(exception))
                {
                    return false;
                }

                // The classifier runs outside the lifecycle gate, so resetting here is safe.
                // A terminal grant must disappear from disk and memory together.
                store.Delete(scope);
                created!.Reset();
                return true;
            },
            () => store.Read(scope),
            report: report);
        return created;
    }

    public string? AccessToken
    {
        get { lock (gate) return accessToken; }
        set { lock (gate) accessToken = value; }
    }

    public string? RefreshToken
    {
        get { lock (gate) return refreshToken; }
        set
        {
            lock (gate)
            {
                refreshToken = value;
                unstoredRefreshToken = null;
                persistenceState = persist is null
                    ? PersistenceState.NotConfigured
                    : PersistenceState.Durable;
            }
        }
    }

    public DateTimeOffset? TokenExpiry
    {
        get { lock (gate) return tokenExpiry; }
        set { lock (gate) tokenExpiry = value; }
    }

    public double TokenLifetime
    {
        get { lock (gate) return tokenLifetime; }
        set { lock (gate) tokenLifetime = value; }
    }

    public PersistenceState RefreshPersistence
    {
        get { lock (gate) return persistenceState; }
    }

    public bool HasUnstoredRefreshToken
    {
        get { lock (gate) return unstoredRefreshToken is not null; }
    }

    /// <summary>The rotation generation. Every refresh-token rotation and observed cross-process
    /// rotation advances it, so a caller can tell that the credential it read is stale.</summary>
    public long Generation
    {
        get { lock (gate) return generation; }
    }

    /// <summary>True after an already-retired refresh token was presented. That grant is refused.</summary>
    public bool ReplayDetected
    {
        get { lock (gate) return replayDetected; }
    }

    public bool IsRetired(string? token)
    {
        lock (gate)
        {
            return !string.IsNullOrWhiteSpace(token)
                && retiredTokens.Contains(Fingerprint(token), StringComparer.Ordinal);
        }
    }

    public async Task<Outcome> Refresh(
        Reason reason,
        DateTimeOffset now,
        Func<bool> epochIsCurrent,
        Func<Task<Grant>> grant,
        string? rejectedToken = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(epochIsCurrent);
        ArgumentNullException.ThrowIfNull(grant);

        Task<Grant>? flight = null;
        Guid id = Guid.Empty;
        CancellationTokenSource? ownedCancellation = null;
        var replay = false;
        lock (gate)
        {
            if (!NeedsGrant(reason, rejectedToken, now))
            {
                return Outcome.NotNeeded;
            }

            // A refresh token this lifecycle already rotated away is a replay, not a credential
            // to spend again. Fail closed and drop the stale copy instead of asking the server.
            if (refreshToken is not null && IsRetiredLocked(refreshToken))
            {
                replay = true;
                replayDetected = true;
                // Cancel under the gate; the invocation that created the flight
                // still owns its source and disposes it when the flight completes.
                ResetLocked(keepRefreshToken: false, keepAccessToken: false)?.Cancel();
            }
            else if (inFlightTask is { } existing)
            {
                flight = existing;
                id = inFlightId!.Value;
            }
            else
            {
                id = Guid.NewGuid();
                var cancellation = new CancellationTokenSource();
                ownedCancellation = cancellation;
                var protectedToken = refreshToken;
                flight = Task.Run(
                    () => RunGrantExclusive(grant, protectedToken, cancellation.Token),
                    cancellation.Token);
                inFlightId = id;
                inFlightTask = flight;
                inFlightCancellation = cancellation;
            }
        }

        if (replay)
        {
            return Outcome.DeadGrant;
        }

        try
        {
            // Joiners await the shared flight with their own token, so a cancelled
            // joiner (suspend/shutdown) observes cancellation promptly instead of
            // stalling until the grant completes. WaitAsync abandonment neither
            // cancels the shared flight nor disposes anything. The creator keeps
            // awaiting the flight itself, so it still reaches the finally below
            // only after the flight has completed and may dispose its source.
            var result = ownedCancellation is null
                ? await flight!.WaitAsync(cancellationToken).ConfigureAwait(false)
                : await flight!.ConfigureAwait(false);
            var current = epochIsCurrent();
            if (!AdoptIfCurrent(result, id, now, current))
            {
                throw new OperationCanceledException();
            }

            return Outcome.Refreshed;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            lock (gate)
            {
                carriedFlights.Remove(id);
                if (inFlightId == id)
                {
                    inFlightId = null;
                    inFlightTask = null;
                    inFlightCancellation?.Cancel();
                    inFlightCancellation = null;
                }
            }

            if (!epochIsCurrent())
            {
                throw new OperationCanceledException();
            }

            if (isDeadGrant?.Invoke(exception) == true)
            {
                return Outcome.DeadGrant;
            }

            throw;
        }
        finally
        {
            // Only the creator clears the in-flight slot and disposes its source.
            // A joiner may reach this finally early by abandoning the flight via
            // its own token (WaitAsync above) while the grant is still running
            // for the creator and other joiners; clearing the slot or disposing
            // here would orphan that still-running flight. The creator always
            // awaits the flight to completion and reaches this finally, so the
            // slot is still cleared and the source disposed exactly once.
            if (ownedCancellation is not null)
            {
                lock (gate)
                {
                    if (inFlightId == id && !carriedFlights.Contains(id))
                    {
                        inFlightId = null;
                        inFlightTask = null;
                        inFlightCancellation = null;
                    }

                    // The flight has completed by now (this finally follows the
                    // creator's await). Every Cancel() on the source is issued
                    // under this gate, so disposing here cannot race a cancel or
                    // a token observer from the finished grant.
                    ownedCancellation.Dispose();
                }
            }
        }
    }

    /// <summary>
    /// Runs one grant on a dedicated thread while holding the named cross-process lock for the
    /// token being rotated. Reloading the persisted token under the lock lets a second process
    /// adopt a rotation that landed while it waited instead of replaying the token it started with.
    /// </summary>
    private Grant RunGrantExclusive(
        Func<Task<Grant>> grant, string? protectedToken, CancellationToken cancellationToken)
    {
        var token = protectedToken;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            using var lease = TokenRefreshMutex.Acquire(token, refreshLockTimeout, cancellationToken);
            var persisted = readPersisted?.Invoke();
            if (!string.IsNullOrWhiteSpace(persisted)
                && !string.Equals(persisted, token, StringComparison.Ordinal))
            {
                lock (gate)
                {
                    refreshToken = persisted;
                    unstoredRefreshToken = null;
                    persistenceState = persist is null
                        ? PersistenceState.NotConfigured
                        : PersistenceState.Durable;
                    generation++;
                }

                token = persisted;
                continue;
            }

            return grant().GetAwaiter().GetResult();
        }

        throw new InvalidOperationException(
            "The refresh token kept changing before its cross-process lock was acquired.");
    }

    private bool IsRetiredLocked(string token) =>
        retiredTokens.Contains(Fingerprint(token), StringComparer.Ordinal);

    private void RetireLocked(string? token)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            return;
        }

        var fingerprint = Fingerprint(token);
        if (retiredTokens.Contains(fingerprint, StringComparer.Ordinal))
        {
            return;
        }

        retiredTokens.Add(fingerprint);
        while (retiredTokens.Count > RetiredTokenMemory)
        {
            retiredTokens.RemoveAt(0);
        }
    }

    private static string Fingerprint(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    private bool NeedsGrant(Reason reason, string? rejectedToken, DateTimeOffset now)
    {
        switch (reason)
        {
            case Reason.RenewalWindow
                when tokenExpiry is { } expiry && accessToken is not null
                    && (expiry - now).TotalSeconds >= policy.RenewalMargin(tokenLifetime):
                return false;
            case Reason.ServerRefused when rejectedToken is not null && accessToken != rejectedToken:
                return false;
        }

        return policy.MinimumRegrantInterval <= TimeSpan.Zero
            || lastGrantAt is null
            || accessToken is null
            || now - lastGrantAt >= policy.MinimumRegrantInterval;
    }

    private bool AdoptIfCurrent(Grant result, Guid id, DateTimeOffset now, bool epochIsCurrent)
    {
        lock (gate)
        {
            if (!epochIsCurrent && !carriedFlights.Contains(id))
            {
                return false;
            }

            if (appliedFlights.Contains(id))
            {
                return true;
            }

            // A carried flight may no longer own the in-flight slot; it must still be applied.
            if (inFlightId != id && !carriedFlights.Contains(id))
            {
                return false;
            }

            Validate(result);
            // Only clear the slot if this flight still owns it. A carried flight may land
            // while a newer grant is in flight; clearing that newer slot would orphan it.
            if (inFlightId == id)
            {
                inFlightId = null;
                inFlightTask = null;
                inFlightCancellation = null;
            }

            carriedFlights.Remove(id);
            appliedFlights.Add(id);
            if (appliedFlights.Count > AppliedFlightMemory)
            {
                appliedFlights.RemoveAt(0);
            }

            var previous = refreshToken;
            if (result.RefreshToken is { } incoming
                && !string.Equals(incoming, previous, StringComparison.Ordinal)
                && IsRetiredLocked(incoming))
            {
                // A server (or a hostile response) handed back a credential this lifecycle already
                // rotated away. Never persist or use it.
                replayDetected = true;
                throw new TokenReplayException(
                    "The token exchange returned a refresh token that was already rotated.");
            }

            var renewable = result.RefreshToken ?? previous;
            if (renewable is not null
                && (renewable != previous || unstoredRefreshToken == renewable))
            {
                TryPersist(renewable);
            }
            else if (renewable is not null && persist is not null)
            {
                persistenceState = PersistenceState.Durable;
            }

            if (previous is not null
                && !string.Equals(renewable, previous, StringComparison.Ordinal))
            {
                RetireLocked(previous);
                generation++;
            }

            accessToken = result.AccessToken;
            refreshToken = renewable;
            tokenLifetime = result.ExpiresIn;
            tokenExpiry = now.AddSeconds(result.ExpiresIn);
            lastGrantAt = now;

            return true;
        }
    }

    /// <summary>Adopts a grant issued by an authorization-code exchange, outside Refresh.</summary>
    public void Adopt(Grant result, DateTimeOffset now)
    {
        Validate(result);
        lock (gate)
        {
            var previous = refreshToken;
            if (result.RefreshToken is { } incoming
                && !string.Equals(incoming, previous, StringComparison.Ordinal)
                && IsRetiredLocked(incoming))
            {
                replayDetected = true;
                throw new TokenReplayException(
                    "A refresh token that was already rotated was offered for adoption.");
            }

            var renewable = result.RefreshToken ?? previous;
            if (renewable is not null
                && (renewable != previous || unstoredRefreshToken == renewable))
            {
                TryPersist(renewable);
            }
            else if (renewable is not null && persist is not null)
            {
                persistenceState = PersistenceState.Durable;
            }

            if (previous is not null
                && !string.Equals(renewable, previous, StringComparison.Ordinal))
            {
                RetireLocked(previous);
                generation++;
            }

            accessToken = result.AccessToken;
            refreshToken = renewable;
            tokenLifetime = result.ExpiresIn;
            tokenExpiry = now.AddSeconds(result.ExpiresIn);
            lastGrantAt = now;
        }
    }

    public void PrepareForRestore(string incomingRefreshToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(incomingRefreshToken);
        lock (gate)
        {
            CancellationTokenSource? cancelled;
            if (IsRetiredLocked(incomingRefreshToken))
            {
                // A process that restored an old token after another process rotated it must not
                // spend the retired credential. Drop memory and let the provider ask for sign-in.
                replayDetected = true;
                cancelled = ResetLocked(keepRefreshToken: false, keepAccessToken: false);
                refreshToken = null;
            }
            else
            {
                var sameCredential = refreshToken == incomingRefreshToken;
                cancelled = ResetLocked(keepRefreshToken: sameCredential, keepAccessToken: sameCredential);
                refreshToken = incomingRefreshToken;
            }

            // Cancel under the gate; the flight's creator disposes the source when
            // the cancelled flight completes.
            cancelled?.Cancel();
        }
    }

    public void Reset(bool keepRefreshToken = false, bool keepAccessToken = false)
    {
        lock (gate)
        {
            // Cancel under the gate; the flight's creator disposes the source when
            // the cancelled flight completes.
            ResetLocked(keepRefreshToken, keepAccessToken)?.Cancel();
        }
    }

    public void CancelInFlightGrant()
    {
        lock (gate)
        {
            var cancelled = inFlightCancellation;
            inFlightId = null;
            inFlightTask = null;
            inFlightCancellation = null;
            carriedFlights.Clear();
            appliedFlights.Clear();
            // Cancel under the gate; the flight's creator disposes the source when
            // the cancelled flight completes.
            cancelled?.Cancel();
        }
    }

    private CancellationTokenSource? ResetLocked(bool keepRefreshToken, bool keepAccessToken)
    {
        CancellationTokenSource? cancelled = null;
        if (keepRefreshToken && inFlightTask is not null)
        {
            // The identity provider may already have rotated the credential this reset keeps.
            // Carry the flight and leave the in-flight slot populated so a later caller joins
            // it instead of spending a second grant against the token it is about to replace.
            carriedFlights.Add(inFlightId!.Value);
        }
        else
        {
            cancelled = inFlightCancellation;
            inFlightId = null;
            inFlightTask = null;
            inFlightCancellation = null;
            carriedFlights.Clear();
            appliedFlights.Clear();
        }

        lastGrantAt = null;
        if (!keepAccessToken)
        {
            accessToken = null;
            tokenExpiry = null;
            tokenLifetime = 0;
        }

        if (!keepRefreshToken)
        {
            refreshToken = null;
            unstoredRefreshToken = null;
            persistenceState = PersistenceState.NotConfigured;
            // A deliberate reset starts a new rotation chain; a replay check still reports the
            // generation that was observed before it.
            retiredTokens.Clear();
        }

        return cancelled;
    }

    private void TryPersist(string token)
    {
        if (persist is null)
        {
            persistenceState = PersistenceState.NotConfigured;
            return;
        }

        try
        {
            persist(token);
            unstoredRefreshToken = null;
            persistenceState = PersistenceState.Durable;
        }
        catch (Exception exception)
        {
            // The provider has already rotated the credential. Keep the usable grant in memory,
            // but expose that a restart will not survive this process.
            unstoredRefreshToken = token;
            persistenceState = PersistenceState.Unstored;
            try
            {
                report?.Invoke(exception);
            }
            catch (Exception)
            {
            }
        }
    }

    private static void Validate(Grant result)
    {
        if (string.IsNullOrWhiteSpace(result.AccessToken)
            || !TokenLifetimePolicy.IsValid(result.ExpiresIn)
            || result.RefreshToken is not null && string.IsNullOrWhiteSpace(result.RefreshToken))
        {
            throw new InvalidOperationException("The token exchange returned an invalid grant.");
        }
    }

    /// <summary>
    /// A named, cross-process lock for one refresh token. The grant runs on the acquiring thread
    /// (the lifecycle invokes it synchronously inside its flight), so the mutex is released by the
    /// same thread that owns it. A timeout refuses the rotation rather than racing another process.
    /// </summary>
    private sealed class TokenRefreshMutex : IDisposable
    {
        private readonly Mutex? mutex;
        private readonly bool owned;

        private TokenRefreshMutex(Mutex? mutex, bool owned)
        {
            this.mutex = mutex;
            this.owned = owned;
        }

        public static TokenRefreshMutex Acquire(
            string? token, TimeSpan timeout, CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(token))
            {
                return new TokenRefreshMutex(null, false);
            }

            var name = "Local\\Hisingen.TokenRefresh." + Fingerprint(token)[..32];
            Mutex mutex;
            try
            {
                mutex = new Mutex(initiallyOwned: false, name);
            }
            catch (Exception exception) when (exception is UnauthorizedAccessException
                or IOException or WaitHandleCannotBeOpenedException)
            {
                // A platform that refuses named mutexes still gets the in-process single flight.
                return new TokenRefreshMutex(null, false);
            }

            var deadline = DateTimeOffset.UtcNow + timeout;
            while (true)
            {
                try
                {
                    if (mutex.WaitOne(TimeSpan.FromMilliseconds(100)))
                    {
                        return new TokenRefreshMutex(mutex, true);
                    }
                }
                catch (AbandonedMutexException)
                {
                    // The previous owner died mid-rotation; the persisted token is the authority.
                    return new TokenRefreshMutex(mutex, true);
                }

                if (cancellationToken.IsCancellationRequested)
                {
                    mutex.Dispose();
                    cancellationToken.ThrowIfCancellationRequested();
                }

                if (DateTimeOffset.UtcNow >= deadline)
                {
                    mutex.Dispose();
                    throw new TimeoutException(
                        "Another process held the refresh-token lock for too long.");
                }
            }
        }

        public void Dispose()
        {
            if (mutex is null)
            {
                return;
            }

            if (owned)
            {
                try
                {
                    mutex.ReleaseMutex();
                }
                catch (ApplicationException)
                {
                    // The lease is already effectively released; disposal still frees the handle.
                }
            }

            mutex.Dispose();
        }
    }
}
