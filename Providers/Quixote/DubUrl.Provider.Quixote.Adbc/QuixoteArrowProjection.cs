using Apache.Arrow;
using Apache.Arrow.Types;

namespace DubUrl.Provider.Quixote.Adbc;

/// <summary>Validates an ingestion schema and projects batches into the destination column order.</summary>
internal sealed class QuixoteArrowProjection
{
    private sealed record Column(int Index, Field Source, Field Target);
    private readonly int sourceCount;
    private readonly Column[] columns;
    private readonly Apache.Arrow.Schema schema;

    private QuixoteArrowProjection(int sourceCount, Column[] columns, Apache.Arrow.Schema schema)
        => (this.sourceCount, this.columns, this.schema) = (sourceCount, columns, schema);

    public static QuixoteArrowProjection Create(Apache.Arrow.Schema source, IReadOnlyDictionary<string, string>? mapping, Apache.Arrow.Schema? target)
    {
        if (source.FieldsList.Count == 0 || !UniqueNames(source.FieldsList))
            throw new NotSupportedException("Quixote Arrow ingestion requires at least one uniquely named source column.");

        var selected = SelectColumns(source, mapping);
        if (target is null)
            return new(source.FieldsList.Count, selected, new Apache.Arrow.Schema(selected.Select(column => column.Target), null));

        // Native append compares the complete schema, including the column order and nullability.
        if (selected.Length != target.FieldsList.Count || !UniqueNames(target.FieldsList))
            throw new NotSupportedException("Quixote append requires a mapping covering every destination column.");
        var byTarget = selected.ToDictionary(column => column.Target.Name, StringComparer.OrdinalIgnoreCase);
        var ordered = target.FieldsList.Select(field => MatchTarget(byTarget, field)).ToArray();
        return new(source.FieldsList.Count, ordered, target);
    }

    private static bool UniqueNames(IReadOnlyList<Field> fields)
        => fields.Select(field => field.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() == fields.Count;

    private static Column[] SelectColumns(Apache.Arrow.Schema source, IReadOnlyDictionary<string, string>? mapping)
    {
        mapping ??= source.FieldsList.ToDictionary(field => field.Name, field => field.Name);
        if (mapping.Count == 0 || mapping.Values.Distinct(StringComparer.OrdinalIgnoreCase).Count() != mapping.Count)
            throw new NotSupportedException("Quixote Arrow ingestion requires at least one mapped field and unique destination names.");

        return mapping.Select(pair =>
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(pair.Key);
            ArgumentException.ThrowIfNullOrWhiteSpace(pair.Value);
            var index = source.GetFieldIndex(pair.Key, StringComparer.Ordinal);
            if (index < 0)
                throw new NotSupportedException($"Arrow source field '{pair.Key}' does not exist.");
            var field = source.GetFieldByIndex(index);
            if (!Supported(field.DataType))
                throw new NotSupportedException($"Quixote ingestion does not support Arrow type '{field.DataType.Name}' for field '{field.Name}'.");
            return new Column(index, field, new Field(pair.Value, field.DataType, field.IsNullable));
        }).ToArray();
    }

    private static Column MatchTarget(IReadOnlyDictionary<string, Column> columns, Field destination)
    {
        if (!columns.TryGetValue(destination.Name, out var column) || !SameType(column.Source.DataType, destination.DataType))
            throw new NotSupportedException($"Quixote append requires a compatible mapping for destination column '{destination.Name}'.");
        return column with { Target = destination };
    }

    public RecordBatch Project(RecordBatch batch)
    {
        if (batch.ColumnCount != sourceCount || batch.Schema.FieldsList.Count != sourceCount)
            throw new InvalidOperationException("The Arrow batch differs from the declared stream schema.");

        var arrays = new List<IArrowArray>(columns.Length);
        try
        {
            foreach (var column in columns)
            {
                var field = batch.Schema.GetFieldByIndex(column.Index);
                var array = batch.Column(column.Index);
                ValidateBatchColumn(column, field, array, batch.Length);
                // Shares retained Arrow buffers. Disposing this batch does not dispose the source batch.
                arrays.Add(ArrowArrayFactory.SliceShared(array, 0, batch.Length));
            }
            return new RecordBatch(schema, arrays, batch.Length);
        }
        catch
        {
            foreach (var array in arrays)
                array.Dispose();
            throw;
        }
    }

