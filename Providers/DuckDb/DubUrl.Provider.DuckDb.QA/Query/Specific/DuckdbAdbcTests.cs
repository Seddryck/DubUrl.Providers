using DubUrl.Adbc;
using System.Data;
using System.Data.Common;
using System.Runtime.InteropServices;
using NUnit.Framework;
using Apache.Arrow;
using Apache.Arrow.Types;
using Apache.Arrow.Ipc;

namespace DubUrl.Provider.DuckDb.QA.Query.Specific;

[NonParallelizable]
public class DuckdbAdbcTests
{
    [SetUp]
    public void RegisterDriver()
    {
        var filename = OperatingSystem.IsWindows() ? "duckdb.dll"
            : OperatingSystem.IsMacOS() ? "libduckdb.dylib" : "libduckdb.so";
        var path = Path.Combine(AppContext.BaseDirectory, "runtimes", RuntimeInformation.RuntimeIdentifier, "native", filename);
        DbProviderFactories.RegisterFactory("DubUrl.Provider.DuckDb.Adbc", AdbcProviderFactory.FromNative(path, "duckdb_adbc_init"));
        DubUrl.Mapping.DefaultRegistry.Refresh();
    }

    [TearDown]
    public void UnregisterDriver() => DbProviderFactories.UnregisterFactory("DubUrl.Provider.DuckDb.Adbc");

    [Test]
    public async Task NativeDriver_BindsArrowStreamForBulkIngestion()
    {
        using var sourceSession = new AdbcConnectionUrl("adbc+duckdb://").Open();
        using var query = sourceSession.Connection.CreateStatement();
        query.SqlQuery = "SELECT i::BIGINT AS id, CASE WHEN i = 0 THEN NULL::VARCHAR ELSE 'value' END AS name FROM range(3) t(i)";
        using var stream = query.ExecuteQuery().Stream!;
        using var destination = new AdbcConnectionUrl("adbc+duckdb://").Open();
        using (var ingest = destination.Connection.BulkIngest("arrow_spike", Apache.Arrow.Adbc.BulkIngestMode.Create))
        {
            ingest.BindStream(stream);
            ingest.ExecuteUpdate();
        }
        using var verify = destination.Connection.CreateStatement();
        verify.SqlQuery = "SELECT count(*), count(name) FROM arrow_spike";
        using var result = verify.ExecuteQuery().Stream!;
        using var batch = await result.ReadNextRecordBatchAsync();
        Assert.That(((Int64Array)batch!.Column(0)).GetValue(0), Is.EqualTo(3));
        Assert.That(((Int64Array)batch.Column(1)).GetValue(0), Is.EqualTo(2));
    }

    [TestCase("success")]
    [TestCase("cancel")]
    [TestCase("read failure")]
    [TestCase("invalid mapping")]
    public async Task ArrowBulkCopy_MultipleBatchesMappingCancellationAndOwnership(string scenario)
    {
        var path = Path.Combine(Path.GetTempPath(), $"duburl-arrow-{Guid.NewGuid():N}.db");
        var url = $"adbc+duckdb:////{path.Replace('\\', '/')}";
        var oldDriverPath = Environment.GetEnvironmentVariable("ADBC_DRIVER_PATH");
        var filename = OperatingSystem.IsWindows() ? "duckdb.dll" : OperatingSystem.IsMacOS() ? "libduckdb.dylib" : "libduckdb.so";
        Environment.SetEnvironmentVariable("ADBC_DRIVER_PATH", Path.GetDirectoryName(Path.Combine(AppContext.BaseDirectory, "runtimes", RuntimeInformation.RuntimeIdentifier, "native", filename)));
        try
        {
            using (var connection = new ConnectionUrl(url).Open())
            using (var command = connection.CreateCommand())
            {
                command.CommandText = "CREATE SCHEMA sales; CREATE TABLE sales.orders (name VARCHAR, id BIGINT)";
                command.ExecuteNonQuery();
            }
            var destination = new ConnectionUrl(url);
            Assert.That(destination.TryGetCapability<ArrowBulkCopyCapability>(out _), Is.True);
            using var cancellation = new CancellationTokenSource();
            using var source = new TestStream(scenario == "cancel" ? cancellation : null, scenario == "read failure");
            var mapping = new Dictionary<string, string> { ["source_id"] = "id", ["source_name"] = "name" };
            if (scenario == "cancel")
                await Assert.CatchAsync<OperationCanceledException>(() => destination.BulkCopyArrowAsync("orders", source, "sales", mapping, cancellation.Token));
            else if (scenario == "read failure")
                await Assert.ThrowsAsync<InvalidOperationException>(() => destination.BulkCopyArrowAsync("orders", source, "sales", mapping));
            else if (scenario == "invalid mapping")
            {
                mapping["source_name"] = "id";
                await Assert.ThrowsAsync<NotSupportedException>(() => destination.BulkCopyArrowAsync("orders", source, "sales", mapping));
                Assert.That(source.BatchIndex, Is.Zero);
            }
            else
                await destination.BulkCopyArrowAsync("orders", source, "sales", mapping);
            Assert.That(source.Disposed, Is.False);
            var database = new DatabaseUrl(url);
            Assert.That(database.ReadScalar<long>("SELECT count(*) FROM sales.orders"), Is.EqualTo(scenario == "success" ? 4 : 0));
            Assert.That(database.ReadScalar<long>("SELECT count(*) FROM sales.orders WHERE name IS NULL"), Is.EqualTo(scenario == "success" ? 2 : 0));
            Assert.That(database.ReadScalar<long>("SELECT count(*) FROM information_schema.tables WHERE starts_with(table_name, 'duburl_arrow_')"), Is.Zero);
            if (scenario == "success")
                Assert.That(database.ReadScalar<long>("SELECT sum(id)::BIGINT FROM sales.orders"), Is.EqualTo(6));
        }
        finally
        {
            Environment.SetEnvironmentVariable("ADBC_DRIVER_PATH", oldDriverPath);
            File.Delete(path);
            File.Delete(path + ".wal");
        }
    }

