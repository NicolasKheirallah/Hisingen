using System.Globalization;
using System.Text.Json;
using Hisingen.Domain;
using Hisingen.Persistence.Trips;

namespace Hisingen.Persistence.History;

public sealed partial class VehicleHistoryStore
{
    /// <summary>
    /// Adds a reader-entered fill-up. The same validation the dialog uses runs here, so a caller
    /// cannot bypass it and write a zero or an impossible volume.
    /// </summary>
    public long AddFuelFill(
        TripHistoryScope scope, FuelFillDraft draft, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(draft);
        if (HistoryEntryValidation.Validate(draft, now) != HistoryEditValidationCode.Valid)
        {
            return 0;
        }

        return Append(scope, HistoryKind.Fuel, now, FuelPayload(draft));
    }

    public bool UpdateFuelFill(TripHistoryScope scope, long id, FuelFillDraft draft, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(draft);
        if (HistoryEntryValidation.Validate(draft, now) != HistoryEditValidationCode.Valid
            || !HasKind(scope, id, HistoryKind.Fuel))
        {
            return false;
        }

        return UpdatePayload(scope, id, FuelPayload(draft));
    }

    public bool DeleteFuelFill(TripHistoryScope scope, long id) =>
        HasKind(scope, id, HistoryKind.Fuel) && Remove(scope, id);

    public long AddMaintenance(
        TripHistoryScope scope, MaintenanceDraft draft, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(draft);
        if (HistoryEntryValidation.Validate(draft, now) != HistoryEditValidationCode.Valid)
        {
            return 0;
        }

        return Append(scope, HistoryKind.Maintenance, now, MaintenancePayload(draft));
    }

    public bool UpdateMaintenance(
        TripHistoryScope scope, long id, MaintenanceDraft draft, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(draft);
        if (HistoryEntryValidation.Validate(draft, now) != HistoryEditValidationCode.Valid
            || !HasKind(scope, id, HistoryKind.Maintenance))
        {
            return false;
        }

        return UpdatePayload(scope, id, MaintenancePayload(draft));
    }

    public bool DeleteMaintenance(TripHistoryScope scope, long id) =>
        HasKind(scope, id, HistoryKind.Maintenance) && Remove(scope, id);

    private static string FuelPayload(FuelFillDraft draft) => JsonSerializer.Serialize(new
    {
        date = draft.Date,
        liters = draft.Liters,
        pricePerLiter = draft.PricePerLiter,
        odometerKm = draft.OdometerKm,
        station = string.IsNullOrWhiteSpace(draft.Station) ? null : draft.Station.Trim(),
        note = string.IsNullOrWhiteSpace(draft.Note) ? null : draft.Note.Trim(),
        source = "manual"
    });

    private static string MaintenancePayload(MaintenanceDraft draft) => JsonSerializer.Serialize(new
    {
        date = draft.Date,
        kind = draft.Kind.ToString().ToLowerInvariant(),
        title = draft.Title?.Trim(),
        odometerKm = draft.OdometerKm,
        cost = draft.Cost,
        note = string.IsNullOrWhiteSpace(draft.Note) ? null : draft.Note.Trim(),
        source = "manual"
    });

    private bool HasKind(TripHistoryScope scope, long id, HistoryKind kind)
    {
        using var connection = OpenConnection(connectionString);
        using var command = connection.CreateCommand();
        command.CommandText =
            $"SELECT kind FROM history_records WHERE {ScopeFilter} AND id = $id";
        BindScope(command, scope);
        command.Parameters.AddWithValue("$id", id);
        return command.ExecuteScalar() is long value && value == (long)kind;
    }
}
