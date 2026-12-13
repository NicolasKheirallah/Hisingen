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
    private static int? Int(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number
        && value.TryGetInt32(out var number) ? number : null;

    private static string? String(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() : null;

    private static bool Bool(JsonElement element, string name, bool fallback) =>
        element.TryGetProperty(name, out var value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? value.GetBoolean() : fallback;

    private static DateTimeOffset? Instant(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
        && DateTimeOffset.TryParse(value.GetString(), CultureInfo.InvariantCulture,
            DateTimeStyles.RoundtripKind, out var at) ? at : null;

    private static double? Number(JsonElement values, params string[] keys)
    {
        foreach (var key in keys)
        {
            if (values.TryGetProperty(key, out var value)
                && value.ValueKind == JsonValueKind.Number
                && value.TryGetDouble(out var number)
                && double.IsFinite(number))
            {
                return number;
            }
        }

        return null;
    }

    private static double? Number(ReadingSnapshot? reading, params string[] keys)
    {
        if (reading is not { } snapshot)
        {
            return null;
        }

        foreach (var key in keys)
        {
            if (snapshot.Values.TryGetValue(key, out var value)
                && value is { } number && double.IsFinite(number))
            {
                return number;
            }
        }

        return null;
    }

    internal static int? Target(ReadingSnapshot? reading) =>
        Number(reading, VolvoProvider.TargetChargeLevelKey, "targetSoc") is { } value
            ? (int)Math.Clamp(Math.Round(value), 0, 100) : null;

    private static string? Text(ReadingSnapshot? reading, string key, string unit) =>
        Number(reading, key) is { } value ? FormattableString.Invariant($"{value:0.#} {unit}") : null;

    private static string FormatPower(double watts) =>
        watts >= 1000d
            ? FormattableString.Invariant($"{watts / 1000d:0.0} kW")
            : FormattableString.Invariant($"{Math.Round(watts):0} W");
}
