using System.Data;
using System.Data.Common;
using DubUrl.Discovery;
using System.Text.Json;

namespace DubUrl.Provider.Spark.Discovery;

public sealed class DatabricksAnalyticalReader : IAnalyticalMetadataReader
{
    private static readonly AnalyticalFeature[] Features =
        [AnalyticalFeature.SemanticViews, AnalyticalFeature.DimensionFields, AnalyticalFeature.Measures, AnalyticalFeature.DataTypes];

    public async ValueTask<AnalyticalMetadata> ReadAsync(IDbConnection connection,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var db = (DbConnection)connection;
        var coverage = Enum.GetValues<AnalyticalFeature>()
            .ToDictionary(feature => feature, _ => AnalyticalCoverage.Unsupported);
        var objects = new List<AnalyticalObject>();
        var diagnostics = new List<AnalyticalDiagnostic>();
        AnalyticalSemanticViewName[] candidates;
        try
        {
            const string sql = """
                SELECT table_catalog, table_schema, table_name
                FROM system.information_schema.tables
                WHERE table_catalog = current_catalog()
                    AND table_schema <> 'information_schema'
                    AND table_type IN ('VIEW', 'METRIC_VIEW')
                """;
            candidates = await QueryAsync(db, sql,
                row => new AnalyticalSemanticViewName(row.GetString(0), row.GetString(1), row.GetString(2)),
                cancellationToken).ConfigureAwait(false);
        }
        catch (DbException) when (!cancellationToken.IsCancellationRequested)
        {
            foreach (var feature in Features)
                coverage[feature] = AnalyticalCoverage.Inaccessible;
            return new([], [], coverage, [new(AnalyticalFeature.SemanticViews, AnalyticalCoverage.Inaccessible,
                "Unity Catalog view inventory could not be read.")]);
        }

        foreach (var feature in Features)
            coverage[feature] = AnalyticalCoverage.Available;
        foreach (var view in candidates.Distinct())
        {
            var name = string.Join('.', Quote(view.Catalog), Quote(view.Schema!), Quote(view.Name));
            try
            {
                var descriptions = await QueryAsync(db, $"DESCRIBE TABLE EXTENDED {name} AS JSON",
                    row => row.GetString(0), cancellationToken).ConfigureAwait(false);
                if (descriptions.Length != 1)
                    throw new JsonException();
                ReadDescription(view, descriptions[0], objects, coverage, diagnostics);
            }
            catch (Exception exception) when (exception is DbException or JsonException && !cancellationToken.IsCancellationRequested)
            {
                foreach (var feature in Features)
                    coverage[feature] = AnalyticalCoverage.Partial;
                diagnostics.Add(new(AnalyticalFeature.SemanticViews, AnalyticalCoverage.Partial,
                    "A Unity Catalog view's kind or member metadata could not be verified.", view.ToObjectId()));
            }
        }
        return new(objects, [], coverage, diagnostics);
    }

    private static void ReadDescription(AnalyticalSemanticViewName view, string json, List<AnalyticalObject> objects,
        Dictionary<AnalyticalFeature, AnalyticalCoverage> coverage, List<AnalyticalDiagnostic> diagnostics)
    {
        using var description = JsonDocument.Parse(json);
        var root = description.RootElement;
        if (ReadText(root, "type") is not { } relationType)
            throw new JsonException();
        if (relationType != "METRIC_VIEW")
            return;

        var id = view.ToObjectId();
        objects.Add(new(id, view.Name, view.Name));
        if (!Property(root, "columns", out var columns) || columns.ValueKind != JsonValueKind.Array)
            throw new JsonException();
        foreach (var column in columns.EnumerateArray())
        {
            var roleKnown = !Property(column, "is_measure", out var measure)
                || measure.ValueKind is JsonValueKind.True or JsonValueKind.False;
            if (ReadText(column, "name") is not { } name || !roleKnown)
            {
                coverage[AnalyticalFeature.Measures] = AnalyticalCoverage.Partial;
                coverage[AnalyticalFeature.DimensionFields] = AnalyticalCoverage.Partial;
                diagnostics.Add(new(null, AnalyticalCoverage.Partial, "A metric view column could not be classified.", id));
                continue;
            }

            var kind = measure.ValueKind == JsonValueKind.True ? AnalyticalObjectKind.Measure : AnalyticalObjectKind.DimensionField;
            var member = view.ToMemberId(kind, name);
            AnalyticalDataType? type = null;
            if (Property(column, "type", out var native) && ReadText(native, "name") is { } typeName)
                type = new(typeName, MapType(typeName), ReadNumber(native, "length"), ReadNumber(native, "precision"), ReadNumber(native, "scale"));
            else
            {
                coverage[AnalyticalFeature.DataTypes] = AnalyticalCoverage.Partial;
                diagnostics.Add(new(AnalyticalFeature.DataTypes, AnalyticalCoverage.Partial,
                    "Databricks did not report a type for the metric view column.", member));
            }
            objects.Add(new(member, name, name) { Parent = id, DataType = type });
        }
    }

    private static DbType? MapType(string name) => name switch
    {
        "bigint" or "long" => DbType.Int64,
        "integer" or "int" => DbType.Int32,
        "short" or "smallint" => DbType.Int16,
        "byte" or "tinyint" => DbType.SByte,
        "decimal" => DbType.Decimal,
        "double" => DbType.Double,
        "float" => DbType.Single,
        "string" or "varchar" => DbType.String,
        "char" => DbType.StringFixedLength,
        "boolean" => DbType.Boolean,
        "binary" => DbType.Binary,
        "date" => DbType.Date,
        "timestamp_ntz" => DbType.DateTime2,
        "timestamp_ltz" => DbType.DateTimeOffset,
        _ => null
    };

    private static bool Property(JsonElement element, string name, out JsonElement value)
    {
        value = default;
        return element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out value);
    }

    private static string? ReadText(JsonElement element, string name)
        => Property(element, name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static int? ReadNumber(JsonElement element, string name)
        => Property(element, name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number)
            ? number : null;

    private static string Quote(string identifier) => "`" + identifier.Replace("`", "``") + "`";

    private static async Task<T[]> QueryAsync<T>(DbConnection connection, string sql,
        Func<DbDataReader, T> map, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var rows = new List<T>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            rows.Add(map(reader));
        return rows.ToArray();
    }
}
