using System.Data;
using System.Data.Common;
using System.Globalization;
using DubUrl.Discovery;

namespace DubUrl.Provider.Quixote.Discovery;

/// <summary>Reads Quixote's ADBC catalog inventory from a borrowed open connection.</summary>
public sealed class QuixoteMetadataReader : ISchemaMetadataReader
{
    public IReadOnlyDictionary<SchemaFeature, MetadataCoverage> Capabilities { get; } =
        Enum.GetValues<SchemaFeature>().ToDictionary(feature => feature,
            feature => feature is SchemaFeature.Tables or SchemaFeature.Columns or SchemaFeature.Views
                ? MetadataCoverage.Available : MetadataCoverage.Unsupported);

    public Task<SchemaMetadata> ReadAsync(DbConnection connection, DiscoveryOptions options,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var coverage = Capabilities.ToDictionary(pair => pair.Key, pair => pair.Value);
        var diagnostics = new List<DiscoveryDiagnostic>();
        foreach (var feature in options.Features.Where(feature => coverage[feature] == MetadataCoverage.Unsupported))
            diagnostics.Add(new("SDI002", feature, MetadataCoverage.Unsupported,
                "Quixote's ADBC metadata does not expose this feature."));

        using var tables = ReadCollection(connection, "Tables", coverage, diagnostics,
            cancellationToken, SchemaFeature.Tables, SchemaFeature.Views);
        using var columns = ReadCollection(connection, "Columns", coverage, diagnostics,
            cancellationToken, SchemaFeature.Columns);
        var inventory = columns?.Rows.Cast<DataRow>().ToLookup(Identity);
        var result = new List<MetadataTable>();
        var views = new List<MetadataView>();
        foreach (var row in tables?.Rows.Cast<DataRow>() ?? [])
        {
            cancellationToken.ThrowIfCancellationRequested();
            var identity = Identity(row);
            if (!Matches(identity, options))
                continue;
            var members = (inventory?[identity] ?? []).OrderBy(column => Convert.ToInt32(column["ORDINAL_POSITION"], CultureInfo.InvariantCulture))
                .Select(column => MapColumn(column, identity, diagnostics)).ToArray();
            switch (Text(row, "TABLE_TYPE"))
            {
                case "table":
                    result.Add(new(identity, members));
                    break;
                case "view" when options.Features.Contains(SchemaFeature.Views):
                    views.Add(new(identity, members));
                    diagnostics.Add(new("SDI008", SchemaFeature.Views, MetadataCoverage.Unrepresentable,
                        "ADBC exposes the view columns but not its SQL definition.", identity));
                    break;
            }
        }
        return Task.FromResult(new SchemaMetadata(result, coverage, diagnostics) { Views = views });
    }

    private static DataTable? ReadCollection(DbConnection connection, string collection,
        Dictionary<SchemaFeature, MetadataCoverage> coverage, List<DiscoveryDiagnostic> diagnostics,
        CancellationToken cancellationToken, params SchemaFeature[] features)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            var table = connection.GetSchema(collection);
            if (cancellationToken.IsCancellationRequested)
            {
                table.Dispose();
                cancellationToken.ThrowIfCancellationRequested();
            }
            return table;
        }
        catch (Exception exception) when (exception is DbException or NotSupportedException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var feature in features)
            {
                var status = exception is NotSupportedException ? MetadataCoverage.Unsupported : MetadataCoverage.Inaccessible;
                coverage[feature] = status;
                diagnostics.Add(new("SDI002", feature, status, $"Quixote's ADBC {collection} metadata is unavailable."));
            }
            return null;
        }
    }

    private static MetadataName Identity(DataRow row)
        => new(Text(row, "TABLE_NAME")!, Text(row, "TABLE_SCHEMA"), Catalog: Text(row, "TABLE_CATALOG"));

    private static bool Matches(MetadataName name, DiscoveryOptions options)
        => (options.Catalogs.Count == 0 || options.Catalogs.Contains(name.Catalog))
        && (options.Databases.Count == 0 || options.Databases.Contains(name.Database))
        && (options.Schemas.Count == 0 || options.Schemas.Contains(name.Schema))
        && (options.Tables.Count == 0 || options.Tables.Any(table => table.Name == name.Name
            && (table.Schema is null || table.Schema == name.Schema)
            && (table.Database is null || table.Database == name.Database)
            && (table.Catalog is null || table.Catalog == name.Catalog)));

    private static MetadataColumn MapColumn(DataRow row, MetadataName identity, List<DiscoveryDiagnostic> diagnostics)
    {
        var native = Text(row, "DATA_TYPE")!;
        var name = Text(row, "COLUMN_NAME")!;
        var type = native.Split('(')[0] switch
        {
            "bool" => DbType.Boolean,
            "int8" => DbType.SByte,
            "int16" => DbType.Int16,
            "int32" => DbType.Int32,
            "int64" => DbType.Int64,
            "uint8" => DbType.Byte,
            "uint16" => DbType.UInt16,
            "uint32" => DbType.UInt32,
            "uint64" => DbType.UInt64,
            "float" => DbType.Single,
            "double" => DbType.Double,
            "decimal128" or "decimal256" => DbType.Decimal,
            "utf8" or "large_utf8" => DbType.String,
            "binary" or "large_binary" or "fixed_size_binary" => DbType.Binary,
            "date32" or "date64" => DbType.Date,
            "time32" or "time64" => DbType.Time,
            "timestamp" when native.Contains(',') => DbType.DateTimeOffset,
            "timestamp" => DbType.DateTime2,
            _ => (DbType?)null
        };
        byte? precision = null;
        byte? scale = null;
        if (type == DbType.Decimal)
        {
            var parts = native[(native.IndexOf('(') + 1)..].TrimEnd(')').Split(',', StringSplitOptions.TrimEntries);
            if (parts.Length == 2 && byte.TryParse(parts[0], out var p) && byte.TryParse(parts[1], out var s))
                (precision, scale) = (p, s);
        }
        if (type is null)
            diagnostics.Add(new("SDI009", SchemaFeature.Columns, MetadataCoverage.Unrepresentable,
                "The Arrow column type has no portable schema type.", identity) { Member = name, NativeDefinition = native });

        return new(name, Convert.ToInt32(row["ORDINAL_POSITION"], CultureInfo.InvariantCulture), type,
            Text(row, "IS_NULLABLE") switch { "YES" => true, "NO" => false, _ => null })
        { NativeType = native, Precision = precision, Scale = scale };
    }

    private static string? Text(DataRow row, string column)
        => row.IsNull(column) ? null : Convert.ToString(row[column], CultureInfo.InvariantCulture);
}
