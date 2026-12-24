using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Hisingen.Persistence.Trips;

namespace Hisingen.Persistence.History;

/// <summary>One month of charging sessions whose currency is only recorded as "kr".</summary>
public sealed record LegacyCurrencyPeriod(string Period, int Sessions, double Cost);

/// <summary>What a repair would touch. Sessions with a cost and no currency at all are counted apart.</summary>
public sealed record LegacyCurrencyPreview(
    IReadOnlyList<LegacyCurrencyPeriod> Periods, int UnknownSessions, bool CanUndo);

public sealed partial class VehicleHistoryStore
{
    private const string RepairMarker = "currencyRepair";
    private static readonly string[] CurrencyFields = ["currencySymbol", "currency"];

    /// <summary>Currencies a "kr" amount can stand for.</summary>
    public static IReadOnlyList<string> KronaCurrencies { get; } = ["SEK", "NOK", "DKK", "ISK"];

    public LegacyCurrencyPreview PreviewLegacyCurrency(TripHistoryScope scope, TimeZoneInfo? zone = null)
    {
        zone ??= TimeZoneInfo.Local;
        var periods = new SortedDictionary<string, (int Sessions, double Cost)>(StringComparer.Ordinal);
        var unknown = 0;
        var canUndo = false;
        using var snapshot = OpenSnapshot(scope, HistoryKind.ChargingSession);
        foreach (var record in snapshot.Read())
        {
            if (ParseObject(record.Payload) is not { } root)
            {
                continue;
            }

            canUndo |= root[RepairMarker] is JsonObject;
            if (IsAmbiguous(root))
            {
                var period = Month(record.RecordedAt, zone);
                var total = periods.GetValueOrDefault(period);
                periods[period] = (total.Sessions + 1, total.Cost + (Cost(root) ?? 0));
            }
            else if (Cost(root) is not null && CurrencyFields.All(field => string.IsNullOrWhiteSpace(Text(root[field]))))
            {
                unknown++;
            }
        }

        return new LegacyCurrencyPreview(
            periods.Reverse().Select(item => new LegacyCurrencyPeriod(item.Key, item.Value.Sessions, item.Value.Cost))
                .ToArray(),
            unknown,
            canUndo);
    }

    /// <summary>
    /// Replaces "kr" with the chosen currency in the selected months. Amounts are not converted or
    /// rewritten. The previous text is kept on the row so the latest repair can be undone.
    /// </summary>
    public int RepairLegacyCurrency(
        TripHistoryScope scope, IReadOnlyCollection<string> periods, string currency, TimeZoneInfo? zone = null)
    {
        ArgumentNullException.ThrowIfNull(periods);
        if (!KronaCurrencies.Contains(currency))
        {
            throw new ArgumentException("Choose SEK, NOK, DKK or ISK.", nameof(currency));
        }

        zone ??= TimeZoneInfo.Local;
        var selected = periods.ToHashSet(StringComparer.Ordinal);
        return RewriteChargingSessions(scope, (rows) =>
        {
            var batch = 1L + rows.Select(row => Batch(row.Root)).DefaultIfEmpty(0).Max();
            var changed = new List<(long, JsonObject)>();
            foreach (var (id, recordedAt, root) in rows)
            {
                if (!IsAmbiguous(root) || !selected.Contains(Month(recordedAt, zone)))
                {
                    continue;
                }

                var previous = new JsonObject();
                foreach (var field in CurrencyFields)
                {
                    if (IsKrona(Text(root[field])))
                    {
                        previous[field] = Text(root[field]);
                        root[field] = currency;
                    }
                }

                root[RepairMarker] = new JsonObject
                {
                    ["batch"] = batch,
                    ["applied"] = currency,
                    ["previous"] = previous
                };
                changed.Add((id, root));
            }

            return changed;
        });
    }

