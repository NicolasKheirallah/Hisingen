using System.Net;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.AppLifecycle;
using Hisingen.App.Platform;
using Hisingen.App.Views;
using Hisingen.App.Views.History;
using Hisingen.App.Views.Settings;
using Hisingen.Domain;
using Hisingen.Persistence.Auth;
using Hisingen.Persistence.Automation;
using Hisingen.Persistence.CLI;
using Hisingen.Persistence.Commands;
using Hisingen.Persistence.Diagnostics;
using Hisingen.Persistence.Energy;
using Hisingen.Persistence.History;
using Hisingen.Persistence.Http;
using Hisingen.Persistence.Lifecycle;
using Hisingen.Persistence.Notifications;
using Hisingen.Persistence.Preferences;
using Hisingen.Persistence.Providers;
using Hisingen.Persistence.Refresh;
using Hisingen.Persistence.Security;
using Hisingen.Persistence.Storage;
using Hisingen.Domain.Trips;
using Hisingen.Persistence.Trips;
using System.Globalization;
using System.Net.Http;
using System.Net.NetworkInformation;
using Windows.Graphics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Windows.ApplicationModel.Resources;
using WinRT.Interop;

namespace Hisingen.App;

public sealed partial class App
{
    /// <summary>
    /// Fetches the selected car's studio render once per run and keeps it on disk. It runs beside
    /// the refresh, so a slow or missing picture never delays a reading.
    /// </summary>
    private void RequestCarImage(SessionRefreshResult result)
    {
        RequestCarGallery(result);
        if (result.Scope is not { } scope
            || carImages is not { IsConfigured: true } client
            || carImageCache is not { } cache
            || providers?.Fleet.Selected is not { Build: { } build } selected
            || selected.Scope != scope
            || scope.Provider != ProviderRegistry.PolestarProviderName
            || !EnabledFeaturesOf().Contains(AppFeatures.Id(AppFeature.VehicleImage))
            || cache.Find(scope.Vin, RenderAngle()) is not null)
        {
            return;
        }

        var angle = RenderAngle();

        lock (carImageRequests)
        {
            if (!carImageRequests.Add($"{scope.Vin}/{angle}"))
            {
                return;
            }
        }

        _ = Task.Run(async () =>
        {
            try
            {
                var image = await client.FetchAsync(build, angle).ConfigureAwait(false);
                if (image is null)
                {
                    return;
                }

                cache.Save(scope.Vin, image, angle);
                Enqueue(() =>
                {
                    if (lastSnapshot is { } previous && previous.Result.Scope == scope)
                    {
                        var updated = previous with
                        {
                            Now = previous.Now with { VehicleImage = CarImageOf(scope) },
                            VehicleImage = CarImageOf(scope),
                            CarDetails = CarDetailsOf(
                                scope, previous.Result.Reading?.Snapshot,
                                SourceOf(scope.Provider))
                        };
                        Present(updated);
                    }
                });
            }
            catch (Exception exception)
            {
                StartupLog.Write("car-image", exception);
            }
        });
    }

    /// <summary>
    /// Points the gallery at the selected car and downloads, once per run, every render the service
    /// lists for it. The log records which angles came back, never an address or the VIN.
    /// </summary>
    private void RequestCarGallery(SessionRefreshResult result)
    {
        // Screenshot privacy redacts identity and precise location, not the vehicle's own
        // appearance. The hero keeps drawing the render while redaction is on.
        var allowed = EnabledFeaturesOf().Contains(AppFeatures.Id(AppFeature.VehicleImage));
        if (result.Scope is not { } scope || carImageCache is not { } cache || !allowed)
        {
            Views.Controls.CarGallery.Source = null;
            Enqueue(Views.Controls.CarGallery.Invalidate);
            return;
        }

        Views.Controls.CarGallery.Source = () => cache.List(scope.Vin)
            .Select(entry => new Views.Controls.CarRender(entry.Code, new Uri(entry.Path)))
            .ToArray();
        Views.Controls.CarGallery.Selected = RenderAngle;
        Views.Controls.CarGallery.Choose = code => Enqueue(() =>
        {
            preferences?.Set(PreferenceKeys.CarRenderAngle, code);
            PresentSettingsChange();
            Views.Controls.CarGallery.Invalidate();
        });

        if (carImages is not { IsConfigured: true } client
            || providers?.Fleet.Selected is not { Build: { } build } selected
            || selected.Scope != scope
            || scope.Provider != ProviderRegistry.PolestarProviderName)
        {
            return;
        }

        lock (carImageRequests)
        {
            if (!carImageRequests.Add($"{scope.Vin}/gallery"))
            {
                return;
            }
        }

        _ = Task.Run(async () =>
        {
            try
            {
                var listed = await client.FetchAllAsync(
                    build,
                    code => cache.Find(scope.Vin, code) is not null,
                    (code, image) =>
                    {
                        cache.Save(scope.Vin, image, code);
                        Enqueue(Views.Controls.CarGallery.Invalidate);
                    }).ConfigureAwait(false);
                fileLog?.Info("car-gallery",
                    "listed transparent " + Angles(listed, opaque: false)
                    + "; opaque " + Angles(listed, opaque: true));
            }
            catch (HttpRequestException exception)
                when (exception.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                // The bundled public key can be rotated by the image service. Cached renders
                // remain usable, so this is one information line, not a warning every launch.
                fileLog?.Info("car-gallery",
                    "The image service rejected the configured image API key; cached renders remain available.");
            }
            catch (Exception exception)
            {
                StartupLog.Write("car-gallery", exception);
            }
        });
    }

    private static string Angles(IReadOnlyList<int> codes, bool opaque) => string.Join(
        ",", codes.Where(code => CarRenderCode.IsOpaque(code) == opaque).Select(CarRenderCode.Angle));

    /// <summary>The environment's key wins, then the build's, then the public stock key the
    /// macOS build ships so renders and the gallery work without local configuration.</summary>
    private static string? BuiltinImageKey() =>
        Environment.GetEnvironmentVariable(PolestarImageClient.ApiKeyVariable) is { Length: > 0 } configured
            ? configured
            : typeof(App).Assembly
                .GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), false)
                .OfType<System.Reflection.AssemblyMetadataAttribute>()
                .FirstOrDefault(attribute => attribute.Key == "PolestarImageApiKey")?.Value
                is { Length: > 0 } embedded ? embedded : StockImageKey;

    /// <summary>The public vehicle-image key, separate from account and portal credentials.
    /// Keep this byte-for-byte in step with BuiltinPolestarSecrets.swift. The AppSync key
    /// prefix is "da2-"; a mistyped key is rejected with 401 before any render is listed.</summary>
    internal const string StockImageKey = "da2-js63uvc7c5hwpdudt657d5lyou";

    private int RenderAngle() =>
        preferences?.Get(PreferenceKeys.CarRenderAngle) ?? PolestarImageClient.DefaultAngle;

    /// <summary>The chosen angle, or another stored one while the chosen angle is still on its way.</summary>
    private Uri? CarImageOf(TripHistoryScope? scope) =>
        scope is { } selected && carImageCache?.FindAny(selected.Vin, RenderAngle()) is { } path
            ? new Uri(path)
            : null;
}
