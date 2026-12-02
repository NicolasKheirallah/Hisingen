namespace Hisingen.Persistence.Security;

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
    private readonly object gate = new();
    private readonly Policy policy;
    private readonly Action<string>? persist;
    private readonly Func<Exception, bool>? isDeadGrant;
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
        Func<Exception, bool>? isDeadGrant = null)
    {
        this.policy = policy ?? throw new ArgumentNullException(nameof(policy));
        this.persist = persist;
        this.isDeadGrant = isDeadGrant;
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
        Func<Exception, bool> isDeadGrant)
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
            });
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

    public async Task<Outcome> Refresh(
        Reason reason,
        DateTimeOffset now,
        Func<bool> epochIsCurrent,
        Func<Task<Grant>> grant,
        string? rejectedToken = null)
    {
        ArgumentNullException.ThrowIfNull(epochIsCurrent);
        ArgumentNullException.ThrowIfNull(grant);

        Task<Grant> flight;
        Guid id;
        lock (gate)
        {
            if (!NeedsGrant(reason, rejectedToken, now))
            {
                return Outcome.NotNeeded;
            }

            if (inFlightTask is { } existing)
            {
                flight = existing;
                id = inFlightId!.Value;
            }
            else
            {
                id = Guid.NewGuid();
                var cancellation = new CancellationTokenSource();
                flight = Task.Run(grant, cancellation.Token);
                inFlightId = id;
                inFlightTask = flight;
                inFlightCancellation = cancellation;
            }
        }

        try
        {
            var result = await flight.ConfigureAwait(false);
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
            lock (gate)
            {
                if (inFlightId == id && !carriedFlights.Contains(id))
                {
                    inFlightId = null;
                    inFlightTask = null;
                    inFlightCancellation = null;
                }
            }
        }
    }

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
        CancellationTokenSource? cancelled;
        lock (gate)
        {
            var sameCredential = refreshToken == incomingRefreshToken;
            cancelled = ResetLocked(keepRefreshToken: sameCredential, keepAccessToken: sameCredential);
            refreshToken = incomingRefreshToken;
        }

        cancelled?.Cancel();
    }

    public void Reset(bool keepRefreshToken = false, bool keepAccessToken = false)
    {
        CancellationTokenSource? cancelled;
        lock (gate)
        {
            cancelled = ResetLocked(keepRefreshToken, keepAccessToken);
        }

        cancelled?.Cancel();
    }

    public void CancelInFlightGrant()
    {
        CancellationTokenSource? cancelled;
        lock (gate)
        {
            cancelled = inFlightCancellation;
            inFlightId = null;
            inFlightTask = null;
            inFlightCancellation = null;
            carriedFlights.Clear();
            appliedFlights.Clear();
        }

        cancelled?.Cancel();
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
        catch
        {
            // The provider has already rotated the credential. Keep the usable grant in memory,
            // but expose that a restart will not survive this process.
            unstoredRefreshToken = token;
            persistenceState = PersistenceState.Unstored;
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
}
