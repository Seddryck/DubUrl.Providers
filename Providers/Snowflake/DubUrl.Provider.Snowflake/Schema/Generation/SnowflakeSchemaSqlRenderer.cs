using System.Globalization;
using System.Runtime.CompilerServices;
using DubUrl.Provider.Snowflake.Sql;
using DubUrl.Querying.Dialects;
using DubUrl.Schema;
using DubUrl.Schema.Renderers;

namespace DubUrl.Provider.Snowflake.Schema.Generation;

internal sealed class SnowflakeSchemaSqlRenderer : StandardSchemaSqlRenderer, IColumnDefaultSqlRenderer,
    IStructuredColumnSqlRenderer, ITableAnnotationSqlRenderer, IColumnAnnotationSqlRenderer, ITableTagSqlRenderer, IColumnTagSqlRenderer
{
    internal static SnowflakeSchemaSqlRenderer Default { get; } = new();

    // Keep normalized assignments with their commands so legacy annotations and tags can be checked together.
    private readonly ConditionalWeakTable<SchemaSqlCommand, TagAssignment> tagAssignments = new();

    public IReadOnlyList<SchemaSqlCommand> PlanTableAnnotations(IDialect dialect, DatabaseObjectName table,
        IReadOnlyDictionary<string, string> annotations)
        => PlanTableTags(dialect, table, annotations);

    public IReadOnlyList<SchemaSqlCommand> PlanColumnAnnotations(IDialect dialect, DatabaseObjectName table,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> annotations)
        => PlanColumnTags(dialect, table, annotations);

    public IReadOnlyList<SchemaSqlCommand> PlanTableTags(IDialect dialect, DatabaseObjectName table,
        IReadOnlyDictionary<string, string> tags)
    {
        if (tags.Count == 0) return [];
        var target = RenderObjectName(dialect, table.Catalog, table.Database, table.Schema, table.Name);
        return [PlanTags($"ALTER TABLE {target} SET TAG", table.ToString(), tags)];
    }

    public IReadOnlyList<SchemaSqlCommand> PlanColumnTags(IDialect dialect, DatabaseObjectName table,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> tags)
    {
        var target = RenderObjectName(dialect, table.Catalog, table.Database, table.Schema, table.Name);
        return tags.Where(column => column.Value.Count > 0).Select(column => PlanTags(
            $"ALTER TABLE {target} MODIFY COLUMN {RenderIdentifier(dialect, column.Key)} SET TAG",
            $"{table}.{column.Key}", column.Value)).ToArray();
    }

    private SchemaSqlCommand PlanTags(string prefix, string target, IReadOnlyDictionary<string, string> tags)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, value) in tags.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            if (value.EnumerateRunes().Count() > 256)
                throw new NotSupportedException($"Snowflake tag '{key}' cannot have a value longer than 256 characters.");
            if (!values.TryAdd(SnowflakeTableTags.RenderName(key), value))
                throw new NotSupportedException($"Snowflake tag '{key}' is already assigned on '{target}'.");
        }
        var assignment = new TagAssignment(prefix, values);
        var command = new SchemaSqlCommand(assignment.Render(values), SchemaSqlOperation.Comment, target);
        tagAssignments.Add(command, assignment);
        return command;
    }

    public override IReadOnlyList<SchemaSqlCommand> PlanCommands(IDialect dialect, IReadOnlyList<SchemaSqlCommand> statements)
    {
        var seen = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        var commands = new List<SchemaSqlCommand>(statements.Count);
        foreach (var command in statements)
        {
            if (!tagAssignments.TryGetValue(command, out var assignment))
            {
                commands.Add(command);
                continue;
            }

            if (seen.TryAdd(assignment.Prefix, new(assignment.Values, StringComparer.Ordinal)))
            {
                commands.Add(command);
                continue;
            }

            var previous = seen[assignment.Prefix];
            var remaining = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (name, value) in assignment.Values)
            {
                if (previous.TryAdd(name, value))
                    remaining.Add(name, value);
                else if (previous[name] != value)
                    throw new NotSupportedException($"Snowflake object '{command.ObjectName}' declares different values for tag '{name}' and its legacy annotation.");
            }
            if (remaining.Count != 0)
                commands.Add(command with { CommandText = assignment.Render(remaining) });
        }
        return base.PlanCommands(dialect, commands);
    }

    private sealed record TagAssignment(string Prefix, Dictionary<string, string> Values)
    {
        public string Render(IReadOnlyDictionary<string, string> values)
            => $"{Prefix} {string.Join(", ", values.Select(pair => $"{pair.Key} = {SnowflakeTableTags.Literal(pair.Value)}"))};";
    }

    public string? RenderStructuredType(IDialect dialect, StructuredColumnTypeContext context)
        => context.IsKey || context.Column.Generation is not null ? null : SnowflakeStructuredTypes.Render(context.Type);

    public ColumnDefaultPlan? PlanColumnDefault(IDialect dialect, ColumnDefaultContext context)
    {
        if (dialect is not SnowflakeDialect { UsesStandardTableDefaults: true }
            || context.Column.Type == System.Data.DbType.DateTimeOffset
            || context.Column.DefaultExpression is not { } expression)
            return null;

        var type = context.SqlType.ToUpperInvariant();
        var text = type.StartsWith("VARCHAR(", StringComparison.Ordinal) || type.StartsWith("CHAR(", StringComparison.Ordinal);
        var precision = expression.FractionalSecondsPrecision?.ToString(CultureInfo.InvariantCulture);
        var timestamp = $"CURRENT_TIMESTAMP({precision})";
        return expression.Kind switch
        {
            ColumnDefaultKind.CurrentTimestamp when type == "TIMESTAMP_NTZ" => new($"CAST({timestamp} AS TIMESTAMP_NTZ)"),
            ColumnDefaultKind.CurrentUtcTimestamp when type == "TIMESTAMP_NTZ"
                => new($"CAST(CONVERT_TIMEZONE('UTC', {timestamp}) AS TIMESTAMP_NTZ)"),
            ColumnDefaultKind.CurrentDate when type == "DATE" => new("CURRENT_DATE()"),
            ColumnDefaultKind.CurrentTime when type == "TIME" => new($"CURRENT_TIME({precision})"),
            ColumnDefaultKind.CurrentUser when text => new("CURRENT_USER()", 255, false, ColumnDefaultKind.SessionUser),
            ColumnDefaultKind.SessionUser when text => new("CURRENT_USER()", 255, false, ColumnDefaultKind.CurrentUser),
            ColumnDefaultKind.CurrentSchema when text => new("CURRENT_SCHEMA()", 255, true),
            ColumnDefaultKind.CurrentDatabase when text => new("CURRENT_DATABASE()", 255, true),
            ColumnDefaultKind.NewUuid when text && expression.Representation == UuidRepresentation.CanonicalText
                => new("UUID_STRING()", UuidSemantics: new(Version: 4)),
            ColumnDefaultKind.NextSequenceValue when expression.Sequence is { Catalog: null, Schema: not null } sequence
                && IsSequenceType(type) => new($"{SequenceName(sequence)}.NEXTVAL"),
            _ => null
        };
    }

    private static string SequenceName(DatabaseObjectName sequence)
        => string.Join('.', new[] { sequence.Database, sequence.Schema, sequence.Name }.OfType<string>()
            .Select(part => "\"" + part.Replace("\"", "\"\"", StringComparison.Ordinal) + "\""));

    private static bool IsSequenceType(string type)
        => type is "SMALLINT" or "INTEGER" or "BIGINT" or "DECIMAL" or "NUMBER" or "NUMERIC"
            || type.StartsWith("DECIMAL(", StringComparison.Ordinal) || type.StartsWith("NUMBER(", StringComparison.Ordinal);

    public override bool SupportsCommentRendering => true;

    public override string RenderIdentifier(IDialect dialect, string name)
        => SnowflakeStructuredTypes.QuoteIdentifier(name);

    public override string RenderObjectName(IDialect dialect, string? catalog, string? database, string? schema, string name)
    {
        RejectQualifier(catalog, "Catalog", dialect);
        return string.Join('.', new[] { database, schema, name }.OfType<string>()
            .Select(SnowflakeStructuredTypes.QuoteIdentifier));
    }

    public override string RenderComment(IDialect dialect, SchemaSqlObjectName table, string? column, string description)
        => base.RenderComment(dialect, table, column, description.Replace("\\", "\\\\"));
}
