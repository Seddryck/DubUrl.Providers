using System.Data;
using System.Data.Common;
using System.Data.SqlTypes;
using Apache.Arrow;
using Apache.Arrow.Adbc;
using Apache.Arrow.Types;
using DubUrl.Adbc;
using DubUrl.Querying;
using NUnit.Framework;

namespace DubUrl.Provider.Quixote.QA;

public class QuixoteQueryTests
{
    private const string Url = QuixoteConnectionTests.Url;
    private const string MultiBatch = """
        WITH digits AS (SELECT 0 AS i UNION ALL SELECT 1 UNION ALL SELECT 2 UNION ALL SELECT 3
        UNION ALL SELECT 4 UNION ALL SELECT 5 UNION ALL SELECT 6 UNION ALL SELECT 7 UNION ALL SELECT 8 UNION ALL SELECT 9)
        SELECT a.i + b.i*10 + c.i*100 + d.i*1000 + e.i*10000 + f.i*100000 AS id
        FROM digits a CROSS JOIN digits b CROSS JOIN digits c CROSS JOIN digits d CROSS JOIN digits e CROSS JOIN digits f
        """;

    [SetUp]
    public void RequireDriver()
    {
        if (Environment.GetEnvironmentVariable("DUBURL_QUIXOTE_QA") != "1")
            Assert.Ignore("Set DUBURL_QUIXOTE_QA=1 and install Quixote 0.5.1.");
    }

    [Test]
    public void PinnedVersion()
        => Assert.That(new DatabaseUrl(Url).ReadScalar<string>("SELECT version()"), Is.EqualTo("0.5.1"));

    [Test]
    public async Task PrimitiveArrowAndReaderTypes()
    {
        const string sql = """
            SELECT 42::BIGINT AS i, 1.23::DECIMAL(8,2) AS d, 4.5::DOUBLE AS f,
            TIMESTAMPTZ '2026-01-01 05:00:00+02:00' AS moment, X'00FF' AS payload,
            'abc' AS label, NULL::VARCHAR AS missing
            """;
        using var database = new DatabaseUrl(Url);
        await using var native = await database.QueryAsync(sql);
        using var stream = native.AsArrowStream();
        using var batch = await stream.ReadNextRecordBatchAsync();
        Assert.That(batch, Is.Not.Null);
        Assert.That(stream.Schema.FieldsList.Select(field => field.DataType.TypeId),
            Is.EqualTo(new[] { ArrowTypeId.Int64, ArrowTypeId.Decimal128, ArrowTypeId.Double,
                ArrowTypeId.Timestamp, ArrowTypeId.Binary, ArrowTypeId.String, ArrowTypeId.String }));
        await using var adapted = await database.QueryAsync(sql, representation: QueryRepresentation.DataReader);
        using var reader = (DbDataReader)adapted.AsDataReader();
        Assert.That(await reader.ReadAsync(), Is.True);
        Assert.That(reader.GetInt64(0), Is.EqualTo(((Int64Array)batch!.Column(0)).GetValue(0)));
        Assert.That(reader.GetDecimal(1), Is.EqualTo(1.23M));
        Assert.That(reader.GetDouble(2), Is.EqualTo(((DoubleArray)batch.Column(2)).GetValue(0)));
        Assert.That(reader.GetDateTime(3).ToUniversalTime(), Is.EqualTo(new DateTime(2026, 1, 1, 3, 0, 0, DateTimeKind.Utc)));
        Assert.That(reader.GetValue(4), Is.EqualTo(new byte[] { 0, 255 }));
        Assert.That(reader.GetString(5), Is.EqualTo("abc"));
        Assert.That(reader.IsDBNull(6), Is.True);
        Assert.That(batch.Column(6).IsNull(0), Is.True);
        Assert.That(reader.GetColumnSchema().Select(column => column.ColumnName),
            Is.EqualTo(native.Columns.Select(column => column.Name)));
        Assert.That(await reader.ReadAsync(), Is.False);
        Assert.That(database.ReadScalar<SqlDecimal>("SELECT 1.23::DECIMAL(8,2)").Value, Is.EqualTo(1.23M));
    }

