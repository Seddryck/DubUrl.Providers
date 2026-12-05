using System.Data;
using System.Globalization;
using System.Text;
using DubUrl.Querying.Dialects;
using DubUrl.Schema;
using DubUrl.Schema.Constraints;
using DubUrl.Schema.Renderers;
using ForeignKeyConstraint = DubUrl.Schema.Constraints.ForeignKeyConstraint;
using SchemaModel = DubUrl.Schema.Schema;

namespace DubUrl.Provider.PostgreSql.Schema.Generation;

internal static class PostgreSqlRangePartitions
{
    private static readonly Encoding Utf8 = new UTF8Encoding(false, true);

    internal static PartitionCommandPlan Plan(PartitionPlanningContext context)
    {
        try
        {
            ValidateNames(context);
            var columns = ResolveKeys(context);
            var ranges = ReadRanges(context.Layout, columns);
            ValidateKeysAndReferences(context);
            ValidateSupportObjects(context);

            if (context.Operation == PartitionOperation.Drop)
            {
                ValidateDropDependencies(context);
                // PostgreSQL drops attached children with the parent. A same-named table
                // elsewhere in the catalog must not become a separate drop target.
                return new([new(context.DefaultTableCommand,
                    [context.Table.Identity, .. context.Layout.Partitions.Select(partition => partition.Identity)])]);
            }

            return new(CreateCommands(context, ranges));
        }
        catch (ArgumentException exception)
        {
            return PartitionCommandPlan.Unsupported(exception.Message);
        }
    }

    private static void ValidateNames(PartitionPlanningContext context)
    {
        ValidateQualifiedName(context.Table.Identity);
        foreach (var child in context.Layout.Partitions)
            ValidateQualifiedName(child.Identity);
        foreach (var key in context.Layout.Keys)
            ValidateIdentifier(key);
    }

    private static void ValidateQualifiedName(DatabaseObjectName identity)
    {
        if (identity is not { Schema: { } schema, Catalog: null, Database: null })
            throw new ArgumentException("PostgreSQL partition relations and support objects require an explicit schema and a local name.");
        ValidateIdentifier(schema);
        ValidateIdentifier(identity.Name);
    }

    private static void ValidateIdentifier(string identifier)
    {
        if (identifier.Contains('\0') || Utf8.GetByteCount(identifier) > 63)
            throw new ArgumentException("PostgreSQL partition identifiers cannot contain NUL or exceed 63 UTF-8 bytes.");
    }

    private static Column[] ResolveKeys(PartitionPlanningContext context)
    {
        if (context.Layout.Keys.Length > 32)
            throw new ArgumentException("PostgreSQL range partitioning supports at most 32 partition key columns.");

        var columns = context.Layout.Keys.Select(key => context.Table.Columns[key]).ToArray();
        if (columns.Any(column => column.NativeType is not null || column.StructuredType is not null
            || column.Generation is GeneratedColumnGeneration
            || column.Type is not (DbType.Int16 or DbType.Int32 or DbType.Int64 or DbType.Date)))
            throw new ArgumentException("Qualified PostgreSQL range keys require ordinary signed integer or DATE columns.");
        return columns;
    }

    private static Dictionary<DatabaseObjectName, Range> ReadRanges(PartitionLayout layout, Column[] columns)
    {
        var ranges = new Dictionary<DatabaseObjectName, Range>();
        foreach (var child in layout.Partitions)
        {
            if (child.Bounds is RangePartitionBounds range)
                ranges.Add(child.Identity, ReadRange(child.Identity, range, columns));
        }

        Range? previous = null;
        foreach (var range in ranges.Values.OrderBy(range => range.Lower, Comparer<Endpoint[]>.Create(Compare)))
        {
            if (previous is not null && Compare(previous.Upper, range.Lower) > 0)
                throw new ArgumentException("PostgreSQL range partitions cannot overlap.");
            previous = range;
        }

        return ranges;
    }

