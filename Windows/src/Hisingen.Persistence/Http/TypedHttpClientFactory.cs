using System.Net;
using Microsoft.Extensions.DependencyInjection;

namespace Hisingen.Persistence.Http;

/// <summary>Names for the shared HTTP clients. Mirrors the named-client registration a future
/// Microsoft.Extensions.Http setup would use, so callers only change the factory type.</summary>
public static class ClientNames
{
    public const string Api = "api";
    public const string Volvo = "volvo";
    public const string Polestar = "polestar";
    public const string Grpc = "grpc";
    public const string Image = "image";
    public const string Price = "price";
    public const string Spot = "spot";
    public const string Weather = "weather";
    public const string Geocode = "geocode";
    public const string HomeAssistant = "homeassistant";
}

/// <summary>The one HTTP policy: handler settings, per-client timeouts and buffers, and the
/// largest Retry-After delay a named client will wait before one read retry.</summary>
public sealed record ClientConfiguration(
    string Name,
    TimeSpan Timeout,
    int MaxResponseContentBufferSize,
    bool AllowAutoRedirect,
    bool UseProxy,
    TimeSpan ConnectTimeout,
    Version Version,
    HttpVersionPolicy VersionPolicy,
    TimeSpan MaxRetryDelay);

/// <summary>
/// Builds and caches typed clients from one policy. Clients belong to the factory; consumers use
/// them but never dispose them. A future move to Microsoft.Extensions.Http replaces this class
/// with IHttpClientFactory and keeps the client names and configurations.
/// </summary>
public sealed class TypedHttpClientFactory
{
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(10);
    private static readonly Version DefaultVersion = HttpVersion.Version11;
    private static readonly HttpVersionPolicy DefaultVersionPolicy = HttpVersionPolicy.RequestVersionOrLower;

    private static readonly Dictionary<string, ClientConfiguration> Configurations = BuildConfigurations();

    private readonly IHttpClientFactory factory;
    private readonly Dictionary<string, HttpClient> clients = new(StringComparer.Ordinal);
    private readonly object gate = new();

    /// <summary>Process-wide factory used by the app and by transports with no injected client.</summary>
    public static TypedHttpClientFactory Default { get; } = new();

    public TypedHttpClientFactory() => factory = BuildFactory(null);

    public TypedHttpClientFactory(HttpMessageHandler primaryHandler)
    {
        ArgumentNullException.ThrowIfNull(primaryHandler);
        factory = BuildFactory(primaryHandler);
    }

    private static IHttpClientFactory BuildFactory(HttpMessageHandler? primaryHandler)
    {
        var services = new ServiceCollection();
        foreach (var configuration in Configurations.Values)
        {
            services.AddHttpClient(configuration.Name, client =>
                {
                    client.Timeout = configuration.Timeout;
                    client.MaxResponseContentBufferSize = configuration.MaxResponseContentBufferSize;
                    client.DefaultRequestVersion = configuration.Version;
                    client.DefaultVersionPolicy = configuration.VersionPolicy;
                })
                .RemoveAllLoggers()
                .SetHandlerLifetime(System.Threading.Timeout.InfiniteTimeSpan)
                .ConfigurePrimaryHttpMessageHandler(() => new RetryAfterDelegatingHandler(
                    primaryHandler ?? new SocketsHttpHandler
                    {
                        AllowAutoRedirect = configuration.AllowAutoRedirect,
                        UseProxy = configuration.UseProxy,
                        ConnectTimeout = configuration.ConnectTimeout,
                        PooledConnectionLifetime = TimeSpan.FromMinutes(2)
                    }, configuration.MaxRetryDelay));
        }

        return services.BuildServiceProvider().GetRequiredService<IHttpClientFactory>();
    }

    /// <summary>Read-only view of the policy, for tests and diagnostics.</summary>
    public static IReadOnlyDictionary<string, ClientConfiguration> Policy => Configurations;

    public static bool TryGetConfiguration(string name, out ClientConfiguration configuration) =>
        Configurations.TryGetValue(name, out configuration!);

    /// <summary>Returns the cached client for a name. The returned client must not be disposed by
    /// the caller; the factory owns its lifetime.</summary>
    public HttpClient CreateClient(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        lock (gate)
        {
            if (clients.TryGetValue(name, out var existing))
            {
                return existing;
            }

            if (!Configurations.ContainsKey(name))
            {
                throw new ArgumentException($"Unknown HTTP client name '{name}'.", nameof(name));
            }

            var client = factory.CreateClient(name);
            clients[name] = client;
            return client;
        }
    }

    /// <summary>A delegate for transports that accept a factory rather than an HttpClient.</summary>
    public Func<string, HttpClient> AsFactory() => CreateClient;

    private static Dictionary<string, ClientConfiguration> BuildConfigurations()
    {
        Dictionary<string, ClientConfiguration> configurations = new(StringComparer.Ordinal);
        void Add(string name, TimeSpan timeout, int buffer, TimeSpan retry = default) =>
            configurations.Add(name, new ClientConfiguration(
                name, timeout, buffer, AllowAutoRedirect: false, UseProxy: true, ConnectTimeout,
                DefaultVersion, DefaultVersionPolicy, retry));

        Add(ClientNames.Api, TimeSpan.FromSeconds(30), 1_000_000, TimeSpan.FromSeconds(10));
        Add(ClientNames.Volvo, TimeSpan.FromSeconds(20), 1_000_000, TimeSpan.FromSeconds(5));
        Add(ClientNames.Polestar, TimeSpan.FromSeconds(30), 1_000_000, TimeSpan.FromSeconds(10));
        Add(ClientNames.Grpc, System.Threading.Timeout.InfiniteTimeSpan, 2_097_152);
        Add(ClientNames.Image, TimeSpan.FromSeconds(20), 1_000_000, TimeSpan.FromSeconds(5));
        Add(ClientNames.Price, TimeSpan.FromSeconds(12), 1_000_000);
        Add(ClientNames.Spot, TimeSpan.FromSeconds(5), 256_000);
        Add(ClientNames.Weather, TimeSpan.FromSeconds(4), 64_000);
        Add(ClientNames.Geocode, TimeSpan.FromSeconds(6), 256_000);
        Add(ClientNames.HomeAssistant, TimeSpan.FromSeconds(10), 1_048_576);
        configurations[ClientNames.Grpc] = configurations[ClientNames.Grpc] with
        {
            Version = HttpVersion.Version20,
            VersionPolicy = HttpVersionPolicy.RequestVersionExact
        };
        return configurations;
    }
}