    [Test]
    public async Task StreamAndReaderAgreeAcrossMultipleBatches()
    {
        using var database = new DatabaseUrl(Url);
        using var stream = await database.ExecuteArrowStreamAsync(MultiBatch);
        long arrowCount = 0, arrowSum = 0;
        var batches = 0;
        while (await stream.ReadNextRecordBatchAsync() is { } batch)
        {
            using (batch)
            {
                var values = (Int64Array)batch.Column(0);
                for (var index = 0; index < batch.Length; index++)
                    arrowSum += values.GetValue(index)!.Value;
                arrowCount += batch.Length;
                if (batch.Length > 0) batches++;
            }
        }
        await using var result = await database.QueryAsync(MultiBatch, representation: QueryRepresentation.DataReader);
        using var reader = (DbDataReader)result.AsDataReader();
        long readerCount = 0, readerSum = 0;
        while (await reader.ReadAsync())
        {
            readerCount++;
            readerSum += reader.GetInt64(0);
        }
        Assert.That(batches, Is.GreaterThan(1));
        Assert.That(arrowCount, Is.EqualTo(1000000));
        Assert.That(readerCount, Is.EqualTo(arrowCount));
        Assert.That(arrowSum, Is.EqualTo(499999500000L));
        Assert.That(readerSum, Is.EqualTo(arrowSum));
    }

    [Test]
    public async Task EmptyResultAndCancellationPreserveLifecycle()
    {
        using var database = new DatabaseUrl(Url);
        using (var stream = await database.ExecuteArrowStreamAsync("SELECT NULL::BIGINT AS id WHERE false"))
        {
            Assert.That(stream.Schema.FieldsList[0].DataType, Is.TypeOf<Int64Type>());
            long rows = 0;
            while (await stream.ReadNextRecordBatchAsync() is { } batch)
                using (batch) rows += batch.Length;
            Assert.That(rows, Is.Zero);
        }
        using (var stream = await database.ExecuteArrowStreamAsync(MultiBatch))
        {
            await Assert.ThatAsync(async () => await stream.ReadNextRecordBatchAsync(new CancellationToken(true)),
                Throws.InstanceOf<OperationCanceledException>());
        }
        using (var stream = await database.ExecuteArrowStreamAsync(MultiBatch))
        {
            using var batch = await stream.ReadNextRecordBatchAsync();
            Assert.That(batch, Is.Not.Null);
        }
        await using (var result = await database.QueryAsync(MultiBatch, representation: QueryRepresentation.DataReader))
        {
            using var reader = (DbDataReader)result.AsDataReader();
            await Assert.ThatAsync(async () => await reader.ReadAsync(new CancellationToken(true)),
                Throws.InstanceOf<OperationCanceledException>());
        }
        Assert.That(database.ReadScalar<long>("SELECT 42::BIGINT"), Is.EqualTo(42L));
    }

    [Test]
    public async Task ConsumerExceptionDisposesOwnedStream()
    {
        using var database = new DatabaseUrl(Url);
        await Assert.ThatAsync(async () =>
        {
            using var stream = await database.ExecuteArrowStreamAsync(MultiBatch);
            using var batch = await stream.ReadNextRecordBatchAsync();
            Assert.That(batch, Is.Not.Null);
            throw new InvalidOperationException("Consumer stopped reading.");
        }, Throws.TypeOf<InvalidOperationException>().With.Message.EqualTo("Consumer stopped reading."));
        Assert.That(database.ReadScalar<long>("SELECT 42::BIGINT"), Is.EqualTo(42L));
    }

    [Test]
    public void CopyToParquetAndReadBack()
    {
        var path = Path.Combine(Path.GetTempPath(), $"quixote-copy-{Guid.NewGuid():N}.parquet").Replace('\\', '/');
        var quotedPath = path.Replace("'", "''");
        try
        {
            using var connection = new ConnectionUrl(Url).Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"COPY (SELECT 123::BIGINT AS n) TO '{quotedPath}' (FORMAT PARQUET)";
            command.ExecuteNonQuery();
            command.CommandText = $"SELECT n FROM read_parquet('{quotedPath}')";
            Assert.That(command.ExecuteScalar(), Is.EqualTo(123L));
        }
        finally { File.Delete(path); }
    }

