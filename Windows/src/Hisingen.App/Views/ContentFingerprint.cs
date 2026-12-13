using System.Collections;
using System.Collections.Concurrent;
using System.Globalization;
using System.Reflection;
using System.Text;

namespace Hisingen.App.Views;

/// <summary>
/// Deterministic value fingerprinting for the Car and Log rebuild gates. Renders a value by
/// content — scalars by value, dictionaries by sorted key, ordered sequences in order, sets
/// sorted, objects by their readable properties sorted by name — so two projections of the
/// same data fingerprint identically even though every present builds fresh instances.
/// Fetch stamps (<c>FetchedAt</c>/<c>CheckedAt</c>) are skipped at every depth: re-fetching
/// the same reading must not look like new content. Returns false when the node budget or
/// depth cap is exceeded, so callers fall back to rebuilding rather than trusting a partial
/// fingerprint.
/// </summary>
internal static class ContentFingerprint
{
    internal const int MaximumNodes = 200_000;
    private const int MaximumDepth = 16;

    private static readonly ConcurrentDictionary<Type, PropertyInfo[]> PropertiesByType = new();

    internal static bool Append(StringBuilder builder, object? value, int depth, ref int budget)
    {
        if (budget-- <= 0 || depth > MaximumDepth)
        {
            return false;
        }

        switch (value)
        {
            case null:
                builder.Append('\0').Append(';');
                return true;
            case string text:
                builder.Append(text.Length).Append(':').Append(text).Append(';');
                return true;
            case Uri uri:
                builder.Append(uri.AbsoluteUri).Append(';');
                return true;
            case bool flag:
                builder.Append(flag ? '1' : '0').Append(';');
                return true;
            case double number:
                builder.Append(number.ToString("R", CultureInfo.InvariantCulture)).Append(';');
                return true;
            case float number:
                builder.Append(number.ToString("R", CultureInfo.InvariantCulture)).Append(';');
                return true;
            case DateTimeOffset stamp:
                builder.Append(stamp.UtcTicks).Append(';');
                return true;
            case DateTime stamp:
                builder.Append(stamp.Ticks).Append(';');
                return true;
            case TimeSpan span:
                builder.Append(span.Ticks).Append(';');
                return true;
            case Guid guid:
                builder.Append(guid.ToString("D")).Append(';');
                return true;
            case Enum enumeration:
                builder.Append(enumeration.GetType().Name).Append(':')
                    .Append(Convert.ToInt64(enumeration, CultureInfo.InvariantCulture)).Append(';');
                return true;
        }

        var type = value.GetType();
        if (type.IsPrimitive || value is decimal)
        {
            builder.Append(Convert.ToString(value, CultureInfo.InvariantCulture)).Append(';');
            return true;
        }

        if (value is IDictionary dictionary)
        {
            var entries = new List<string>();
            foreach (DictionaryEntry entry in dictionary)
            {
                var entryBuilder = new StringBuilder();
                var entryBudget = budget;
                if (!Append(entryBuilder, entry.Key, depth + 1, ref entryBudget)
                    || !Append(entryBuilder, entry.Value, depth + 1, ref entryBudget))
                {
                    return false;
                }

                budget = entryBudget;
                entries.Add(entryBuilder.ToString());
            }

            entries.Sort(StringComparer.Ordinal);
            builder.Append('{').Append(entries.Count).Append(';');
            foreach (var entry in entries)
            {
                builder.Append(entry);
            }

            builder.Append('}');
            return true;
        }

        if (value is IEnumerable sequence)
        {
            var unordered = type.GetInterfaces().Any(candidate =>
                candidate.IsGenericType && candidate.GetGenericTypeDefinition() == typeof(ISet<>));
            var items = new List<string>();
            foreach (var item in sequence)
            {
                var itemBuilder = new StringBuilder();
                if (!Append(itemBuilder, item, depth + 1, ref budget))
                {
                    return false;
                }

                items.Add(itemBuilder.ToString());
            }

            if (unordered)
            {
                items.Sort(StringComparer.Ordinal);
            }

            builder.Append('[').Append(items.Count).Append(';');
            foreach (var item in items)
            {
                builder.Append(item);
            }

            builder.Append(']');
            return true;
        }

        var properties = PropertiesByType.GetOrAdd(type, static candidate => candidate
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(property => property.CanRead
                && property.GetIndexParameters().Length == 0
                && property.Name != "FetchedAt"
                && property.Name != "CheckedAt")
            .OrderBy(property => property.Name, StringComparer.Ordinal)
            .ToArray());
        builder.Append(type.Name).Append('{');
        foreach (var property in properties)
        {
            builder.Append(property.Name).Append('=');
            object? propertyValue;
            try
            {
                propertyValue = property.GetValue(value);
            }
            catch (Exception)
            {
                builder.Append("!;");
                continue;
            }

            if (!Append(builder, propertyValue, depth + 1, ref budget))
            {
                return false;
            }
        }

        builder.Append('}');
        return true;
    }
}
