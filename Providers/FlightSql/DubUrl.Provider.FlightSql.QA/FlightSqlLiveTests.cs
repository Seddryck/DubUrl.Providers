using System.Data.Common;
using Apache.Arrow.Adbc;
using Apache.Arrow.Types;
using Dapper;
using DubUrl.Adbc;
using NUnit.Framework;

namespace DubUrl.Provider.FlightSql.QA;

[TestFixture(false)]
[TestFixture(true)]
[NonParallelizable]
public sealed class FlightSqlLiveTests(bool tls)
{
    [OneTimeSetUp]
    public void RequireFixture() => FlightSqlFixture.Require();

    private string Url => FlightSqlFixture.Url(tls);

    [Test]
    public void RepeatedOpenCloseExecutesOnEachConnection()
    {
        using var connection = new ConnectionUrl(Url).Connect();
        for (var i = 0; i < 3; i++)
        {
            connection.Open();
            using (var command = connection.CreateCommand())
            {
                command.CommandText = "select 42";
                Assert.That(command.ExecuteScalar(), Is.EqualTo(42));
            }
            connection.Close();
        }
    }

    [Test]
    public void DatabaseUrlBindsPositionalParameter()
    {
        using var database = new DatabaseUrl(Url);
        const string sql = """select FullName from Customer where CustomerId=$id; format="parameter"$""";
        var result = database.ReadScalarNonNull<string>(sql, new Dictionary<string, object?> { ["id"] = 2 });
        Assert.That(result, Is.EqualTo("Albert Einstein"));
    }

    [TestCase(true)]
    [TestCase(false)]
    public void RebindsPositionalParameter(bool explicitPrepare)
    {
        using var connection = (DbConnection)new ConnectionUrl(Url).Open();
        using var command = connection.CreateCommand();
        command.CommandText = "select FullName from Customer where CustomerId=?";
        if (explicitPrepare)
            command.Prepare();
        else
        {
            var input = command.CreateParameter();
            input.DbType = System.Data.DbType.Int32;
            command.Parameters.Add(input);
        }
        var parameter = command.Parameters[0];
        parameter.Value = 1;
        Assert.That(command.ExecuteScalar(), Is.EqualTo("Nikola Tesla"));
        parameter.Value = 2;
        using var reader = command.ExecuteReader();
        Assert.That(reader.Read(), Is.True);
        Assert.That(reader.GetString(0), Is.EqualTo("Albert Einstein"));
        Assert.That(command.Parameters[0], Is.SameAs(parameter));
    }

