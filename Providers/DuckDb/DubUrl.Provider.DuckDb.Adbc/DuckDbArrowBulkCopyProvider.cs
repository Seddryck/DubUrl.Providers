using System.Data.Common;
using Apache.Arrow.Adbc;
using Apache.Arrow.Ipc;
using Apache.Arrow.Types;
using DubUrl.Adbc;
using DubUrl.Provider.DuckDb.Adbc.Drivers.Discovery;

namespace DubUrl.Provider.DuckDb.Adbc;

/// <summary>Appends Arrow batches through DuckDB's native ADBC ingestion interface.</summary>
public sealed class DuckDbArrowBulkCopyProvider : IArrowBulkCopyProvider
{
    public async Task WriteAsync(ConnectionUrl connectionUrl, string tableName, string? schemaName,
        IArrowArrayStream source, IReadOnlyDictionary<string, string>? columnMapping,
        CancellationToken cancellationToken)
    {
        var destination = schemaName is null ? Quote(tableName) : $"{Quote(schemaName)}.{Quote(tableName)}";
        var fields = source.Schema.FieldsList;
        if (fields.Select(field => field.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != fields.Count)
            throw new NotSupportedException("DuckDB Arrow ingestion requires unique source column names.");
        var mapping = (columnMapping ?? fields.ToDictionary(field => field.Name, field => field.Name)).ToArray();
        if (mapping.Length == 0
            || mapping.Select(pair => pair.Value).Distinct(StringComparer.OrdinalIgnoreCase).Count() != mapping.Length)
            throw new NotSupportedException("DuckDB Arrow ingestion requires unique source and destination column names and at least one mapped field.");

        var builder = new DbConnectionStringBuilder { ConnectionString = connectionUrl.Parse() };
        var parameters = builder.Keys.Cast<string>().ToDictionary(key => key, key => Convert.ToString(builder[key], System.Globalization.CultureInfo.InvariantCulture)!);
        cancellationToken.ThrowIfCancellationRequested();
        using var driver = new DuckdbDriverDiscovery().Load();
        using var database = driver.Open(parameters);
        using var connection = database.Connect(null);
        cancellationToken.ThrowIfCancellationRequested();

        using (var describe = connection.CreateStatement())
        {
            describe.SqlQuery = $"SELECT * FROM {destination} WHERE false";
            using var result = describe.ExecuteQuery().Stream!;
            foreach (var (sourceName, targetName) in mapping)
            {
                var sourceField = fields.SingleOrDefault(field => field.Name == sourceName);
                var targetField = result.Schema.FieldsList.SingleOrDefault(field => string.Equals(field.Name, targetName, StringComparison.OrdinalIgnoreCase));
                if (sourceField is null || targetField is null || !Supported(sourceField.DataType) || sourceField.DataType.TypeId != targetField.DataType.TypeId)
                    throw new NotSupportedException($"DuckDB Arrow ingestion cannot map source field '{sourceName}' to destination column '{targetName}'. A matching supported Arrow type is required.");
            }
        }
        var selectedFields = mapping.Select(pair => fields.Single(field => field.Name == pair.Key)).ToArray();
        var selectedIndices = selectedFields.Select(field => source.Schema.GetFieldIndex(field.Name)).ToArray();
        var projectedSchema = new Apache.Arrow.Schema(selectedFields, null);

        // The driver ingests each batch into a uniquely named staging table using Arrow C data.
        // Transactional DDL keeps staging and destination changes atomic even if native ingestion fails.
        var staging = $"duburl_arrow_{Guid.NewGuid():N}";
        var created = false;
        Execute(connection, "BEGIN TRANSACTION");
        while (await source.ReadNextRecordBatchAsync(cancellationToken).ConfigureAwait(false) is { } batch)
        {
            using (batch)
            {
                cancellationToken.ThrowIfCancellationRequested();
                // The projected record batch borrows arrays from the source batch. The source batch
                // owns the arrays, and the ADBC C data exporter retains the buffers while bound.
                var projected = new Apache.Arrow.RecordBatch(projectedSchema, selectedIndices.Select(batch.Column), batch.Length);
                using var ingest = connection.BulkIngest(staging, created ? BulkIngestMode.Append : BulkIngestMode.Create);
                ingest.Bind(projected, projectedSchema);
                await ingest.ExecuteUpdateAsync().ConfigureAwait(false);
                created = true;
            }
        }
        cancellationToken.ThrowIfCancellationRequested();
        if (created)
        {
            Execute(connection, $"INSERT INTO {destination} ({string.Join(", ", mapping.Select(pair => Quote(pair.Value)))}) SELECT {string.Join(", ", mapping.Select(pair => Quote(pair.Key)))} FROM {Quote(staging)}");
            Execute(connection, $"DROP TABLE {Quote(staging)}");
        }
        cancellationToken.ThrowIfCancellationRequested();
        Execute(connection, "COMMIT");
        // Disposing the owning connection rolls back an uncommitted transaction after any failure.
    }

    private static void Execute(AdbcConnection connection, string sql)
    {
        using var statement = connection.CreateStatement();
        statement.SqlQuery = sql;
        statement.ExecuteUpdate();
    }

    private static bool Supported(IArrowType type) => type.TypeId is ArrowTypeId.Boolean
        or ArrowTypeId.Int8 or ArrowTypeId.Int16 or ArrowTypeId.Int32 or ArrowTypeId.Int64
        or ArrowTypeId.UInt8 or ArrowTypeId.UInt16 or ArrowTypeId.UInt32 or ArrowTypeId.UInt64
        or ArrowTypeId.Float or ArrowTypeId.Double or ArrowTypeId.String or ArrowTypeId.Binary;

    private static string Quote(string identifier) => $"\"{identifier.Replace("\"", "\"\"")}\"";
}
