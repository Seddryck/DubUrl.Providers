using System.Data;
using System.Data.Common;
using DubUrl.Discovery;
using DubUrl.Mapping;

namespace DubUrl.Provider.DuckDb.Discovery;

internal sealed class DuckDbAnalyticalReader : IAnalyticalMetadataReader
{
    private static readonly AnalyticalFeature[] MemberFeatures =
        [AnalyticalFeature.DimensionFields, AnalyticalFeature.Facts, AnalyticalFeature.Measures];

    public ValueTask<AnalyticalMetadata> ReadAsync(IDbConnection connection, CancellationToken cancellationToken = default)
        => ReadAsync(connection, new(), cancellationToken);

    public async ValueTask<AnalyticalMetadata> ReadAsync(IDbConnection connection, AnalyticalInspectionOptions options,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var objects = new List<AnalyticalObject>();
        var diagnostics = new List<AnalyticalDiagnostic>();
        var coverage = Enum.GetValues<AnalyticalFeature>()
            .ToDictionary(feature => feature, _ => AnalyticalCoverage.Unsupported);
        if (!string.Equals(options.SemanticViewExtension, "semantic_views", StringComparison.Ordinal))
            return Unavailable(AnalyticalCoverage.Unsupported, "DuckDB semantic discovery requires an explicit semantic_views opt-in.");

        var db = (DbConnection)connection;
        AnalyticalSemanticViewName[] views;
        try
        {
            const string extensionSql = "SELECT loaded FROM duckdb_extensions() WHERE extension_name = 'semantic_views'";
            var extension = await QueryAsync(db, extensionSql, row => row.GetBoolean(0), cancellationToken)
                .ConfigureAwait(false);
            if (!extension.Contains(true))
                return Unavailable(AnalyticalCoverage.Unsupported, "The semantic_views extension is not loaded on this connection.");

            views = await QueryAsync(db, "SHOW TERSE SEMANTIC VIEWS", row => new AnalyticalSemanticViewName(
                row.GetString(row.GetOrdinal("database_name")), row.GetString(row.GetOrdinal("schema_name")),
                row.GetString(row.GetOrdinal("name"))), cancellationToken).ConfigureAwait(false);
        }
        catch (DbException) when (!cancellationToken.IsCancellationRequested)
        {
            return Unavailable(AnalyticalCoverage.Inaccessible, "DuckDB semantic views could not be listed.");
        }

        coverage[AnalyticalFeature.SemanticViews] = AnalyticalCoverage.Available;
        foreach (var feature in MemberFeatures.Append(AnalyticalFeature.DataTypes))
            coverage[feature] = AnalyticalCoverage.Available;

        foreach (var view in views.Distinct())
        {
            var id = view.ToObjectId();
            objects.Add(new(id, view.Name, view.Name));
            var qualified = string.Join('.', Quote(view.Catalog), Quote(view.Schema!), Quote(view.Name));
            try
            {
                var members = await QueryAsync(db, $"SHOW COLUMNS IN SEMANTIC VIEW {qualified}",
                    row => ReadMember(view, row), cancellationToken).ConfigureAwait(false);
                foreach (var member in members)
                {
                    if (member is null)
                    {
                        MarkPartial(id, "DuckDB returned an unknown semantic member kind.");
                        continue;
                    }
                    objects.Add(member);
                    if (member.DataType is null)
                    {
                        coverage[AnalyticalFeature.DataTypes] = AnalyticalCoverage.Partial;
                        diagnostics.Add(new(AnalyticalFeature.DataTypes, AnalyticalCoverage.Partial,
                            "DuckDB did not report a type for the semantic member.", member.Id));
                    }
                }
            }
            catch (DbException) when (!cancellationToken.IsCancellationRequested)
            {
                MarkPartial(id, "DuckDB semantic members could not be read for this view.");
            }
        }
        return new(objects, [], coverage, diagnostics);

        AnalyticalMetadata Unavailable(AnalyticalCoverage status, string message)
        {
            foreach (var feature in MemberFeatures.Append(AnalyticalFeature.DataTypes).Append(AnalyticalFeature.SemanticViews))
                coverage[feature] = status;
            return new([], [], coverage, [new(AnalyticalFeature.SemanticViews, status, message)]);
        }

        void MarkPartial(AnalyticalObjectId id, string message)
        {
            foreach (var feature in MemberFeatures.Append(AnalyticalFeature.DataTypes))
                coverage[feature] = AnalyticalCoverage.Partial;
            diagnostics.Add(new(null, AnalyticalCoverage.Partial, message, id));
        }
    }

    private static string Quote(string identifier) => "\"" + identifier.Replace("\"", "\"\"") + "\"";

    private static AnalyticalObject? ReadMember(AnalyticalSemanticViewName view, DbDataReader row)
    {
        AnalyticalObjectKind? kind = row.GetString(row.GetOrdinal("kind")) switch
        {
            "DIMENSION" => AnalyticalObjectKind.DimensionField,
            "FACT" => AnalyticalObjectKind.Fact,
            "METRIC" or "DERIVED_METRIC" => AnalyticalObjectKind.Measure,
            _ => null
        };
        if (kind is null)
            return null;

        var name = row.GetString(row.GetOrdinal("column_name"));
        var type = ReadText(row, row.GetOrdinal("data_type"));
        return new(view.ToMemberId(kind.Value, name), name, name)
        {
            Parent = view.ToObjectId(),
            DataType = string.IsNullOrWhiteSpace(type) ? null : new(type, null, null, null, null)
        };
    }

    private static string? ReadText(DbDataReader row, int ordinal)
        => row.IsDBNull(ordinal) ? null : row.GetString(ordinal);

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

internal sealed class DuckDbAnalyticalDiscoveryAttribute : ProviderCapabilityAttribute
{
    public override object CreateCapability() => new AnalyticalDiscoveryCapability(new DuckDbAnalyticalReader());
}