    [Test]
    public async Task DapperFirstAndSingleRespectRowCount()
    {
        using var connection = new ConnectionUrl(Url).Open();
        const string sql = "select FullName from Customer order by CustomerId";
        Assert.That(connection.QueryFirst<string>(sql), Is.EqualTo("Nikola Tesla"));
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await connection.QuerySingleAsync<string>(sql));
        Assert.That(await connection.QuerySingleAsync<string>(sql + " limit 1"), Is.EqualTo("Nikola Tesla"));
    }

    [TestCase(true)]
    [TestCase(false)]
    public void Query_ExplicitAndDefaultDrivers(bool explicitDriver)
    {
        using var database = new DatabaseUrl(FlightSqlFixture.Url(tls, explicitDriver));
        Assert.That(database.ReadScalarNonNull<int>("select CustomerId from Customer where CustomerId=1"), Is.EqualTo(1));
        Assert.That(database.ReadScalarNonNull<long>("select count(*) from EmptyCustomer"), Is.Zero);
    }

    [TestCase(true)]
    [TestCase(false)]
    public void AuthenticationRejectsInvalidOrMissingCredentials(bool credentials)
    {
        var url = FlightSqlFixture.Url(tls, password: Guid.NewGuid().ToString("N"), credentials: credentials);
        Assert.Catch<AdbcException>(() =>
        {
            using var database = new DatabaseUrl(url);
            database.ReadScalarNonNull<int>("select 1");
        });
    }

    [Test]
    public void RejectsUntrustedOrWrongHostnameCertificate()
    {
        if (!tls) Assert.Ignore("This check applies to the TLS fixture.");
        foreach (var url in new[] { FlightSqlFixture.Url(true, trustCa: false), FlightSqlFixture.Url(true, host: "127.0.0.1") })
            Assert.Catch<AdbcException>(() =>
            {
                using var database = new DatabaseUrl(url);
                database.ReadScalarNonNull<int>("select 1");
            });
    }

    [Test]
    public async Task ArrowStreamReturnsAllBatchesAndNativeTypes()
    {
        using var session = new AdbcConnectionUrl(Url).Open();
        using var statement = session.Connection.CreateStatement();
        statement.SqlQuery = """
            SELECT i::BIGINT AS id, (i % 2 = 0) AS even, 1.25::DECIMAL(8,2) AS price,
                DATE '2024-01-02' AS day, TIMESTAMP '2024-01-02 03:04:05' AS moment,
                CASE WHEN i = 0 THEN NULL ELSE 'value' END AS label
            FROM range(100000) t(i)
            """;
        using var stream = statement.ExecuteQuery().Stream!;
        Assert.That(stream.Schema.FieldsList.Select(field => field.DataType.TypeId),
            Is.EqualTo(new[] { ArrowTypeId.Int64, ArrowTypeId.Boolean, ArrowTypeId.Decimal128,
                ArrowTypeId.Date32, ArrowTypeId.Timestamp, ArrowTypeId.String }));
        long count = 0;
        var batches = 0;
        var nulls = 0;
        while (await stream.ReadNextRecordBatchAsync() is { } batch)
        {
            using (batch)
            {
                count += batch.Length;
                if (batch.Length > 0) batches++;
                nulls += batch.Column(5).NullCount;
            }
        }
        Assert.That(count, Is.EqualTo(100000));
        Assert.That(batches, Is.GreaterThan(1));
        Assert.That(nulls, Is.EqualTo(1));
    }

    [Test]
    public void ReaderSupportsParameterAndResultTypes()
    {
        using var connection = (DbConnection)new ConnectionUrl(Url).Open();
        using var command = connection.CreateCommand();
        command.CommandText = "select FullName, CAST(1.25 AS DECIMAL(8,2)), BirthDate, NULL::VARCHAR from Customer where CustomerId=?";
        command.Prepare();
        Assert.That(command.Parameters.Count, Is.EqualTo(1));
        command.Parameters[0].Value = 2;
        using var reader = command.ExecuteReader();
        Assert.That(reader.Read(), Is.True);
        Assert.That(reader.GetString(0), Is.EqualTo("Albert Einstein"));
        Assert.That(reader.GetDecimal(1), Is.EqualTo(1.25m));
        Assert.That(reader.GetDateTime(2).Date, Is.EqualTo(new DateTime(1879, 3, 14)));
        Assert.That(reader.IsDBNull(3), Is.True);
        Assert.That(reader.Read(), Is.False);
    }

    [Test]
    public async Task NativeMetadataReturnsCustomerInventory()
    {
        using var session = new AdbcConnectionUrl(Url).Open();
        using var objects = session.Connection.GetObjects(AdbcConnection.GetObjectsDepth.All, null, null, "Customer", null, null);
        using var batch = await objects.ReadNextRecordBatchAsync();
        Assert.That(batch, Is.Not.Null);
        Assert.That(batch!.Length, Is.GreaterThan(0));
        Assert.That(objects.Schema.FieldsList.Select(field => field.Name), Does.Contain("catalog_name"));
        using var connection = (DbConnection)new ConnectionUrl(Url).Open();
        using var catalogs = connection.GetSchema("Catalogs");
        using var schemas = connection.GetSchema("Schemas");
        Assert.That(catalogs.Rows.Count, Is.GreaterThan(0));
        Assert.That(schemas.Rows.Count, Is.GreaterThan(0));
        using var tables = connection.GetSchema("Tables");
        Assert.That(tables.Rows.Cast<System.Data.DataRow>().Select(row => row["TABLE_NAME"].ToString()), Does.Contain("Customer"));
        using var columns = connection.GetSchema("Columns");
        var customerColumns = columns.Rows.Cast<System.Data.DataRow>().Where(row => Equals(row["TABLE_NAME"], "Customer")).ToArray();
        Assert.That(customerColumns.Select(row => row["COLUMN_NAME"].ToString()),
            Is.EquivalentTo(new[] { "CustomerId", "FullName", "BirthDate" }));
        // GizmoSQL does not return column nullability through this ADBC collection.
        Assert.That(customerColumns.All(row => row.IsNull("IS_NULLABLE")), Is.True);
    }

    [Test]
    public void BadSqlDoesNotPreventSubsequentQuery()
    {
        using var database = new DatabaseUrl(Url);
        Assert.Catch(() => database.ReadScalarNonNull<int>("select nonexistent from nonexistent"));
        Assert.That(database.ReadScalarNonNull<int>("select 42"), Is.EqualTo(42));
    }

    [Test]
    public async Task ArrowStreamHonorsCancellation()
    {
        using var database = new DatabaseUrl(Url);
        using var stream = await database.ExecuteArrowStreamAsync("SELECT i FROM range(100000) t(i)");
        using var first = await stream.ReadNextRecordBatchAsync();
        Assert.That(first!.Length, Is.GreaterThan(0));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.CatchAsync<OperationCanceledException>(async () =>
        {
            using var batch = await stream.ReadNextRecordBatchAsync(cancellation.Token);
        });
    }

    [Test]
    public void UnreachableEndpointReportsConnectionError()
    {
        var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        Assert.Catch<AdbcException>(() =>
        {
            using var database = new DatabaseUrl($"adbc+flightsql+apache-go://localhost:{port}?transport=tcp&adbc.flight.sql.rpc.timeout_seconds.connect=2");
            database.ReadScalarNonNull<int>("SELECT 1");
        });
    }
}