    private sealed class TestStream(CancellationTokenSource? cancellation, bool fail) : IArrowArrayStream
    {
        public Apache.Arrow.Schema Schema { get; } = new Apache.Arrow.Schema.Builder().Field(field => field.Name("source_id").DataType(Int64Type.Default)).Field(field => field.Name("source_name").DataType(StringType.Default).Nullable(true)).Build();
        public bool Disposed { get; private set; }
        public int BatchIndex { get; private set; }
        public ValueTask<RecordBatch?> ReadNextRecordBatchAsync(CancellationToken cancellationToken = default)
        {
            if (BatchIndex == 1)
            {
                cancellation?.Cancel();
                if (fail)
                    throw new InvalidOperationException("Source read failed.");
            }
            cancellationToken.ThrowIfCancellationRequested();
            if (BatchIndex == 2)
                return ValueTask.FromResult<RecordBatch?>(null);
            var ids = new Int64Array.Builder().Append(BatchIndex * 2).Append(BatchIndex * 2 + 1).Build();
            var names = new StringArray.Builder().AppendNull().Append("customer").Build();
            BatchIndex++;
            return ValueTask.FromResult<RecordBatch?>(new RecordBatch(Schema, [ids, names], 2));
        }
        public void Dispose() => Disposed = true;
    }

    [Test]
    public async Task NativeSession_StreamsMultipleTypedArrowBatches()
    {
        using var session = new AdbcConnectionUrl("adbc+duckdb://").Open();
        using var statement = session.Connection.CreateStatement();
        statement.SqlQuery = "SELECT i::BIGINT AS id, CASE WHEN i % 2 = 0 THEN NULL::VARCHAR ELSE 'customer' END AS name FROM range(1100000) AS t(i)";
        using var stream = statement.ExecuteQuery().Stream!;
        Assert.That(stream.Schema.GetFieldByIndex(0).DataType, Is.TypeOf<Int64Type>());
        Assert.That(stream.Schema.GetFieldByIndex(1).DataType, Is.TypeOf<StringType>());
        long rowCount = 0;
        var batchCount = 0;
        while (await stream.ReadNextRecordBatchAsync() is { } batch)
        {
            using (batch)
            {
                if (batch.Length == 0)
                    continue;
                var ids = (Int64Array)batch.Column(0);
                var names = (StringArray)batch.Column(1);
                Assert.That(ids.GetValue(0), Is.EqualTo(rowCount));
                if (rowCount == 0)
                {
                    Assert.That(names.IsNull(0), Is.True);
                    Assert.That(names.GetString(1), Is.EqualTo("customer"));
                }
                rowCount += batch.Length;
                batchCount++;
            }
        }
        Assert.That(rowCount, Is.EqualTo(1100000));
        Assert.That(batchCount, Is.GreaterThan(1));
    }

    [Test]
    public async Task NativeSession_EmptyResult_PreservesArrowSchema()
    {
        using var session = new AdbcConnectionUrl("adbc+duckdb://").Open();
        using var statement = session.Connection.CreateStatement();
        statement.SqlQuery = "SELECT NULL::BIGINT AS id WHERE false";
        using var stream = statement.ExecuteQuery().Stream!;
        Assert.That(stream.Schema.GetFieldByIndex(0).Name, Is.EqualTo("id"));
        Assert.That(stream.Schema.GetFieldByIndex(0).DataType, Is.TypeOf<Int64Type>());
        long rowCount = 0;
        while (await stream.ReadNextRecordBatchAsync() is { } batch)
        {
            using (batch)
                rowCount += batch.Length;
        }
        Assert.That(rowCount, Is.Zero);
    }

    [Test]
    public async Task NativeSession_EarlyTermination_ReleasesFileHandles()
    {
        var path = Path.Combine(Path.GetTempPath(), $"duburl-arrow-{Guid.NewGuid():N}.db");
        var url = $"adbc+duckdb:////{path.Replace('\\', '/')}";
        try
        {
            using (var session = new AdbcConnectionUrl(url).Open())
            using (var statement = session.Connection.CreateStatement())
            {
                statement.SqlQuery = "SELECT i FROM range(1100000) AS t(i)";
                using var stream = statement.ExecuteQuery().Stream!;
                using var batch = await stream.ReadNextRecordBatchAsync();
                Assert.That(batch, Is.Not.Null);
            }
            // Open the same file through the row API after closing the Arrow session.
            Assert.That(new DatabaseUrl(url).ReadScalar<long>("SELECT 42::BIGINT"), Is.EqualTo(42));
            File.Delete(path);
            Assert.That(File.Exists(path), Is.False);
        }
        finally
        {
            File.Delete(path);
            File.Delete(path + ".wal");
        }
    }

