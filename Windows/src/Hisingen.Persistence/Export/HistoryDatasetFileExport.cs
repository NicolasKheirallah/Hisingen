using System.Collections;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Hisingen.Persistence.History;
using Hisingen.Persistence.Trips;

namespace Hisingen.Persistence.Export;

/// <summary>
/// Writes one stored history kind to a file without loading it all. Columns are the union of the
/// payload keys, identity and coordinate keys are dropped, and the audited document goes to a
/// partial file that replaces the destination only when it is complete.
/// </summary>
public static class HistoryDatasetFileExport
{
    private static readonly HashSet<string> ExcludedKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "vin", "latitude", "longitude", "lat", "lon", "address",
        "startLatitude", "startLongitude", "endLatitude", "endLongitude"
    };

    /// <summary>Returns the number of rows written. Zero leaves the destination untouched.</summary>
    /// <param name="rowRead">Called with the zero-based index of each row, on every pass.</param>
    public static int Write(
        VehicleHistoryStore history,
        TripHistoryScope scope,
        HistoryKind kind,
        string title,
        string recordedAtColumn,
        string recordIdColumn,
        HistoryExportRequest request,
        string destinationPath,
        CancellationToken cancellationToken = default,
        int pageSize = VehicleHistoryStore.DefaultSnapshotPageSize,
        Action<int>? rowRead = null)
    {
        ArgumentNullException.ThrowIfNull(history);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);
        using var snapshot = history.OpenSnapshot(scope, kind, pageSize);
        var keys = new SortedSet<string>(StringComparer.Ordinal);
        var parsed = 0;
        foreach (var record in snapshot.Read(cancellationToken))
        {
            using var document = Parse(record.Payload);
            if (document is null)
            {
                continue;
            }

            foreach (var property in document.RootElement.EnumerateObject())
            {
                if (!ExcludedKeys.Contains(property.Name))
                {
                    keys.Add(property.Name);
                }
            }

            parsed++;
        }

        if (parsed == 0)
        {
            return 0;
        }

        var columns = new List<string> { recordedAtColumn, recordIdColumn };
        columns.AddRange(keys);
        var rows = new PagedRows(parsed, () => Rows(snapshot, keys, cancellationToken, rowRead));
        var partial = destinationPath + "." + Guid.NewGuid().ToString("N") + ".partial";
        try
        {
            using (var stream = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(stream, new UTF8Encoding(false)))
            {
                new HistoryExporter(request).WriteAudited(writer, new HistoryDataset(title, columns, rows));
            }

            cancellationToken.ThrowIfCancellationRequested();
            File.Move(partial, destinationPath, overwrite: true);
            return parsed;
        }
        finally
        {
            File.Delete(partial);
        }
    }

    private static IEnumerable<IReadOnlyList<string>> Rows(
        VehicleHistoryStore.HistorySnapshot snapshot,
        SortedSet<string> keys,
        CancellationToken cancellationToken,
        Action<int>? rowRead)
    {
        var index = 0;
        foreach (var record in snapshot.Read(cancellationToken))
        {
            using var document = Parse(record.Payload);
            if (document is null)
            {
                continue;
            }

            var row = new List<string>(keys.Count + 2)
            {
                record.RecordedAt.ToString("O", CultureInfo.InvariantCulture),
                record.Id.ToString(CultureInfo.InvariantCulture)
            };
            foreach (var key in keys)
            {
                row.Add(document.RootElement.TryGetProperty(key, out var value) ? Cell(value) : string.Empty);
            }

            rowRead?.Invoke(index++);
            yield return row;
        }
    }

    /// <summary>A malformed or non-object payload is skipped rather than emitted half filled.</summary>
    private static JsonDocument? Parse(string payload)
    {
        try
        {
            var document = JsonDocument.Parse(payload);
            if (document.RootElement.ValueKind == JsonValueKind.Object)
            {
                return document;
            }

            document.Dispose();
            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string Cell(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString() ?? string.Empty,
        JsonValueKind.Number => value.GetRawText(),
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        JsonValueKind.Null or JsonValueKind.Undefined => string.Empty,
        _ => value.GetRawText()
    };

    /// <summary>The dataset writers only count and enumerate, so rows stay in the database.</summary>
    private sealed class PagedRows(int count, Func<IEnumerable<IReadOnlyList<string>>> source)
        : IReadOnlyList<IReadOnlyList<string>>
    {
        public int Count => count;

        public IReadOnlyList<string> this[int index] =>
            throw new NotSupportedException("Paged rows are read in order.");

        public IEnumerator<IReadOnlyList<string>> GetEnumerator() => source().GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
