using Hisingen.Persistence.Preferences;
using Hisingen.Persistence.Providers;
using Hisingen.Persistence.Refresh;
using Hisingen.Persistence.Security;

namespace Hisingen.Persistence.Auth;

public sealed class VehicleAccountConnection(
    PreferencesStore preferences,
    IProtectedCredentialStore credentials,
    VolvoProvider? volvo,
    InteractiveSignInHost? polestar)
{
    private static readonly PreferenceDescriptor<VehicleAccount?> SavedAccount =
        new("active_vehicle_account", null, value =>
            value is { AccountId.Length: > 0 }
            && value.Provider is ProviderRegistry.VolvoProviderName or ProviderRegistry.PolestarProviderName
                ? value : null);

    private PendingAuthorization? pending;
    private bool completing;

    public VehicleAccount? Account => preferences.Get(SavedAccount);

    public bool HasAccount => Account is not null;

    public bool CanRestore(VehicleAccount account) =>
        !preferences.Get(SignInCoordinator.ExplicitSignOut, account.Scope)
        && credentials.Read(new CredentialScope(account.Provider, account.AccountId, CredentialGrant.Read)) is not null;

    public AuthorizationLaunch Begin(string provider, string accountId)
    {
        var identity = new CredentialScope(provider, accountId, CredentialGrant.Read);
        var account = new VehicleAccount(identity.Provider, identity.AccountId);
        if (Account is { } existing && existing != account)
        {
            throw new InvalidOperationException("Disconnect the current vehicle account first.");
        }

        Cancel();
        var launch = provider switch
        {
            ProviderRegistry.VolvoProviderName when volvo is not null =>
                ForVolvo(volvo.BeginSignIn(accountId, VolvoHttpTransport.DefaultRedirectUri)),
            ProviderRegistry.PolestarProviderName when polestar is not null =>
                ForPolestar(polestar.Begin(accountId)),
            _ => throw new InvalidOperationException("Vehicle sign-in is unavailable.")
        };

        pending = new PendingAuthorization(account, launch);
        return launch;
    }

    public async Task<AuthorizationCompletion> CompleteAsync(Uri callback)
    {
        if (pending is not { } attempt || completing)
        {
            return default;
        }

        if (DateTimeOffset.UtcNow >= attempt.Launch.ExpiresAt)
        {
            Cancel();
            return new AuthorizationCompletion(Expired: true);
        }

        var normalized = attempt.Account.Provider == ProviderRegistry.VolvoProviderName
            ? ProtocolActivationParser.NormalizeVolvoCallback(
                callback, new Uri(VolvoHttpTransport.DefaultRedirectUri), volvo?.CallbackIssuer)
            : ProtocolActivationParser.NormalizeOidcCallback(
                callback, new Uri(PolestarFlows.WebRedirectUri), PolestarEndpoints.Issuer);
        if (normalized is null)
        {
            return default;
        }

        callback = normalized;
        var fields = ProtocolActivationParser.Parse(callback);
        if (!fields.IsWellFormed || !string.Equals(fields.State, attempt.Launch.State, StringComparison.Ordinal))
        {
            return default;
        }

        completing = true;
        try
        {
            if (attempt.Account.Provider == ProviderRegistry.VolvoProviderName)
            {
                await volvo!.CompleteSignIn(callback, attempt.Launch.Verifier, attempt.Token);
            }
            else if (!(await polestar!.CompleteAsync(callback, attempt.Token)).Accepted)
            {
                return default;
            }

            if (!ReferenceEquals(pending, attempt))
            {
                return default;
            }

            preferences.Set(SignInCoordinator.ExplicitSignOut, false, attempt.Account.Scope);
            preferences.Set(SavedAccount, attempt.Account);
            pending = null;
            attempt.Dispose();
            return new AuthorizationCompletion(Account: attempt.Account);
        }
        catch (VolvoSignInRetryException retry) when (ReferenceEquals(pending, attempt))
        {
            var launch = ForVolvo(retry.NextRequest);
            attempt.Launch = launch;
            return new AuthorizationCompletion(Retry: launch);
        }
        catch (OperationCanceledException) when (attempt.Token.IsCancellationRequested)
        {
            return default;
        }
        finally
        {
            completing = false;
        }
    }

    public void Cancel()
    {
        if (pending is not { } attempt)
        {
            return;
        }

        pending = null;
        attempt.Cancel();
        if (attempt.Account.Provider == ProviderRegistry.PolestarProviderName)
        {
            polestar?.Cancel();
        }
        else
        {
            volvo?.CancelSignIn(attempt.Launch.State);
        }

        attempt.Dispose();
    }

    public void MarkDisconnected(VehicleAccount account)
    {
        preferences.Set(SignInCoordinator.ExplicitSignOut, true, account.Scope);
        preferences.Set(SavedAccount, null);
    }

    private static AuthorizationLaunch ForVolvo(VolvoSignInRequest request) =>
        new(request.AuthorizationUrl, request.State, DateTimeOffset.UtcNow.AddMinutes(10), request.Verifier);

    private AuthorizationLaunch ForPolestar(PolestarSignInRequest request) =>
        new(request.Url, request.Request.State, polestar!.ExpiresAt!.Value);

    private sealed class PendingAuthorization : IDisposable
    {
        private readonly CancellationTokenSource cancellation = new();

        public PendingAuthorization(VehicleAccount account, AuthorizationLaunch launch)
        {
            Account = account;
            Launch = launch;
            Token = cancellation.Token;
        }

        public VehicleAccount Account { get; }

        public AuthorizationLaunch Launch { get; set; }

        public CancellationToken Token { get; }

        public void Cancel() => cancellation.Cancel();

        public void Dispose() => cancellation.Dispose();
    }
}

public sealed record VehicleAccount(string Provider, string AccountId)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public PreferenceScope Scope
    {
        get
        {
            var identity = new CredentialScope(Provider, AccountId, CredentialGrant.Read);
            return PreferenceScope.Account(identity.Provider, identity.AccountId);
        }
    }

    public override string ToString() => "VehicleAccount";
}

public sealed class AuthorizationLaunch(Uri url, string state, DateTimeOffset expiresAt, string? verifier = null)
{
    public Uri Url { get; } = url;

    public string State { get; } = state;

    public DateTimeOffset ExpiresAt { get; } = expiresAt;

    public string? Verifier { get; } = verifier;
}

public readonly record struct AuthorizationCompletion(
    VehicleAccount? Account = null, AuthorizationLaunch? Retry = null, bool Expired = false);
