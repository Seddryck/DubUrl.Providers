using System.Data;
using System.Data.Common;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using DubUrl.Discovery;
using DubUrl.Provider.SqlServer.Schema.Generation;
using DubUrl.Provider.SqlServer.Sql;
using DubUrl.Schema;
using DubUrl.Schema.Constraints;

namespace DubUrl.Provider.SqlServer.Discovery;

public sealed class SqlServerMetadataReader : CatalogSchemaMetadataReader, ISchemaMetadataReader,
    IUniqueConstraintMetadataReader, IStructuredColumnMetadataReader, IHierarchyMetadataReader, ISchemaTagMetadataReader,
    ISchemaSensitivityClassificationMetadataReader
{
    private readonly ConditionalWeakTable<MetadataKey, UniqueConstraintMetadata> nullPolicies = new();
    private readonly ConditionalWeakTable<MetadataColumn, StructuredColumnMetadata> structuredTypes = new();
    private readonly ConditionalWeakTable<MetadataTable, Hierarchy> hierarchies = new();
    protected override bool SupportsAnnotations => true;
    protected override bool SupportsColumnAnnotations => true;

    public Hierarchy? GetHierarchy(MetadataTable table)
        => hierarchies.TryGetValue(table, out var declaration) ? declaration : null;

    public new async Task<SchemaMetadata> ReadAsync(DbConnection connection, DiscoveryOptions options,
        CancellationToken cancellationToken = default)
    {
        var metadata = await base.ReadAsync(connection, options, cancellationToken).ConfigureAwait(false);
        metadata = await ReadTableAnnotationsAsync(connection, metadata, options, cancellationToken).ConfigureAwait(false);
        return await ReadColumnAnnotationsAsync(connection, metadata, options, cancellationToken).ConfigureAwait(false);
    }

    private async Task<SchemaMetadata> ReadTableAnnotationsAsync(DbConnection connection, SchemaMetadata metadata, DiscoveryOptions options,
        CancellationToken cancellationToken = default)
    {
        if (!options.Features.Contains(SchemaFeature.Annotations) || metadata.Tables.Count == 0)
            return metadata;

        List<CatalogRow> rows;
        try
        {
            rows = await QueryAsync(connection, AnnotationsSql, cancellationToken).ConfigureAwait(false);
        }
        catch (DbException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var coverage = metadata.Coverage.ToDictionary(pair => pair.Key, pair => pair.Value);
            coverage[SchemaFeature.Annotations] = MetadataCoverage.Inaccessible;
            return metadata with
            {
                Coverage = coverage,
                Diagnostics = [.. metadata.Diagnostics, new("SDI002", SchemaFeature.Annotations,
                    MetadataCoverage.Inaccessible, "SQL Server table extended properties could not be read.")]
            };
        }

        var properties = rows.ToLookup(Identity);
        var diagnostics = metadata.Diagnostics.ToList();
        var tables = new List<MetadataTable>(metadata.Tables.Count);
        foreach (var table in metadata.Tables)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var annotations = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var property in properties[table.Identity])
            {
                var name = property.Text("property_name")!;
                if (SqlServerHierarchy.IsHierarchyAnnotation(name) || SqlServerTags.IsReserved(name))
                    continue;
                var value = property.Text("property_value");
                if (TSqlSchemaSqlRenderer.IsAnnotationName(name)
                    && value is { Length: <= TSqlSchemaSqlRenderer.MaxExtendedPropertyValueLength })
                    annotations.Add(name, value);
                else
                    diagnostics.Add(new("SDI009", SchemaFeature.Annotations, MetadataCoverage.Unrepresentable,
                        $"SQL Server extended property '{name}' cannot be represented as a writable text annotation.", table.Identity));
            }
            var annotated = annotations.Count == 0 ? table : table with { Annotations = annotations };
            if (annotations.Count > 0 && GetHierarchy(table) is { } hierarchy)
                hierarchies.Add(annotated, hierarchy);
            tables.Add(annotated);
        }
        return metadata with { Tables = tables, Diagnostics = diagnostics };
    }

    private const string AnnotationsSql = """
        SELECT s.name AS schema_name,t.name AS table_name,ep.name AS property_name,
          CASE WHEN CONVERT(sysname,SQL_VARIANT_PROPERTY(ep.value,'BaseType')) IN ('char','varchar','nchar','nvarchar')
            THEN CONVERT(nvarchar(max),ep.value) END AS property_value
        FROM sys.extended_properties ep
        JOIN sys.tables t ON t.object_id=ep.major_id
        JOIN sys.schemas s ON s.schema_id=t.schema_id
        WHERE ep.class=1 AND ep.minor_id=0 AND ep.name<>N'MS_Description' AND t.is_ms_shipped=0
        """;

    private async Task<SchemaMetadata> ReadColumnAnnotationsAsync(DbConnection connection, SchemaMetadata metadata, DiscoveryOptions options,
        CancellationToken cancellationToken = default)
    {
        if (!options.Features.Contains(SchemaFeature.ColumnAnnotations) || metadata.Tables.Count == 0)
            return metadata;

        List<CatalogRow> rows;
        try
        {
            rows = await QueryAsync(connection, ColumnAnnotationsSql, cancellationToken).ConfigureAwait(false);
        }
        catch (DbException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var coverage = metadata.Coverage.ToDictionary();
            coverage[SchemaFeature.ColumnAnnotations] = MetadataCoverage.Inaccessible;
            return metadata with { Coverage = coverage, Diagnostics = [.. metadata.Diagnostics,
                new("SDI002", SchemaFeature.ColumnAnnotations, MetadataCoverage.Inaccessible,
                    "SQL Server column extended properties could not be read.")] };
        }

        var diagnostics = metadata.Diagnostics.ToList();
        var properties = rows.ToLookup(row => (Identity(row), row.Text("column_name")));
        var tables = new List<MetadataTable>(metadata.Tables.Count);
        foreach (var table in metadata.Tables)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var annotated = table with
            {
                Columns = table.Columns.Select(column => AddAnnotations(table.Identity, column,
                    properties[(table.Identity, column.Name)], diagnostics)).ToArray()
            };
            if (GetHierarchy(table) is { } hierarchy)
                hierarchies.Add(annotated, hierarchy);
            tables.Add(annotated);
        }
        return metadata with { Tables = tables, Diagnostics = diagnostics };
    }

    private MetadataColumn AddAnnotations(MetadataName table, MetadataColumn column, IEnumerable<CatalogRow> rows,
        List<DiscoveryDiagnostic> diagnostics)
    {
        var annotations = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var row in rows)
        {
            var name = row.Text("property_name")!;
            if (SqlServerTags.IsReserved(name))
                continue;
            var value = row.Text("property_value");
            if (TSqlSchemaSqlRenderer.IsAnnotationName(name)
                && value is { Length: <= TSqlSchemaSqlRenderer.MaxExtendedPropertyValueLength })
                annotations.Add(name, value);
            else
                diagnostics.Add(new("SDI009", SchemaFeature.ColumnAnnotations, MetadataCoverage.Unrepresentable,
                    $"SQL Server extended property '{name}' on column '{column.Name}' cannot be represented as writable text.", table));
        }
        if (annotations.Count == 0) return column;
        var annotated = column with { Annotations = annotations };
        if (structuredTypes.TryGetValue(column, out var type))
            structuredTypes.Add(annotated, type);
        return annotated;
    }

    private const string ColumnAnnotationsSql = """
        SELECT s.name AS schema_name,t.name AS table_name,c.name AS column_name,ep.name AS property_name,
          CASE WHEN CONVERT(sysname,SQL_VARIANT_PROPERTY(ep.value,'BaseType')) IN ('char','varchar','nchar','nvarchar')
            THEN CONVERT(nvarchar(max),ep.value) END AS property_value
        FROM sys.extended_properties ep
        JOIN sys.tables t ON t.object_id=ep.major_id
        JOIN sys.schemas s ON s.schema_id=t.schema_id
        JOIN sys.columns c ON c.object_id=ep.major_id AND c.column_id=ep.minor_id
        WHERE ep.class=1 AND ep.name<>N'MS_Description' AND t.is_ms_shipped=0
        """;

    private static readonly string TagsSql = $"""
        SELECT s.name AS schema_name,t.name AS table_name,c.name AS column_name,ep.name AS property_name,
          CASE WHEN CONVERT(sysname,SQL_VARIANT_PROPERTY(ep.value,'BaseType')) IN ('char','varchar','nchar','nvarchar')
            THEN CONVERT(nvarchar(max),ep.value) END AS property_value
        FROM sys.extended_properties ep
        JOIN sys.tables t ON t.object_id=ep.major_id
        JOIN sys.schemas s ON s.schema_id=t.schema_id
        LEFT JOIN sys.columns c ON c.object_id=ep.major_id AND c.column_id=ep.minor_id
        WHERE ep.class=1 AND (ep.minor_id=0 OR c.column_id IS NOT NULL) AND t.is_ms_shipped=0
          AND ep.name COLLATE Latin1_General_100_CI_AS LIKE N'{SqlServerTags.Prefix}%'
        """;

    public async Task<SchemaTagMetadata> ReadTagsAsync(DbConnection connection, DiscoveryOptions options,
        SchemaMetadata metadata, CancellationToken cancellationToken)
    {
        if (metadata.Tables.Count == 0)
            return new() { TableCoverage = MetadataCoverage.Available, ColumnCoverage = MetadataCoverage.Available };

        try
        {
            var rows = await QueryAsync(connection, TagsSql, cancellationToken).ConfigureAwait(false);
            var tables = metadata.Tables.ToDictionary(table => table.Identity);
            var scopedRows = rows.Where(row => SqlServerTags.IsReserved(row.Text("property_name")!)
                && tables.TryGetValue(Identity(row), out var table)
                && (row.Text("column_name") is not { } column || table.Columns.Any(item => item.Name == column)));
            var tableTags = new Dictionary<MetadataName, IReadOnlyDictionary<string, string>>();
            var columnTags = new Dictionary<(MetadataName, string), IReadOnlyDictionary<string, string>>();
            var tableCoverage = MetadataCoverage.Available;
            var columnCoverage = MetadataCoverage.Available;
            foreach (var group in scopedRows.GroupBy(row => (Table: Identity(row), Column: row.Text("column_name"))))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var tags = SqlServerTags.Read(group, out var complete);
                if (group.Key.Column is { } column)
                {
                    columnTags.Add((group.Key.Table, column), tags);
                    if (!complete) columnCoverage = MetadataCoverage.Unrepresentable;
                }
                else
                {
                    tableTags.Add(group.Key.Table, tags);
                    if (!complete) tableCoverage = MetadataCoverage.Unrepresentable;
                }
            }
            return new() { Tables = tableTags, Columns = columnTags, TableCoverage = tableCoverage, ColumnCoverage = columnCoverage };
        }
        catch (DbException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return new() { TableCoverage = MetadataCoverage.Inaccessible, ColumnCoverage = MetadataCoverage.Inaccessible };
        }
    }

    private const string ClassificationAccessSql = """
        SELECT CAST(CASE WHEN OBJECT_ID(N'sys.sensitivity_classifications', N'V') IS NULL THEN 0 ELSE 1 END AS bit) AS supported,
               HAS_PERMS_BY_NAME(DB_NAME(), 'DATABASE', 'VIEW ANY SENSITIVITY CLASSIFICATION') AS can_read
        """;

    private const string ClassificationsSql = """
        SELECT s.name AS schema_name, t.name AS table_name, c.name AS column_name,
            sc.label, sc.label_id, sc.information_type, sc.information_type_id, sc.rank
        FROM sys.sensitivity_classifications sc
        JOIN sys.tables t ON t.object_id = sc.major_id
        JOIN sys.schemas s ON s.schema_id = t.schema_id
        JOIN sys.columns c ON c.object_id = t.object_id AND c.column_id = sc.minor_id
        WHERE sc.class = 1 AND t.is_ms_shipped = 0
        """;

    public async Task<SchemaSensitivityClassificationMetadata> ReadSensitivityClassificationsAsync(DbConnection connection,
        DiscoveryOptions options, SchemaMetadata metadata, CancellationToken cancellationToken)
    {
        if (metadata.Tables.Count == 0)
            return new() { Coverage = MetadataCoverage.Available };

        try
        {
            var access = (await QueryAsync(connection, ClassificationAccessSql, cancellationToken).ConfigureAwait(false)).Single();
            if (access.Bool("supported") != true)
                return new() { Coverage = MetadataCoverage.Unsupported };
            if (access.Int("can_read") != 1)
                return new() { Coverage = MetadataCoverage.Inaccessible };

            var columns = metadata.Tables.SelectMany(table => table.Columns.Select(column => (table.Identity, column.Name))).ToHashSet();
            var rows = await QueryAsync(connection, ClassificationsSql, cancellationToken).ConfigureAwait(false);
            var classifications = new Dictionary<(MetadataName, string), ColumnSensitivityClassification>();
            var coverage = MetadataCoverage.Available;
            foreach (var row in rows)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (row.Text("column_name") is not { } column)
                    continue;
                var key = (Identity(row), column);
                if (!columns.Contains(key))
                    continue;
                if (ReadClassification(row) is { } classification && classifications.TryAdd(key, classification))
                    continue;
                coverage = MetadataCoverage.Unrepresentable;
            }
            return new() { Coverage = coverage, Columns = classifications };
        }
        catch (DbException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return new() { Coverage = MetadataCoverage.Inaccessible };
        }
    }

    private static ColumnSensitivityClassification? ReadClassification(CatalogRow row)
    {
        var label = row.Text("label");
        var labelId = row.Text("label_id");
        var informationType = row.Text("information_type");
        var informationTypeId = row.Text("information_type_id");
        var rankValue = row.Int("rank");
        SensitivityRank? rank = rankValue switch
        {
            0 => SensitivityRank.None,
            10 => SensitivityRank.Low,
            20 => SensitivityRank.Medium,
            30 => SensitivityRank.High,
            40 => SensitivityRank.Critical,
            _ => null
        };
        if ((rank is null && rankValue is not null)
            || (label is null && labelId is null && informationType is null && informationTypeId is null && rank is null))
            return null;
        return new(label, labelId, informationType, informationTypeId, rank);
    }

    public async Task<StructuredSchemaMetadata> ReadWithStructuredTypesAsync(DbConnection connection,
        DiscoveryOptions options, CancellationToken cancellationToken)
    {
        var metadata = await ReadAsync(connection, options, cancellationToken).ConfigureAwait(false);
        var types = new Dictionary<StructuredColumnIdentity, StructuredColumnMetadata>();
        foreach (var table in metadata.Tables)
        foreach (var column in table.Columns)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (structuredTypes.TryGetValue(column, out var type))
                types.Add(new(table.Identity, column.Name), type);
        }
        return new(metadata, types);
    }

    public UniqueConstraintMetadata GetUniqueConstraintMetadata(MetadataTable table, MetadataKey key)
        => nullPolicies.TryGetValue(key, out var policy) ? policy : new(UniqueNullPolicy.NullsNotDistinct);

    private const string NotNullTerm = @"\(*\s*\[(?<column>(?:[^\]]|\]\])+)\]\s+IS\s+NOT\s+NULL\s*\)*";
    private static readonly Regex AllNotNullFilter = new(
        @"\A\s*" + NotNullTerm + @"(?:\s+AND\s+" + NotNullTerm + @")*\s*\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    protected override MetadataTable MapTable(CatalogRow row, List<CatalogRow> columnRows, List<CatalogRow> keyRows,
        List<CatalogRow> indexRows, List<CatalogRow> checkRows, DiscoveryOptions options, Action<SchemaFeature, string> diagnose)
    {
        var table = MapWithUniqueConstraints(row, columnRows, keyRows, indexRows, checkRows, options, diagnose);
        if (SqlServerHierarchy.DecodeDeclaration(row.Text("hierarchy_declaration")) is { } declaration
            && table.Columns.Any(column => column.Name == declaration.NodeKey)
            && table.Columns.Any(column => column.Name == SqlServerHierarchy.PathColumn && column.NativeType == SqlServerHierarchy.TypeName))
            hierarchies.Add(table, declaration);
        return table;
    }

    private MetadataTable MapWithUniqueConstraints(CatalogRow row, List<CatalogRow> columnRows, List<CatalogRow> keyRows,
        List<CatalogRow> indexRows, List<CatalogRow> checkRows, DiscoveryOptions options, Action<SchemaFeature, string> diagnose)
    {
        if (!options.Features.Contains(SchemaFeature.UniqueConstraints))
            return base.MapTable(row, columnRows, keyRows, indexRows, checkRows, options, diagnose);

        bool SameTable(CatalogRow part) => part.Text("schema_name") == row.Text("schema_name")
            && part.Text("table_name") == row.Text("table_name");

        // A filtered index is a portable UNIQUE declaration only if its filter covers exactly the all-nonnull tuples.
        var promoted = keyRows.Where(key => SameTable(key) && key.Text("kind") == "FILTERED UNIQUE")
            .GroupBy(key => key.Text("key_name"), StringComparer.Ordinal)
            .Where(MatchesAllNotNullFilter).ToArray();
        if (promoted.Length == 0)
            return base.MapTable(row, columnRows, keyRows, indexRows, checkRows, options, diagnose);

        var names = promoted.Select(group => group.Key).ToHashSet(StringComparer.Ordinal);
        var keys = keyRows.Concat(promoted.SelectMany(group => group.Select(key => key.With(("kind", "UNIQUE"))))).ToList();
        var indexes = indexRows.Where(index => !SameTable(index) || !names.Contains(index.Text("index_name"))).ToList();
        var table = base.MapTable(row, columnRows, keys, indexes, checkRows, options, diagnose);
        foreach (var key in table.UniqueConstraints.Where(key => names.Contains(key.Name)))
            nullPolicies.Add(key, new(UniqueNullPolicy.NullsDistinct));
        return table;
    }

    private static bool MatchesAllNotNullFilter(IGrouping<string?, CatalogRow> key)
    {
        var filter = key.First().Text("filter_definition");
        if (filter is null)
            return false;
        var match = AllNotNullFilter.Match(filter);
        return match.Success && match.Groups["column"].Captures
            .Select(capture => capture.Value.Replace("]]", "]", StringComparison.Ordinal))
            .ToHashSet(StringComparer.Ordinal).SetEquals(key.Select(part => part.Text("column_name")!));
    }

    protected override MetadataColumn MapCatalogColumn(CatalogRow row, DiscoveryOptions options,
        Action<SchemaFeature, string> diagnose)
    {
        if (DecodeStructuredType(row) is { } structured)
        {
            var mapped = base.MapCatalogColumn(row.With(("structured", true), ("length", null)), options, diagnose);
            structuredTypes.Add(mapped, structured);
            return mapped;
        }

        if (IsBuiltInHierarchyId(row) && options.Features.Contains(SchemaFeature.Generation)
            && row.Text("generation_expression") is { } definition
            && SqlServerHierarchy.DecodeParentExpression(definition) is { } ancestor)
        {
            return base.MapCatalogColumn(row.With(("generation_expression", null)), options, diagnose) with
            {
                Generation = new(Expression: ancestor, Stored: row.Bool("stored") ?? true)
            };
        }

        if (!options.Features.Contains(SchemaFeature.Defaults))
            return base.MapCatalogColumn(row, options, diagnose);

        var type = row.Text("type_name");
        var sql = row.Text("default_expression")?.Trim().ToUpperInvariant();
        var expression = (type, sql) switch
        {
            ("nvarchar" or "nchar", "(USER_NAME())" or "(CURRENT_USER)") => ColumnDefaultExpression.CurrentUser,
            ("nvarchar" or "nchar", "(ORIGINAL_LOGIN())") => ColumnDefaultExpression.SessionUser,
            ("nvarchar" or "nchar", "(SCHEMA_NAME())") => ColumnDefaultExpression.CurrentSchema,
            ("nvarchar" or "nchar", "(DB_NAME())") => ColumnDefaultExpression.CurrentDatabase,
            ("uniqueidentifier", "(NEWID())") => ColumnDefaultExpression.NewUuid(UuidRepresentation.Native),
            ("datetime2", "(SYSDATETIME())") when row.Int("scale") == 7 => ColumnDefaultExpression.CurrentTimestamp(),
            ("datetimeoffset", "(SYSDATETIMEOFFSET())") when row.Int("scale") == 7 => ColumnDefaultExpression.CurrentTimestamp(),
            ("datetime2", "(SYSUTCDATETIME())") when row.Int("scale") == 7 => ColumnDefaultExpression.CurrentUtcTimestamp(),
            ("datetimeoffset", "(TODATETIMEOFFSET(SYSUTCDATETIME(),'+00:00'))") when row.Int("scale") == 7
                => ColumnDefaultExpression.CurrentUtcTimestamp(),
            ("date", "(CONVERT([DATE],SYSDATETIME()))") => ColumnDefaultExpression.CurrentDate,
            ("time", "(CONVERT([TIME],SYSDATETIME()))") when row.Int("scale") == 7 => ColumnDefaultExpression.CurrentTime(),
            _ => null
        };
        if (expression is null && type is "tinyint" or "smallint" or "int" or "bigint" or "decimal" or "numeric"
            && row.Int("sequence_count") == 1 && row.Text("sequence_name") is { } name && row.Text("sequence_schema") is { } schema)
        {
            static string Quote(string part) => "[" + part.Replace("]", "]]", StringComparison.Ordinal) + "]";
            var qualified = $"{Quote(schema)}.{Quote(name)}";
            var database = row.Text("sequence_database");
            if (string.Equals(sql, $"(NEXT VALUE FOR {qualified})", StringComparison.OrdinalIgnoreCase))
                expression = ColumnDefaultExpression.NextSequenceValue(new(name, schema));
            else if (database is not null && string.Equals(sql, $"(NEXT VALUE FOR {Quote(database)}.{qualified})", StringComparison.OrdinalIgnoreCase))
                expression = ColumnDefaultExpression.NextSequenceValue(new(name, schema, database));
        }
        return expression is null ? base.MapCatalogColumn(row, options, diagnose)
            : base.MapCatalogColumn(row.With(("default_expression", null)), options, diagnose) with { Default = expression };
    }

    protected override MetadataColumn MapColumn(CatalogRow row)
    {
        var column = base.MapColumn(row);
        if (row.Bool("structured") == true)
            return column with { Type = DbType.Object, Length = null, Precision = null, Scale = null };
        if (IsBuiltInHierarchyId(row))
        {
            return column with
            {
                Type = DbType.Object,
                NativeType = SqlServerHierarchy.TypeName,
                NativeDialect = typeof(TSqlDialect),
                Length = null,
                Precision = null,
                Scale = null
            };
        }
        return row.Text("type_name") is "timestamp" or "rowversion" ? column with { Type = System.Data.DbType.Binary, Length = 8 } : column;
    }

    private static bool IsBuiltInHierarchyId(CatalogRow row)
        => row.Bool("user_defined") == false
            && string.Equals(row.Text("type_name"), SqlServerHierarchy.TypeName, StringComparison.OrdinalIgnoreCase);

    internal static StructuredColumnMetadata? DecodeStructuredType(CatalogRow row)
    {
        if (row.Bool("user_defined") != false)
            return null;

        var dimensions = row.Int("vector_dimensions");
        return row.Text("type_name") switch
        {
            "json" => new(new(new JsonType(), StructuredStorage.Json), MetadataCoverage.Available),
            "vector" when row.Int("vector_base_type") == 0
                && dimensions is > 0 and <= TSqlSchemaSqlRenderer.MaxVectorDimensions
                => new(new(new VectorType(DbType.Single, dimensions.Value), StructuredStorage.Native), MetadataCoverage.Available),
            "vector" => new(null, MetadataCoverage.Unrepresentable),
            _ => null
        };
    }

    protected override Task<List<CatalogRow>> ReadCatalogRowsAsync(DbConnection connection, string sql,
        DiscoveryOptions options, CancellationToken cancellationToken)
    {
        if (sql == ColumnsSql && Version.TryParse(connection.ServerVersion, out var version)
            && version.Major >= TSqlSchemaSqlRenderer.NativeStructuredVersion)
            sql = VectorColumnsSql;
        return base.ReadCatalogRowsAsync(connection, sql, options, cancellationToken);
    }

    protected override string TablesSql => $"""
        SELECT s.name AS schema_name,t.name AS table_name,CONVERT(nvarchar(max),ep.value) AS comment,
          CONVERT(nvarchar(max),h.value) AS hierarchy_declaration
        FROM sys.tables t JOIN sys.schemas s ON s.schema_id=t.schema_id
        LEFT JOIN sys.extended_properties ep ON ep.major_id=t.object_id AND ep.minor_id=0 AND ep.name='MS_Description' AND ep.class=1
        LEFT JOIN sys.extended_properties h ON h.major_id=t.object_id AND h.minor_id=0 AND h.name=N'{SqlServerHierarchy.Annotation}' AND h.class=1
        WHERE t.is_ms_shipped=0
        """;
    protected override string ColumnsSql { get; } = ColumnQuery("");
    private static readonly string VectorColumnsSql = ColumnQuery("c.vector_dimensions,c.vector_base_type,");

    private static string ColumnQuery(string vectorColumns) => $$"""
        SELECT s.name AS schema_name,t.name AS table_name,c.name AS column_name,c.column_id AS ordinal,
          ty.name AS type_name,ty.is_user_defined AS user_defined,c.is_nullable AS nullable,{{vectorColumns}}
          CASE
            WHEN ty.is_user_defined=1 THEN QUOTENAME(SCHEMA_NAME(ty.schema_id)) + '.' + QUOTENAME(ty.name)
            WHEN ty.name IN ('binary','varbinary','char','varchar','nchar','nvarchar')
              THEN CONCAT(ty.name,'(',CASE WHEN c.max_length=-1 THEN 'max'
                WHEN ty.name IN ('nchar','nvarchar') THEN CONVERT(varchar(5),c.max_length/2)
                ELSE CONVERT(varchar(5),c.max_length) END,')')
            WHEN ty.name IN ('decimal','numeric') THEN CONCAT(ty.name,'(',c.precision,',',c.scale,')')
            WHEN ty.name IN ('datetime2','datetimeoffset','time') THEN CONCAT(ty.name,'(',c.scale,')')
            ELSE ty.name
          END AS native_type_declaration,
          CASE WHEN ty.name IN ('nvarchar','nchar') AND c.max_length>0 THEN c.max_length/2 ELSE c.max_length END AS length,
          c.precision,c.scale,dc.name AS default_name,dc.definition AS default_expression,
          CONVERT(bigint,ic.seed_value) AS identity_seed,CONVERT(bigint,ic.increment_value) AS identity_increment,
          cc.definition AS generation_expression,cc.is_persisted AS stored,CONVERT(nvarchar(max),ep.value) AS comment,
          seq.sequence_name,seq.sequence_schema,seq.sequence_count,DB_NAME() AS sequence_database
        FROM sys.tables t JOIN sys.schemas s ON s.schema_id=t.schema_id
        JOIN sys.columns c ON c.object_id=t.object_id JOIN sys.types ty ON ty.user_type_id=c.user_type_id
        LEFT JOIN sys.default_constraints dc ON dc.object_id=c.default_object_id
        LEFT JOIN sys.identity_columns ic ON ic.object_id=t.object_id AND ic.column_id=c.column_id
        OUTER APPLY (
          SELECT MIN(q.name) AS sequence_name,MIN(SCHEMA_NAME(q.schema_id)) AS sequence_schema,COUNT(*) AS sequence_count
          FROM sys.sql_expression_dependencies d JOIN sys.objects q ON q.object_id=d.referenced_id AND q.type='SO'
          WHERE d.referencing_id=dc.object_id
        ) seq
        LEFT JOIN sys.computed_columns cc ON cc.object_id=t.object_id AND cc.column_id=c.column_id
        LEFT JOIN sys.extended_properties ep ON ep.major_id=t.object_id AND ep.minor_id=c.column_id AND ep.name='MS_Description' AND ep.class=1
        WHERE t.is_ms_shipped=0
        """;
    protected override string KeysSql => """
        SELECT s.name AS schema_name,t.name AS table_name,k.name AS key_name,
          CASE k.type WHEN 'PK' THEN 'PRIMARY KEY' ELSE 'UNIQUE' END AS kind,
          ic.key_ordinal AS ordinal,c.name AS column_name,
          CAST(NULL AS nvarchar(128)) AS target_schema,CAST(NULL AS nvarchar(128)) AS target_table,CAST(NULL AS nvarchar(128)) AS target_column,
          CAST(NULL AS nvarchar(max)) AS filter_definition
        FROM sys.key_constraints k JOIN sys.tables t ON t.object_id=k.parent_object_id
        JOIN sys.schemas s ON s.schema_id=t.schema_id
        JOIN sys.index_columns ic ON ic.object_id=t.object_id AND ic.index_id=k.unique_index_id
        JOIN sys.columns c ON c.object_id=t.object_id AND c.column_id=ic.column_id
        WHERE t.is_ms_shipped=0 AND ic.key_ordinal>0
        UNION ALL
        SELECT s.name,t.name,f.name,'FOREIGN KEY',fc.constraint_column_id,c.name,ts.name,tt.name,tc.name,NULL
        FROM sys.foreign_keys f JOIN sys.tables t ON t.object_id=f.parent_object_id
        JOIN sys.schemas s ON s.schema_id=t.schema_id JOIN sys.foreign_key_columns fc ON fc.constraint_object_id=f.object_id
        JOIN sys.columns c ON c.object_id=t.object_id AND c.column_id=fc.parent_column_id
        JOIN sys.tables tt ON tt.object_id=f.referenced_object_id JOIN sys.schemas ts ON ts.schema_id=tt.schema_id
        JOIN sys.columns tc ON tc.object_id=tt.object_id AND tc.column_id=fc.referenced_column_id
        WHERE t.is_ms_shipped=0
        UNION ALL
        SELECT s.name,t.name,i.name,'FILTERED UNIQUE',ic.key_ordinal,c.name,NULL,NULL,NULL,i.filter_definition
        FROM sys.indexes i JOIN sys.tables t ON t.object_id=i.object_id
        JOIN sys.schemas s ON s.schema_id=t.schema_id
        JOIN sys.index_columns ic ON ic.object_id=i.object_id AND ic.index_id=i.index_id
        JOIN sys.columns c ON c.object_id=t.object_id AND c.column_id=ic.column_id
        WHERE t.is_ms_shipped=0 AND i.type=2 AND i.is_unique=1 AND i.has_filter=1
          AND i.is_disabled=0 AND i.is_hypothetical=0 AND ic.key_ordinal>0
          AND NOT EXISTS (SELECT 1 FROM sys.index_columns x WHERE x.object_id=i.object_id AND x.index_id=i.index_id
            AND (x.is_included_column=1 OR x.is_descending_key=1 OR x.partition_ordinal>0))
        """;
    protected override string IndexesSql => """
        SELECT s.name AS schema_name,t.name AS table_name,i.name AS index_name,i.is_unique AS unique_index,
          ic.key_ordinal AS ordinal,c.name AS column_name,ic.is_descending_key AS descending,
          i.type_desc AS index_kind,i.filter_definition,
          CASE WHEN ic.is_included_column=1 THEN QUOTENAME(c.name) END AS included_column,
          CASE WHEN i.has_filter=1 OR i.type NOT IN (1,2) OR EXISTS
            (SELECT 1 FROM sys.index_columns x WHERE x.object_id=i.object_id AND x.index_id=i.index_id AND x.is_included_column=1)
            THEN 1 ELSE 0 END AS unsupported
        FROM sys.indexes i JOIN sys.tables t ON t.object_id=i.object_id JOIN sys.schemas s ON s.schema_id=t.schema_id
        JOIN sys.index_columns ic ON ic.object_id=t.object_id AND ic.index_id=i.index_id
        JOIN sys.columns c ON c.object_id=t.object_id AND c.column_id=ic.column_id
        WHERE t.is_ms_shipped=0 AND i.is_primary_key=0 AND i.is_unique_constraint=0 AND i.index_id>0
        """;
    protected override string ChecksSql => """
        SELECT s.name AS schema_name,t.name AS table_name,c.name AS check_name,c.definition AS expression
        FROM sys.check_constraints c JOIN sys.tables t ON t.object_id=c.parent_object_id
        JOIN sys.schemas s ON s.schema_id=t.schema_id WHERE t.is_ms_shipped=0
        """;
    protected override string ViewsSql => """
        SELECT s.name AS schema_name,v.name AS table_name,m.definition,c.name AS column_name,
          c.column_id AS ordinal,ty.name AS type_name,ty.is_user_defined AS user_defined,c.is_nullable AS nullable
        FROM sys.views v JOIN sys.schemas s ON s.schema_id=v.schema_id
        LEFT JOIN sys.sql_modules m ON m.object_id=v.object_id
        LEFT JOIN sys.columns c ON c.object_id=v.object_id LEFT JOIN sys.types ty ON ty.user_type_id=c.user_type_id
        WHERE v.is_ms_shipped=0
        """;
}