    private static Range ReadRange(DatabaseObjectName identity, RangePartitionBounds range, Column[] columns)
    {
        if (!range.LowerInclusive || range.UpperInclusive)
            throw new ArgumentException($"Range '{identity}' must have an inclusive lower bound and an exclusive upper bound.");

        var lower = ReadTuple(range.Lower, columns);
        var upper = ReadTuple(range.Upper, columns);
        if (Compare(lower, upper) >= 0)
            throw new ArgumentException($"Range '{identity}' must have a lower bound strictly below its upper bound.");
        return new(lower, upper);
    }

    private static Endpoint[] ReadTuple(PartitionTuple tuple, Column[] columns)
    {
        var values = tuple.Values;
        var endpoints = new Endpoint[columns.Length];
        var infinity = 0;
        for (var index = 0; index < endpoints.Length; index++)
        {
            var endpoint = ReadEndpoint(values[index], columns[index]);
            if (infinity != 0 && endpoint.Infinity != infinity)
                throw new ArgumentException("After MINVALUE or MAXVALUE, every later component must use the same marker.");
            infinity = endpoint.Infinity;
            endpoints[index] = endpoint;
        }
        return endpoints;
    }

    private static Endpoint ReadEndpoint(object? value, Column column)
    {
        if (value is PartitionInfinity.Minimum) return new(-1, 0, "MINVALUE");
        if (value is PartitionInfinity.Maximum) return new(1, 0, "MAXVALUE");
        if (column.Type == DbType.Date && value is DateTime date && date.TimeOfDay == TimeSpan.Zero)
            return new(0, date.Ticks, $"DATE '{date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}'");
        if (column.Type != DbType.Date && value is short or int or long)
        {
            var number = Convert.ToInt64(value, CultureInfo.InvariantCulture);
            if (Fits(column.Type, number))
                return new(0, number, number.ToString(CultureInfo.InvariantCulture));
        }

        throw new ArgumentException($"A range bound for '{column.Name}' must fit its signed integer type or be a midnight DATE value.");
    }

    private static bool Fits(DbType type, long value) => type switch
    {
        DbType.Int16 => value is >= short.MinValue and <= short.MaxValue,
        DbType.Int32 => value is >= int.MinValue and <= int.MaxValue,
        DbType.Int64 => true,
        _ => false
    };

    private static int Compare(Endpoint[] left, Endpoint[] right)
    {
        for (var index = 0; index < left.Length; index++)
        {
            var comparison = left[index].Infinity.CompareTo(right[index].Infinity);
            if (comparison == 0)
                comparison = left[index].Value.CompareTo(right[index].Value);
            if (comparison != 0)
                return comparison;
        }
        return 0;
    }

    private static void ValidateKeysAndReferences(PartitionPlanningContext context)
    {
        var partitionKeys = context.Layout.Keys.ToHashSet(StringComparer.Ordinal);
        var uniqueKeys = ConstraintKeys(context.Table).Concat(UniqueIndexKeys(context.Schema, context.Table));
        if (uniqueKeys.Any(key => !partitionKeys.IsSubsetOf(key)))
            throw new ArgumentException("Every PostgreSQL primary key, UNIQUE constraint and unique index must include all partition columns.");

        foreach (var source in context.Schema.Tables.Values)
        foreach (var key in source.Constraints.OfType<ForeignKeyConstraint>())
        {
            if (source.Identity != context.Table.Identity && key.TargetTable != context.Table.Identity)
                continue;

            var target = context.Schema.Tables.GetValueOrDefault(key.TargetTable.Key)
                ?? context.Schema.ExternalTables[key.TargetTable.Key];
            var referenced = key.TargetColumns.ToHashSet(StringComparer.Ordinal);
            // Ordinary CREATE INDEX commands run after foreign keys in the shared plan.
            if (!ConstraintKeys(target).Any(referenced.SetEquals))
                throw new ArgumentException($"Foreign key '{key.Name}' must reference a declared primary or unique constraint on '{target.Identity}'.");
        }
    }

