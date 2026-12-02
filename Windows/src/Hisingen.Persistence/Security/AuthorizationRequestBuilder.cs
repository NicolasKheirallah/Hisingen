namespace Hisingen.Persistence.Security;

/// <summary>Everything the outbound sign-in needs to assemble one authorization URL.</summary>
/// <param name="Provider">The provider binding, carried alongside the request for the sign-in coordinator.</param>
/// <param name="ClientId">The registered OAuth client for this flow.</param>
/// <param name="AuthorizationEndpoint">The provider's HTTPS authorization endpoint.</param>
/// <param name="RedirectUri">The exact redirect registered for the pending flow.</param>
/// <param name="Request">The one-time request issued by <see cref="OAuthCallbackAuthority"/>.</param>
/// <param name="Audience">Optional OIDC audience.</param>
/// <param name="ExtraParameters">Optional additional query parameters, never PKCE or OAuth core fields.</param>
public readonly record struct AuthorizationRequestInput(
    string Provider,
    string ClientId,
    string AuthorizationEndpoint,
    string RedirectUri,
    OAuthCallbackAuthority.AuthorizationRequest Request,
    string? Audience = null,
    IReadOnlyDictionary<string, string>? ExtraParameters = null);

/// <summary>Builds the outbound PKCE authorization URL from a registered one-time request.</summary>
public static class AuthorizationUrlBuilder
{
    // A second value for any of these would either override the pending flow's binding or
    // leak the verifier, so neither the endpoint nor the caller may supply one.
    private static readonly HashSet<string> ReservedParameters =
        new(["client_id", "redirect_uri", "response_type", "scope", "state",
             "code_challenge", "code_challenge_method", "code_verifier", "audience"],
            StringComparer.OrdinalIgnoreCase);

    public static Uri Build(AuthorizationRequestInput input)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(input.Provider, nameof(input.Provider));
        ArgumentException.ThrowIfNullOrWhiteSpace(input.ClientId, nameof(input.ClientId));
        ArgumentException.ThrowIfNullOrWhiteSpace(input.AuthorizationEndpoint, nameof(input.AuthorizationEndpoint));
        ArgumentException.ThrowIfNullOrWhiteSpace(input.RedirectUri, nameof(input.RedirectUri));
        ArgumentException.ThrowIfNullOrWhiteSpace(input.Request.Provider, nameof(input.Request.Provider));
        ArgumentException.ThrowIfNullOrWhiteSpace(input.Request.State, nameof(input.Request.State));
        ArgumentException.ThrowIfNullOrWhiteSpace(input.Request.CodeChallenge, nameof(input.Request.CodeChallenge));
        if (!string.Equals(input.Request.CodeChallengeMethod, "S256", StringComparison.Ordinal))
        {
            throw new ArgumentException("Only S256 PKCE is supported.", nameof(input));
        }

        if (!Uri.TryCreate(input.AuthorizationEndpoint, UriKind.Absolute, out var endpoint))
        {
            throw new ArgumentException("The authorization endpoint must be an absolute URI.", nameof(input));
        }

        if (!string.Equals(endpoint.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("The authorization endpoint must use HTTPS.", nameof(input));
        }

        if (!string.Equals(input.RedirectUri, input.Request.RedirectUri, StringComparison.Ordinal))
        {
            throw new ArgumentException("The redirect does not match the pending authorization request.", nameof(input));
        }

        var existingQuery = endpoint.Query.TrimStart('?');
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var segment in existingQuery.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var name = Uri.UnescapeDataString(segment.Split('=', 2)[0]);
            if (ReservedParameters.Contains(name))
            {
                throw new ArgumentException("The authorization endpoint already carries a reserved query parameter.",
                    nameof(input));
            }

            if (!seen.Add(name))
            {
                throw new ArgumentException($"The authorization endpoint repeats the '{name}' parameter.", nameof(input));
            }
        }

        var parameters = new List<(string Name, string Value)>
        {
            ("client_id", input.ClientId),
            ("redirect_uri", input.RedirectUri),
            ("response_type", "code"),
            ("response_mode", "query"),
            ("scope", input.Request.Scopes is { Count: > 0 } scopes ? string.Join(" ", scopes) : string.Empty),
            ("state", input.Request.State),
            ("code_challenge", input.Request.CodeChallenge),
            ("code_challenge_method", input.Request.CodeChallengeMethod)
        };