    [Test]
    public void ReadScalar_NativeDuckdb_ReturnsResult()
        => Assert.That(new DatabaseUrl("adbc+duckdb://").ReadScalar<long>("SELECT 42::BIGINT"), Is.EqualTo(42));

    [Test]
    public async Task ReadScalarAsync_NativeDuckdb_ReturnsResult()
        => Assert.That(await new DatabaseUrl("adbc+duckdb://").ReadScalarAsync<long>("SELECT 42::BIGINT"), Is.EqualTo(42));

    [Test]
    public void ExecuteReader_NativeDuckdb_PreservesNullsAndEmptyResults()
    {
        var database = new DatabaseUrl("adbc+duckdb://");
        using (var reader = database.ExecuteReader("SELECT NULL::BIGINT AS value"))
        {
            Assert.That(reader.Read(), Is.True);
            Assert.That(reader.IsDBNull(0), Is.True);
            Assert.That(reader.GetValue(0), Is.EqualTo(DBNull.Value));
        }
        Assert.That(database.ReadScalar("SELECT 1 WHERE false"), Is.Null);
    }

    [Test]
    public void Command_NativeDuckdb_BindsParameters()
    {
        using var connection = new ConnectionUrl("adbc+duckdb://").Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT CAST(? AS BIGINT) + CAST(? AS BIGINT)";
        var parameter = command.CreateParameter();
        parameter.DbType = DbType.Int64;
        parameter.Value = 41L;
        command.Parameters.Add(parameter);
        var second = command.CreateParameter();
        second.DbType = DbType.Int64;
        second.Value = 1L;
        command.Parameters.Add(second);
        Assert.That(command.ExecuteScalar(), Is.EqualTo(42L));
    }

    [TestCase(true)]
    [TestCase(false)]
    public void Reader_HasRowsBeforeRead_DoesNotConsumeFirstRow(bool hasRows)
    {
        using var connection = (DbConnection)new ConnectionUrl("adbc+duckdb://").Open();
        using var command = connection.CreateCommand();
        command.CommandText = hasRows ? "SELECT 42::BIGINT" : "SELECT 42::BIGINT WHERE false";
        using var reader = command.ExecuteReader();
        Assert.That(reader.HasRows, Is.EqualTo(hasRows));
        Assert.That(reader.HasRows, Is.EqualTo(hasRows));
        Assert.That(reader.Read(), Is.EqualTo(hasRows));
        if (hasRows)
            Assert.That(reader.GetInt64(0), Is.EqualTo(42));
        Assert.That(reader.Read(), Is.False);
        Assert.That(reader.HasRows, Is.EqualTo(hasRows));
    }

    [Test]
    public async Task ReadMultipleAsync_NativeDuckdb_StreamsRows()
    {
        var count = 0;
        await foreach (var row in new DatabaseUrl("adbc+duckdb://").ReadMultipleAsync("SELECT i FROM range(3) AS t(i)"))
            count++;
        Assert.That(count, Is.EqualTo(3));
    }

    [Test]
    public void FileDatabase_NativeDuckdb_CanBeReopenedAndDeletedAfterDisposal()
    {
        var path = Path.Combine(Path.GetTempPath(), $"duburl-adbc-{Guid.NewGuid():N}.db");
        var url = $"adbc+duckdb:////{path.Replace('\\', '/')}";
        try
        {
            using (var connection = new ConnectionUrl(url).Open())
            using (var command = connection.CreateCommand())
            {
                command.CommandText = "CREATE TABLE Customer (id BIGINT); INSERT INTO Customer VALUES (42)";
                command.ExecuteNonQuery();
            }
            Assert.That(new DatabaseUrl(url).ReadScalar<long>("SELECT id FROM Customer"), Is.EqualTo(42));
            File.Delete(path);
            Assert.That(File.Exists(path), Is.False);
        }
        finally
        {
            File.Delete(path);
            File.Delete(path + ".wal");
        }
    }
    [Test]
    public void BoundTemplate_NativeDuckdb_UsesPositionalParameters()
    {
        var url = new ConnectionUrl("adbc+duckdb://");
        var template = new DubUrl.Querying.Templating.InlineTemplateCommandFactory(url.Dialect, url.Parametrizer)
            .Create("SELECT CAST($first; format=\"parameter\"$ AS BIGINT) + CAST($second; format=\"parameter\"$ AS BIGINT)");
        var rendered = template.RenderCommand(new Dictionary<string, object?> { ["first"] = 41L, ["second"] = 1L });
        Assert.That(new DatabaseUrl(url.Url).ReadScalar<long>(rendered), Is.EqualTo(42L));
    }
}