    private static IEnumerable<IEnumerable<string>> ConstraintKeys(Table table)
    {
        if (table.Constraints.Get<PrimaryKeyConstraint>() is { } primary)
            yield return primary.Columns.Keys;
        foreach (var unique in table.Constraints.OfType<UniquenessConstraint>())
            yield return unique.Columns.Select(column => column.Name);
        foreach (var column in table.Columns.Values)
        {
            if (column.Constraints.Get<PrimaryKeyConstraint>() is not null || column.Constraints.Get<UniquenessConstraint>() is not null)
                yield return [column.Name];
        }
    }

    private static IEnumerable<IEnumerable<string>> UniqueIndexKeys(SchemaModel schema, Table table)
        => schema.Indexes.Values.Where(index => index.TableIdentity == table.Identity && index.IsUnique)
            .Select(index => index.Columns.Keys);

    private static void ValidateDropDependencies(PartitionPlanningContext context)
    {
        var visited = new HashSet<DatabaseObjectName>();
        var inProgress = new HashSet<DatabaseObjectName>();
        foreach (var table in context.Schema.Tables.Values)
            Visit(table);

        void Visit(Table table)
        {
            if (!inProgress.Add(table.Identity))
                throw new ArgumentException("PostgreSQL partition drop requires acyclic foreign-key dependencies among modeled tables.");
            if (visited.Add(table.Identity))
            {
                foreach (var key in table.Constraints.OfType<ForeignKeyConstraint>().Where(key => key.TargetTable != table.Identity))
                {
                    if (context.Schema.Tables.TryGetValue(key.TargetTable.Key, out var target))
                        Visit(target);
                }
            }
            inProgress.Remove(table.Identity);
        }
    }

    private static void ValidateSupportObjects(PartitionPlanningContext context)
    {
        var sequences = context.Table.Columns.Values.Select(column => column.DefaultExpression?.Sequence).ToHashSet();
        foreach (var support in context.Layout.SupportObjects)
        {
            ValidateQualifiedName(support.Identity);
            if (support.Ownership == PartitionSupportOwnership.TableOwned
                || support.Kind != "sequence" || !sequences.Contains(support.Identity))
                throw new ArgumentException("PostgreSQL range layouts only accept external or shared sequences referenced by a table default.");
        }
    }

    private static IEnumerable<PartitionSqlCommand> CreateCommands(PartitionPlanningContext context,
        Dictionary<DatabaseObjectName, Range> ranges)
    {
        var sql = context.DefaultTableCommand.CommandText.TrimEnd();
        if (!sql.EndsWith(");", StringComparison.Ordinal))
            throw new ArgumentException("PostgreSQL range partitioning requires a standard parent CREATE TABLE command.");

        var keys = string.Join(", ", context.Layout.Keys.Select(PostgreSqlSchemaSqlRenderer.QuoteIdentifier));
        var parent = context.DefaultTableCommand with { CommandText = $"{sql[..^1]} PARTITION BY RANGE ({keys});" };
        yield return new(parent, [context.Table.Identity]);
        foreach (var child in context.Layout.Partitions)
        {
            var clause = ranges.TryGetValue(child.Identity, out var range)
                ? $"FOR VALUES FROM ({Format(range.Lower)}) TO ({Format(range.Upper)})" : "DEFAULT";
            var command = new SchemaSqlCommand($"CREATE TABLE {Name(child.Identity)} PARTITION OF {Name(context.Table.Identity)} {clause};",
                SchemaSqlOperation.CreateTable, child.Identity.ToString());
            yield return new(command, [child.Identity]);
        }
    }

    private static string Name(DatabaseObjectName identity)
        => $"{PostgreSqlSchemaSqlRenderer.QuoteIdentifier(identity.Schema!)}.{PostgreSqlSchemaSqlRenderer.QuoteIdentifier(identity.Name)}";

    private static string Format(Endpoint[] endpoint) => string.Join(", ", endpoint.Select(item => item.Sql));

    private readonly record struct Endpoint(int Infinity, long Value, string Sql);
    private sealed record Range(Endpoint[] Lower, Endpoint[] Upper);
}