    private static void ValidateBatchColumn(Column column, Field field, IArrowArray array, int length)
    {
        if (field.Name != column.Source.Name || !SameType(field.DataType, column.Source.DataType)
            || field.IsNullable != column.Source.IsNullable)
            throw new InvalidOperationException($"Arrow batch field '{field.Name}' differs from the declared stream schema.");
        if (array.Length != length || !SameType(array.Data.DataType, field.DataType))
            throw new InvalidOperationException($"Arrow batch array '{field.Name}' differs from its declared field.");
        if ((!column.Source.IsNullable || !column.Target.IsNullable) && HasNulls(array))
            throw new InvalidOperationException($"Quixote destination column '{column.Target.Name}' does not accept null values.");
    }

    private static bool HasNulls(IArrowArray array)
        => array.NullCount > 0 || (array.NullCount < 0 && Enumerable.Range(0, array.Length).Any(array.IsNull));

    public RecordBatch CreateEmptyBatch()
    {
        var arrays = new List<IArrowArray>(columns.Length);
        try
        {
            foreach (var field in schema.FieldsList)
                arrays.Add(ArrowArrayFactory.BuildArray(EmptyData(field.DataType)));
            return new RecordBatch(schema, arrays, 0);
        }
        catch
        {
            foreach (var array in arrays)
                array.Dispose();
            throw;
        }
    }

    private static ArrayData EmptyData(IArrowType type)
    {
        var buffers = type switch
        {
            StructType => new[] { ArrowBuffer.Empty },
            ListType or MapType => new[] { ArrowBuffer.Empty, new ArrowBuffer(new byte[4]) },
            StringType or BinaryType => new[] { ArrowBuffer.Empty, new ArrowBuffer(new byte[4]), ArrowBuffer.Empty },
            _ => new[] { ArrowBuffer.Empty, ArrowBuffer.Empty }
        };
        var children = type is NestedType nested
            ? nested.Fields.Select(field => EmptyData(field.DataType)).ToArray()
            : [];
        return new ArrayData(type, 0, 0, 0, buffers, children);
    }

    private static bool Supported(IArrowType type) => type switch
    {
        ListType or StructType or MapType => ((NestedType)type).Fields.All(field => Supported(field.DataType)),
        _ => type.TypeId is ArrowTypeId.Boolean or ArrowTypeId.Int8 or ArrowTypeId.Int16 or ArrowTypeId.Int32 or ArrowTypeId.Int64
            or ArrowTypeId.UInt8 or ArrowTypeId.UInt16 or ArrowTypeId.UInt32 or ArrowTypeId.UInt64
            or ArrowTypeId.Float or ArrowTypeId.Double or ArrowTypeId.String or ArrowTypeId.Binary
            or ArrowTypeId.Decimal128 or ArrowTypeId.Timestamp or ArrowTypeId.Date32 or ArrowTypeId.Date64
            or ArrowTypeId.Time32 or ArrowTypeId.Time64
    };

    private static bool SameType(IArrowType source, IArrowType target)
    {
        if (source.TypeId != target.TypeId)
            return false;
        // Arrow types do not implement structural object equality.
        return (source, target) switch
        {
            (Decimal128Type left, Decimal128Type right) => left.Precision == right.Precision && left.Scale == right.Scale,
            (TimestampType left, TimestampType right) => left.Unit == right.Unit && left.Timezone == right.Timezone,
            (Time32Type left, Time32Type right) => left.Unit == right.Unit,
            (Time64Type left, Time64Type right) => left.Unit == right.Unit,
            (NestedType left, NestedType right) => SameFields(left.Fields, right.Fields),
            _ => Supported(source)
        };
    }

    private static bool SameFields(IReadOnlyList<Field> source, IReadOnlyList<Field> target)
        => source.Count == target.Count && source.Zip(target).All(pair =>
            pair.First.Name == pair.Second.Name && pair.First.IsNullable == pair.Second.IsNullable
            && SameType(pair.First.DataType, pair.Second.DataType));
}
