using Apache.Arrow;
using Apache.Arrow.Adbc;
using Apache.Arrow.Ipc;
using DubUrl.Adbc;

namespace DubUrl.Provider.Quixote.Adbc;

/// <summary>Ingests bounded Arrow batches into an already open Quixote database.</summary>
public sealed class QuixoteArrowBulkCopyProvider : IArrowSessionBulkCopyProvider
{
    public ArrowBulkCopySupport Support { get; } = new(
        ArrowBulkCopyMode.Append | ArrowBulkCopyMode.Create | ArrowBulkCopyMode.Replace | ArrowBulkCopyMode.CreateOrAppend,
        SupportsOpenSession: true, SupportsUrl: false,
        SupportsSchema: true, SupportsCatalog: true, SupportsColumnMapping: true);

    public async Task WriteAsync(AdbcSession session, ArrowBulkCopyDestination destination, IArrowArrayStream source,
        ArrowBulkCopyOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(options);
        ValidateDestination(destination);
        if (!Support.SupportsMode(options.Mode))
            throw new NotSupportedException($"Quixote does not support ingestion mode '{options.Mode}'.");

        cancellationToken.ThrowIfCancellationRequested();
        var connection = session.Connection;
        var target = ResolveTarget(connection, destination, options.Mode);
        var projection = QuixoteArrowProjection.Create(source.Schema, options.ColumnMapping, target);
        var mode = NativeMode(options.Mode);

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var batch = await source.ReadNextRecordBatchAsync(cancellationToken).ConfigureAwait(false);
            if (batch is null)
                break;

            using (batch)
            {
                cancellationToken.ThrowIfCancellationRequested();
                using var projected = projection.Project(batch);
                await IngestAsync(connection, destination, mode, projected, cancellationToken).ConfigureAwait(false);
                mode = BulkIngestMode.Append;
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (mode != BulkIngestMode.Append)
        {
            // Create/replace also have observable semantics for an empty source.
            using var empty = projection.CreateEmptyBatch();
            await IngestAsync(connection, destination, mode, empty, cancellationToken).ConfigureAwait(false);
        }
    }

    internal static void ValidateDestination(ArrowBulkCopyDestination destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentException.ThrowIfNullOrWhiteSpace(destination.TableName);
        if (destination.CatalogName is not null && !destination.CatalogName.Equals("quixote", StringComparison.OrdinalIgnoreCase))
            throw new NotSupportedException("Quixote ingestion supports only the quixote catalog.");
        if (destination.SchemaName is not null && !destination.SchemaName.Equals("main", StringComparison.OrdinalIgnoreCase)
            && !destination.SchemaName.Equals("temp", StringComparison.OrdinalIgnoreCase))
            throw new NotSupportedException("Quixote ingestion supports only the main and temp schemas.");
    }

    internal static Apache.Arrow.Schema GetDestinationSchema(AdbcConnection connection, ArrowBulkCopyDestination destination)
        => connection.GetTableSchema("quixote", destination.SchemaName ?? "main", destination.TableName);

    private static Apache.Arrow.Schema? ResolveTarget(AdbcConnection connection, ArrowBulkCopyDestination destination, ArrowBulkCopyMode mode)
    {
        if (mode == ArrowBulkCopyMode.Replace)
            return null;
        if (mode == ArrowBulkCopyMode.Append)
            return GetDestinationSchema(connection, destination);

        try
        {
            var schema = GetDestinationSchema(connection, destination);
            if (mode == ArrowBulkCopyMode.Create)
                throw new InvalidOperationException($"Quixote table '{destination.TableName}' already exists.");
            return schema;
        }
        catch (AdbcException error) when (error.Status == AdbcStatusCode.NotFound)
        {
            return null;
        }
    }

    private static BulkIngestMode NativeMode(ArrowBulkCopyMode mode) => mode switch
    {
        ArrowBulkCopyMode.Append => BulkIngestMode.Append,
        ArrowBulkCopyMode.Create => BulkIngestMode.Create,
        ArrowBulkCopyMode.Replace => BulkIngestMode.Replace,
        ArrowBulkCopyMode.CreateOrAppend => BulkIngestMode.CreateAppend,
        _ => throw new ArgumentOutOfRangeException(nameof(mode))
    };

    private static async Task IngestAsync(AdbcConnection connection, ArrowBulkCopyDestination destination,
        BulkIngestMode mode, RecordBatch batch, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var statement = connection.BulkIngest("quixote", destination.SchemaName ?? "main", destination.TableName, mode, false);
        using var registration = cancellationToken.UnsafeRegister(static value =>
        {
            try { ((AdbcStatement)value!).Cancel(); }
            catch (Exception) { /* Native cancellation is best effort. */ }
        }, statement);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            statement.Bind(batch, batch.Schema);
            cancellationToken.ThrowIfCancellationRequested();
            await statement.ExecuteUpdateAsync().ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
        }
        catch (AdbcException error) when (error.Status == AdbcStatusCode.Cancelled && cancellationToken.IsCancellationRequested)
        {
            throw new OperationCanceledException(error.Message, error, cancellationToken);
        }
    }
}
