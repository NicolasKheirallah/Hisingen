using System.Text.Json;
using System.Text.Json.Serialization;

namespace Hisingen.Persistence.CLI;

/// <summary>
/// The script-facing JSON document and the usage block a rejected parse repeats. Kept in the
/// persistence layer so both the process-facing entry point and tests read the same shape.
/// </summary>
public static class CliReport
{
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static string Usage => CliDispatcher.HelpText();

    public static string Json(
        string status,
        string command,
        string? vin,
        string? vehicle,
        string? outcome,
        string message,
        IReadOnlyList<CliVehicleReport>? vehicles = null) =>
        JsonSerializer.Serialize(
            new Document(status, command, vin, vehicle, outcome, message, vehicles), JsonOptions);

    /// <summary>The display name of the selected car, or its VIN when the host listed none.</summary>
    public static string? VehicleName(
        IReadOnlyList<CliVehicleReport>? vehicles, string? vin)
    {
        if (string.IsNullOrWhiteSpace(vin))
        {
            return null;
        }

        var match = vehicles?.FirstOrDefault(vehicle =>
            string.Equals(vehicle.Vin, vin, StringComparison.OrdinalIgnoreCase));
        return string.IsNullOrWhiteSpace(match?.Name) ? vin : match.Name;
    }

    private sealed record Document(
        [property: JsonPropertyName("status")] string Status,
        [property: JsonPropertyName("command")] string Command,
        [property: JsonPropertyName("vin")] string? Vin,
        [property: JsonPropertyName("vehicle")] string? Vehicle,
        [property: JsonPropertyName("outcome")] string? Outcome,
        [property: JsonPropertyName("message")] string Message,
        [property: JsonPropertyName("vehicles")] IReadOnlyList<CliVehicleReport>? Vehicles);
}