        if (!string.IsNullOrWhiteSpace(input.Audience))
        {
            parameters.Add(("audience", input.Audience));
        }

        if (input.ExtraParameters is not null)
        {
            foreach (var extra in input.ExtraParameters)
            {
                if (string.IsNullOrWhiteSpace(extra.Key))
                {
                    throw new ArgumentException("An extra parameter has no name.", nameof(input));
                }

                if (ReservedParameters.Contains(extra.Key))
                {
                    throw new ArgumentException($"An extra parameter may not override '{extra.Key}'.", nameof(input));
                }

                if (!seen.Add(extra.Key))
                {
                    throw new ArgumentException($"The authorization request repeats the '{extra.Key}' parameter.",
                        nameof(input));
                }

                parameters.Add((extra.Key, extra.Value ?? string.Empty));
            }
        }

        var query = string.Join("&", parameters.Select(parameter =>
            $"{Uri.EscapeDataString(parameter.Name)}={Uri.EscapeDataString(parameter.Value)}"));
        var prefix = endpoint.GetLeftPart(UriPartial.Path) + endpoint.Query;
        return new Uri($"{prefix}{(existingQuery.Length > 0 ? "&" : "?")}{query}{endpoint.Fragment}",
            UriKind.Absolute);
    }
}

/// <summary>The Volvo scope tiers, ordered widest to narrowest for the sign-in cascade.</summary>
public enum VolvoScopeTier
{
    Full,
    Standard,
    Core
}

/// <summary>Volvo's source scope tokens and the tier list each sign-in asks for.</summary>
public static class VolvoScopes
{
    // VolvoAPI.coreReadScopes: the floor every published application is granted.
    public static IReadOnlyList<string> CoreReadScopes { get; } =
    [
        "openid",
        "conve:battery_charge_level", "conve:brake_status", "conve:diagnostics_engine_status",
        "conve:diagnostics_workshop", "conve:doors_status", "conve:engine_status",
        "conve:fuel_status", "conve:lock_status", "conve:odometer_status",
        "conve:trip_statistics", "conve:tyre_status", "conve:vehicle_relation",
        "conve:warnings", "conve:windows_status", "energy:capability:read", "energy:state:read"
    ];

    // VolvoAPI.commandReadScopes.
    public static IReadOnlyList<string> CommandReadScopes { get; } =
    [
        "conve:commands", "conve:command_accessibility", "conve:climatization_start_stop"
    ];

    public static IReadOnlyList<string> ReadScopes { get; } = [.. CoreReadScopes, .. CommandReadScopes];

    // VolvoAPI.restrictedScopes: per-application approval is required before these are asked for.
    public static IReadOnlyList<string> RestrictedScopes { get; } =
    [
        "conve:lock", "conve:unlock", "conve:engine_start_stop", "conve:honk_flash", "location:read"
    ];

    // VolvoScopeCatalog.domainScopes: which ask unlocks which part of the vehicle.
    public static IReadOnlyDictionary<string, IReadOnlyList<string>> DomainScopes { get; } =
        new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
        {
            ["telemetry"] =
            [
                "openid", "conve:vehicle_relation", "conve:doors_status",
                "conve:windows_status", "conve:tyre_status", "conve:diagnostics_workshop",
                "conve:diagnostics_engine_status", "conve:fuel_status", "conve:engine_status",
                "conve:brake_status", "conve:warnings", "conve:odometer_status",
                "conve:trip_statistics"
            ],
            ["energy"] = ["energy:capability:read", "energy:state:read", "conve:battery_charge_level"],
            ["availability"] = ["conve:command_accessibility"],
            ["commands"] = ["conve:commands"],
            ["climate"] = ["conve:climatization_start_stop"],
            ["locks"] = ["conve:lock", "conve:unlock"],
            ["engine"] = ["conve:engine_start_stop"],
            ["honkFlash"] = ["conve:honk_flash"],
            ["location"] = ["location:read"]
        };

