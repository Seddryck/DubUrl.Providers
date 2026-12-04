using DubUrl.Discovery;

namespace DubUrl.Provider.Oracle.Schema.Generation;

internal static class OracleTags
{
    internal const string Prefix = "duburl.tag.";

    internal static bool IsReserved(string? name)
        => name?.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase) == true;

    internal static string Render(IReadOnlyDictionary<string, string> tags)
        => string.Join(", ", tags.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair =>
        {
            var name = Prefix + pair.Key;
            if (!IsWritable(name, pair.Value))
                throw new NotSupportedException($"Oracle tag '{pair.Key}' requires a valid annotation name and text value.");

            // Oracle treats an empty string as NULL. A valueless reserved annotation records an empty tag.
            return pair.Value.Length == 0 ? $"ADD \"{name}\"" : $"ADD \"{name}\" {OracleColumnAnnotations.Literal(pair.Value)}";
        }));

    internal static IReadOnlyDictionary<string, string> Read(IEnumerable<CatalogRow> rows, ref MetadataCoverage coverage)
    {
        var tags = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var group in rows.GroupBy(row => row.Text("annotation_name")![Prefix.Length..], StringComparer.Ordinal))
        {
            var values = group.Select(row => row.Text("annotation_value") ?? "").Distinct(StringComparer.Ordinal).ToArray();
            if (values is [var value] && IsWritable(Prefix + group.Key, value))
                tags.Add(group.Key, value);
            else
                coverage = MetadataCoverage.Unrepresentable;
        }
        return tags;
    }

    private static bool IsWritable(string name, string value)
        => !string.IsNullOrWhiteSpace(name[Prefix.Length..]) && OracleColumnAnnotations.IsWritableName(name)
            && value.Length <= 4000 && !value.Contains('\0');
}
