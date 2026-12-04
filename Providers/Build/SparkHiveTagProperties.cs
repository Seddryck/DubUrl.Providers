using System.Data.Common;
using System.Text;
using System.Text.Json;
using DubUrl.Discovery;
using DubUrl.Schema;

namespace DubUrl.Providers;

internal static class SparkHiveTagProperties
{
    // Use hex keys so tags do not trigger Spark's name-based property redaction.
    internal const string TablePrefix = "dbu.table.tag.v1.";
    internal const string Columns = "dbu.column.tags.v1";
    private static readonly UTF8Encoding Utf8 = new(false, true);

    internal static bool IsReserved(string key)
        => key.StartsWith(TablePrefix, StringComparison.OrdinalIgnoreCase)
            || key.Equals(Columns, StringComparison.OrdinalIgnoreCase);

    internal static KeyValuePair<string, string> TableProperty(KeyValuePair<string, string> tag)
        => new(TablePrefix + Convert.ToHexString(Utf8.GetBytes(tag.Key)), JsonSerializer.Serialize(tag.Value));

    internal static async Task<SchemaTagMetadata> ReadAsync(SchemaMetadata metadata,
        Func<MetadataName, Task<List<CatalogRow>>> readProperties, CancellationToken cancellationToken)
    {
        var tables = new Dictionary<MetadataName, IReadOnlyDictionary<string, string>>();
        var columns = new Dictionary<(MetadataName, string), IReadOnlyDictionary<string, string>>();
        var tableCoverage = MetadataCoverage.Available;
        var columnCoverage = MetadataCoverage.Available;
        foreach (var table in metadata.Tables)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var rows = await readProperties(table.Identity).ConfigureAwait(false);
                var properties = rows.Select(row => (Key: row.Text("key") ?? row.Text("prpt_name"),
                    Value: row.Text("value") ?? row.Text("prpt_value"))).ToArray();
                var tags = ReadTableTags(properties, ref tableCoverage);
                if (tags.Count != 0)
                    tables.Add(table.Identity, tags);

                if (table.Columns.Count != 0)
                    ReadColumnTags(table, properties, columns, ref columnCoverage);
            }
            catch (DbException)
            {
                cancellationToken.ThrowIfCancellationRequested();
                tableCoverage = columnCoverage = MetadataCoverage.Inaccessible;
            }
        }
        return new() { Tables = tables, Columns = columns, TableCoverage = tableCoverage, ColumnCoverage = columnCoverage };
    }

    private static Dictionary<string, string> ReadTableTags(IEnumerable<(string? Key, string? Value)> properties,
        ref MetadataCoverage coverage)
    {
        var tags = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var group in properties.Where(pair => pair.Key?.StartsWith(TablePrefix, StringComparison.OrdinalIgnoreCase) == true)
            .GroupBy(pair => pair.Key![TablePrefix.Length..], StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                var key = Utf8.GetString(Convert.FromHexString(group.Key));
                if (group.Select(pair => pair.Value).Distinct(StringComparer.Ordinal).ToArray() is [string json]
                    && JsonSerializer.Deserialize<string>(json) is { } value)
                {
                    tags.Add(key, value);
                    continue;
                }
            }
            catch (Exception exception) when (exception is FormatException or DecoderFallbackException or JsonException) { }
            MarkUnrepresentable(ref coverage);
        }
        return tags;
    }

    private static void ReadColumnTags(MetadataTable table, IEnumerable<(string? Key, string? Value)> properties,
        Dictionary<(MetadataName, string), IReadOnlyDictionary<string, string>> columns, ref MetadataCoverage coverage)
    {
        var stored = properties.Where(pair => string.Equals(pair.Key, Columns, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (stored.Length == 0) return;
        try
        {
            if (stored is not [{ Value: string value }])
                throw new JsonException();
            var known = table.Columns.Select(column => column.Name).ToHashSet(StringComparer.Ordinal);
            foreach (var (column, tags) in ColumnAnnotationProperty.Decode(value))
            {
                if (known.Contains(column))
                    columns.Add((table.Identity, column), tags);
                else
                    MarkUnrepresentable(ref coverage);
            }
        }
        catch (JsonException)
        {
            MarkUnrepresentable(ref coverage);
        }
    }

    private static void MarkUnrepresentable(ref MetadataCoverage coverage)
    {
        if (coverage == MetadataCoverage.Available)
            coverage = MetadataCoverage.Unrepresentable;
    }
}