    public static IReadOnlyList<string> ForTier(
        VolvoScopeTier tier, bool restrictedWanted = false, bool dropsLocation = false)
    {
        if (!Enum.IsDefined(tier))
        {
            throw new ArgumentOutOfRangeException(nameof(tier), tier, "Unknown Volvo scope tier.");
        }

        return tier switch
        {
            VolvoScopeTier.Full => [.. ReadScopes, .. RestrictedList(restrictedWanted, dropsLocation)],
            VolvoScopeTier.Standard => ReadScopes,
            _ => CoreReadScopes
        };
    }

    /// <summary>An absent grant falls back to the core floor, which no application approval gates.</summary>
    public static IReadOnlyList<string> Resolve(
        VolvoScopeTier? grantedTier, bool restrictedWanted = false, bool dropsLocation = false) =>
        grantedTier is { } tier ? ForTier(tier, restrictedWanted, dropsLocation) : CoreReadScopes;

    private static IReadOnlyList<string> RestrictedList(bool wanted, bool dropsLocation)
    {
        if (!wanted)
        {
            return [];
        }

        if (dropsLocation)
        {
            return [.. RestrictedScopes.Where(scope =>
                !string.Equals(scope, "location:read", StringComparison.Ordinal))];
        }

        return RestrictedScopes;
    }
}

/// <summary>One Polestar OAuth client and the grant its token is minted for.</summary>
public readonly record struct PolestarFlow(string ClientId, string RedirectUri, string Scope, CredentialGrant Grant);

/// <summary>The two Polestar clients: reads use the web client, commands the allowlisted client.</summary>
public static class PolestarFlows
{
    public const string WebClientId = "l3oopkc_10";
    public const string WebRedirectUri = "https://www.polestar.com/sign-in-callback";
    public const string WebScope = "openid profile email customer:attributes customer:attributes:write";
    public const string CommandClientId = "lp8dyrd_10";
    public const string CommandRedirectUri = "polestar-explore://explore.polestar.com";

    // Both flows ask for the same scope; the command split is a client-id allowlist, not a scope.
    public const string CommandScope = WebScope;

    public static PolestarFlow Read => new(WebClientId, WebRedirectUri, WebScope, CredentialGrant.Read);

    public static PolestarFlow Command => new(CommandClientId, CommandRedirectUri, CommandScope, CredentialGrant.Write);

    public static PolestarFlow Select(CredentialGrant grant) => grant switch
    {
        CredentialGrant.Read => Read,
        CredentialGrant.Write => Command,
        _ => throw new ArgumentOutOfRangeException(nameof(grant), grant,
            "Only read and write grants have a Polestar authorization flow.")
    };
}

/// <summary>
/// The Volvo sign-in a window starts: which authorize host the client belongs to and the scope a
/// read sign-in asks for. Mirrors VolvoIdentityProvider on macOS, which picks the host from the
/// client-id prefix and sends the readScopes set.
/// </summary>
public static class VolvoAuthorization
{
    private const string VolvoIdAuthorizeUrl =
        "https://auth.volvocars.com/realms/volvocars/protocol/openid-connect/auth";
    private const string LegacyAuthorizeUrl = "https://volvoid.eu.volvocars.com/as/authorization.oauth2";
    private const string VolvoIdClientPrefix = "vid-";

    /// <summary>The Volvo ID tier a read-only sign-in asks for: telemetry, energy and remote-climate reads, no lock or engine scopes.</summary>
    public static IReadOnlyList<string> SignInScopes { get; } = VolvoScopes.ForTier(VolvoScopeTier.Standard);

    /// <summary>The authorize endpoint for a client. A missing client id falls back to the legacy host, the same as macOS.</summary>
    public static Uri AuthorizationEndpointFor(string? clientId)
    {
        var trimmed = clientId?.Trim() ?? string.Empty;
        return new Uri(trimmed.StartsWith(VolvoIdClientPrefix, StringComparison.Ordinal)
            ? VolvoIdAuthorizeUrl
            : LegacyAuthorizeUrl, UriKind.Absolute);
    }
}