    /// <summary>
    /// Restores the text the latest repair replaced. A currency edited since then is left alone.
    /// </summary>
    public int UndoLegacyCurrencyRepair(TripHistoryScope scope) =>
        RewriteChargingSessions(scope, rows =>
        {
            var latest = rows.Select(row => Batch(row.Root)).DefaultIfEmpty(0).Max();
            var changed = new List<(long, JsonObject)>();
            foreach (var (id, _, root) in rows)
            {
                if (latest == 0 || Batch(root) != latest || root[RepairMarker] is not JsonObject marker)
                {
                    continue;
                }

                var applied = Text(marker["applied"]);
                if (marker["previous"] is JsonObject previous)
                {
                    foreach (var (field, value) in previous)
                    {
                        if (string.Equals(Text(root[field]), applied, StringComparison.Ordinal))
                        {
                            root[field] = Text(value);
                        }
                    }
                }

                root.Remove(RepairMarker);
                changed.Add((id, root));
            }

            return changed;
        });

    private int RewriteChargingSessions(
        TripHistoryScope scope,
        Func<List<(long Id, DateTimeOffset RecordedAt, JsonObject Root)>, List<(long Id, JsonObject Root)>> change)
    {
        ArgumentNullException.ThrowIfNull(scope);
        using var connection = OpenConnection(connectionString);
        using var transaction = connection.BeginTransaction(deferred: false);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        BindScope(command, scope);
        if (GetPendingErase(connection, command, scope) is not null)
        {
            return 0;
        }

        command.CommandText =
            $"SELECT id, recorded_ticks, payload FROM history_records WHERE {ScopeFilter} AND kind = $kind";
        command.Parameters.AddWithValue("$kind", (int)HistoryKind.ChargingSession);
        var rows = new List<(long, DateTimeOffset, JsonObject)>();
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                if (ParseObject(reader.GetString(2)) is { } root)
                {
                    rows.Add((reader.GetInt64(0), new DateTimeOffset(reader.GetInt64(1), TimeSpan.Zero), root));
                }
            }
        }

        var changed = change(rows);
        command.Parameters.Clear();
        command.CommandText = "UPDATE history_records SET payload = $payload WHERE id = $id";
        var idParameter = command.Parameters.Add("$id", Microsoft.Data.Sqlite.SqliteType.Integer);
        var payloadParameter = command.Parameters.Add("$payload", Microsoft.Data.Sqlite.SqliteType.Text);
        foreach (var (id, root) in changed)
        {
            idParameter.Value = id;
            payloadParameter.Value = root.ToJsonString();
            command.ExecuteNonQuery();
        }

        transaction.Commit();
        return changed.Count;
    }

    private static JsonObject? ParseObject(string payload)
    {
        try
        {
            return JsonNode.Parse(payload) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? Text(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private static bool IsKrona(string? currency) =>
        currency?.Trim().TrimEnd('.').Equals("kr", StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>A row is ambiguous only when "kr" is the sole currency it names.</summary>
    private static bool IsAmbiguous(JsonObject root)
    {
        var named = CurrencyFields.Select(field => Text(root[field]))
            .Where(text => !string.IsNullOrWhiteSpace(text)).ToArray();
        return named.Length > 0 && named.All(IsKrona);
    }

    private static double? Cost(JsonObject root)
    {
        foreach (var field in new[] { "wallboxCost", "storedCost", "cost", "spotCost", "estimatedCost", "spotEstimatedCost" })
        {
            if (root[field] is JsonValue value && value.TryGetValue<double>(out var number) && double.IsFinite(number))
            {
                return number;
            }
        }

        return null;
    }

    private static long Batch(JsonObject root) =>
        root[RepairMarker] is JsonObject marker && marker["batch"] is JsonValue value
            && value.TryGetValue<long>(out var batch)
            ? batch
            : 0;

    private static string Month(DateTimeOffset instant, TimeZoneInfo zone) =>
        TimeZoneInfo.ConvertTime(instant, zone).ToString("yyyy-MM", CultureInfo.InvariantCulture);
}
