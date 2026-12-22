using System.Data;
using Apache.Arrow;
using DubUrl.Adbc;
using DubUrl.BulkCopy;
using DubUrl.Mapping;

namespace DubUrl.Provider.Quixote.Adbc;

/// <summary>Copies scalar reader rows into an existing table on a borrowed Quixote session.</summary>
public sealed class QuixoteSessionBulkCopyEngine : IOpenBulkCopyEngine
{
    private readonly AdbcSession session;
    private readonly int batchSize;
    private bool disposed;

    public QuixoteSessionBulkCopyEngine(AdbcSession session, int batchSize = 4096)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(batchSize);
        if (session.ArrowBulkCopyCapability?.Provider is not QuixoteArrowBulkCopyProvider)
            throw new ArgumentException("The session must be an open Quixote ingestion session.", nameof(session));

        this.session = session;
        this.batchSize = batchSize;
    }

    public void Write(string tableName, IDataReader dataReader)
        => Write(tableName, dataReader, default);

    public void Write(string tableName, IDataReader dataReader, BulkCopyOptions options)
        => WriteAsync(new ArrowBulkCopyDestination(tableName), dataReader, options).GetAwaiter().GetResult();

    Task IOpenBulkCopyEngine.WriteAsync(BulkCopyDestination destination, IDataReader dataReader,
        BulkCopyOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(destination);
        return WriteAsync(new ArrowBulkCopyDestination(destination.TableName, destination.SchemaName, destination.CatalogName),
            dataReader, options, cancellationToken);
    }

    /// <summary>Appends to an existing table without owning the reader or session.</summary>
    public async Task WriteAsync(ArrowBulkCopyDestination destination, IDataReader reader,
        BulkCopyOptions options = default, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ArgumentNullException.ThrowIfNull(reader);
        options.Validate();
        if (options.TransactionMode != BulkCopyTransactionMode.ProviderDefault || options.TableLock)
            throw new NotSupportedException("Quixote uses autocommit and does not support bulk-copy transaction or table-lock options.");
        QuixoteArrowBulkCopyProvider.ValidateDestination(destination);
        cancellationToken.ThrowIfCancellationRequested();

        var target = QuixoteArrowBulkCopyProvider.GetDestinationSchema(session.Connection, destination);
        var (schema, mapping) = MapReader(reader, target);
        using var source = new ArrowDataReaderStream(reader, schema, batchSize);
        await session.BulkCopyArrowAsync(source, destination, new ArrowBulkCopyOptions(ColumnMapping: mapping),
            cancellationToken).ConfigureAwait(false);
    }

    private static (Apache.Arrow.Schema Schema, IReadOnlyDictionary<string, string> Mapping) MapReader(IDataReader reader, Apache.Arrow.Schema target)
    {
        if (reader.FieldCount != target.FieldsList.Count || reader.FieldCount == 0)
            throw new NotSupportedException("Quixote row bulk copy requires every destination column.");
        var mapping = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var fields = new List<Field>(reader.FieldCount);
        for (var index = 0; index < reader.FieldCount; index++)
        {
            var name = reader.GetName(index);
            var ordinal = target.GetFieldIndex(name, StringComparer.OrdinalIgnoreCase);
            if (ordinal < 0 || !mapping.TryAdd(name, target.GetFieldByIndex(ordinal).Name))
                throw new NotSupportedException($"Quixote row bulk copy cannot map reader column '{name}' uniquely.");
            var field = target.GetFieldByIndex(ordinal);
            fields.Add(new Field(name, field.DataType, field.IsNullable));
        }

        return (new Apache.Arrow.Schema(fields, null), mapping);
    }

    public void Dispose() => disposed = true;
}

/// <summary>Creates row-copy engines that borrow an open Quixote session.</summary>
public sealed class QuixoteOpenBulkCopyProvider : IOpenBulkCopyProvider<AdbcSession>
{
    public IOpenBulkCopyEngine Create(AdbcSession destination, IBulkCopyDependencyResolver dependencies)
        => new QuixoteSessionBulkCopyEngine(destination);
}

[AttributeUsage(AttributeTargets.Class)]
internal sealed class QuixoteSessionBulkCopyAttribute : ProviderCapabilityAttribute
{
    // All types in the delegate signature are shared contracts, including for isolated connector packs.
    public override object CreateCapability()
        => (Func<AdbcSession, IBulkCopyEngine>)(session => new QuixoteSessionBulkCopyEngine(session));
}
