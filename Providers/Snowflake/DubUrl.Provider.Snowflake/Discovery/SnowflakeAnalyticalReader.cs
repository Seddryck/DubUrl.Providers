using System.Data;
using System.Data.Common;
using DubUrl.Discovery;
using DubUrl.Mapping;

namespace DubUrl.Provider.Snowflake.Discovery;

internal sealed class SnowflakeAnalyticalReader : IAnalyticalMetadataReader
{
    private static readonly (string Collection, AnalyticalFeature Feature, AnalyticalObjectKind Kind)[] MemberCollections =
    [
        ("SEMANTIC_DIMENSIONS", AnalyticalFeature.DimensionFields, AnalyticalObjectKind.DimensionField),
        ("SEMANTIC_FACTS", AnalyticalFeature.Facts, AnalyticalObjectKind.Fact),
        ("SEMANTIC_METRICS", AnalyticalFeature.Measures, AnalyticalObjectKind.Measure)
    ];

    public async ValueTask<AnalyticalMetadata> ReadAsync(IDbConnection connection,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var db = (DbConnection)connection;
        var objects = new Dictionary<AnalyticalObjectId, AnalyticalObject>();
        var diagnostics = new List<AnalyticalDiagnostic>();
        var coverage = Enum.GetValues<AnalyticalFeature>()
            .ToDictionary(feature => feature, _ => AnalyticalCoverage.Unsupported);

        try
        {
            var views = await QueryAsync(db, "SELECT \"CATALOG\", \"SCHEMA\", \"NAME\" FROM INFORMATION_SCHEMA.SEMANTIC_VIEWS",
                ReadView, cancellationToken).ConfigureAwait(false);
            foreach (var view in views)
            {
                var id = view.ToObjectId();
                objects.TryAdd(id, new(id, view.Name, view.Name));
            }
            coverage[AnalyticalFeature.SemanticViews] = AnalyticalCoverage.Available;
        }
        catch (DbException) when (!cancellationToken.IsCancellationRequested)
        {
            Record(AnalyticalFeature.SemanticViews, AnalyticalCoverage.Inaccessible,
                "The current Snowflake database's semantic view inventory could not be read.");
        }

        coverage[AnalyticalFeature.DataTypes] = AnalyticalCoverage.Available;
        foreach (var (collection, feature, kind) in MemberCollections)
        {
            try
            {
                var sql = $"""
                    SELECT SEMANTIC_VIEW_CATALOG, SEMANTIC_VIEW_SCHEMA, SEMANTIC_VIEW_NAME, TABLE_NAME, NAME, DATA_TYPE
                    FROM INFORMATION_SCHEMA.{collection}
                    """;
                var members = await QueryAsync(db, sql, row => ReadMember(row, kind), cancellationToken)
                    .ConfigureAwait(false);
                coverage[feature] = AnalyticalCoverage.Available;
                foreach (var member in members)
                {
                    if (member.Parent is { } parent && !objects.ContainsKey(parent))
                    {
                        Record(feature, AnalyticalCoverage.Partial, "A member's semantic view was unavailable.", member.Id);
                        continue;
                    }
                    objects.TryAdd(member.Id, member);
                    if (member.DataType is null)
                        Record(AnalyticalFeature.DataTypes, AnalyticalCoverage.Partial, "A member's type was unavailable.", member.Id);
                }
            }
            catch (DbException) when (!cancellationToken.IsCancellationRequested)
            {
                Record(feature, AnalyticalCoverage.Inaccessible, $"Snowflake {collection} metadata could not be read.");
                Record(AnalyticalFeature.DataTypes, AnalyticalCoverage.Partial, "Some semantic member types could not be read.");
            }
        }

        return new(objects.Values.ToArray(), [], coverage, diagnostics);

        void Record(AnalyticalFeature feature, AnalyticalCoverage status, string message, AnalyticalObjectId? id = null)
        {
            coverage[feature] = status;
            diagnostics.Add(new(feature, status, message, id));
        }
    }

    private static AnalyticalSemanticViewName ReadView(DbDataReader row)
        => new(row.GetString(0), row.GetString(1), row.GetString(2));

    private static AnalyticalObject ReadMember(DbDataReader row, AnalyticalObjectKind kind)
    {
        var view = ReadView(row);
        var name = row.GetString(4);
        var type = ReadText(row, 5);
        var scalar = type is null ? null : SnowflakeTypeDeclaration.Parse(type) as DubUrl.Schema.ScalarType;
        return new(view.ToMemberId(kind, name, ReadText(row, 3)), name, name)
        {
            Parent = view.ToObjectId(),
            DataType = type is null ? null : new(type, scalar?.Type, null, null, null)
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

internal sealed class SnowflakeAnalyticalDiscoveryAttribute : ProviderCapabilityAttribute
{
    public override object CreateCapability() => new AnalyticalDiscoveryCapability(new SnowflakeAnalyticalReader());
}
