using System.Net.Http;
using Hisingen.Persistence.Diagnostics;
using Hisingen.Persistence.Http;

namespace Hisingen.App;

public sealed partial class App
{
    private readonly ApiRequestLog apiLog = new();
    private TypedHttpClientFactory? apiHttpFactory;

    /// <summary>
    /// Installs the process-wide redacted request log and one HTTP handler chain that records
    /// method, path, status and duration only. The log is exposed read-only to Settings; no query,
    /// header, body, token, VIN, coordinate or address is ever copied into it.
    /// </summary>
    private void ConfigureApiLogging()
    {
        ApiRequestLog.Current = apiLog;
        apiHttpFactory = new TypedHttpClientFactory(new ApiRequestLogHandler(apiLog)
        {
            InnerHandler = new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                UseProxy = true,
                ConnectTimeout = TimeSpan.FromSeconds(10),
                PooledConnectionLifetime = TimeSpan.FromMinutes(2)
            }
        });
    }

    private Func<string, HttpClient> ApiHttpClients =>
        (apiHttpFactory ?? TypedHttpClientFactory.Default).AsFactory();
}