    [Test]
    public async Task NestedTypesFromParquetPreserveNullEmptyAndMapEntries()
    {
        var path = Path.Combine(Path.GetTempPath(), $"quixote-{Guid.NewGuid():N}.parquet").Replace('\\', '/');
        var quotedPath = path.Replace("'", "''");
        try
        {
            using (var duck = new DuckDB.NET.Data.DuckDBConnection("DataSource=:memory:"))
            {
                duck.Open();
                using var command = duck.CreateCommand();
                command.CommandText = $"""
                    COPY (SELECT [1,NULL,3] AS items, map(['a','b'],[1,NULL]) AS lookup,
                    struct_pack(n:=1, s:='value') AS composite
                    UNION ALL SELECT NULL::INTEGER[], NULL::MAP(VARCHAR, INTEGER), NULL::STRUCT(n INTEGER, s VARCHAR)
                    UNION ALL SELECT []::INTEGER[], map([]::VARCHAR[],[]::INTEGER[]), NULL::STRUCT(n INTEGER, s VARCHAR))
                    TO '{quotedPath}' (FORMAT PARQUET)
                    """;
                command.ExecuteNonQuery();
            }
            using var database = new DatabaseUrl(Url);
            var sql = $"SELECT * FROM read_parquet('{quotedPath}')";
            using var stream = await database.ExecuteArrowStreamAsync(sql);
            using var batch = await stream.ReadNextRecordBatchAsync();
            Assert.That(batch, Is.Not.Null);
            Assert.That(batch!.Column(0), Is.TypeOf<ListArray>());
            Assert.That(batch.Column(1), Is.TypeOf<MapArray>());
            Assert.That(batch.Column(2), Is.TypeOf<StructArray>());
            for (var column = 0; column < 3; column++)
                Assert.That(batch.Column(column).IsNull(1), Is.True);
            await using var result = await database.QueryAsync(sql, representation: QueryRepresentation.DataReader);
            using var reader = (DbDataReader)result.AsDataReader();
            Assert.That(await reader.ReadAsync(), Is.True);
            Assert.That(((Int32Array)reader.GetValue(0)).IsNull(1), Is.True);
            var entries = reader.GetFieldValue<IReadOnlyList<KeyValuePair<object, object?>>>(1);
            Assert.That(entries, Is.EqualTo(new KeyValuePair<object, object?>[] { new("a", 1), new("b", null) }));
            Assert.That(await reader.ReadAsync(), Is.True);
            for (var column = 0; column < 3; column++)
                Assert.That(reader.IsDBNull(column), Is.True);
            Assert.That(await reader.ReadAsync(), Is.True);
            Assert.That(reader.IsDBNull(0), Is.False);
            Assert.That(reader.GetFieldValue<IReadOnlyList<KeyValuePair<object, object?>>>(1), Is.Empty);
            Assert.That(reader.IsDBNull(2), Is.True);
            Assert.That(await reader.ReadAsync(), Is.False);
        }
        finally { File.Delete(path); }
    }

    [Test]
    public void AutocommitAndErrors()
    {
        using var connection = (DbConnection)new ConnectionUrl(Url).Open();
        Assert.That(() => connection.BeginTransaction(), Throws.InstanceOf<AdbcException>());
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT broken FROM nonexistent";
        Assert.That(() => command.ExecuteScalar(), Throws.InstanceOf<AdbcException>());
        command.CommandText = "CREATE TABLE demo (id BIGINT)";
        command.ExecuteNonQuery();
        command.CommandText = "INSERT INTO demo VALUES (42)";
        command.ExecuteNonQuery();
        command.CommandText = "CREATE VIEW demo_view AS SELECT id FROM demo";
        command.ExecuteNonQuery();
        command.CommandText = "SELECT id FROM demo_view";
        Assert.That(command.ExecuteScalar(), Is.EqualTo(42L));
    }
}
