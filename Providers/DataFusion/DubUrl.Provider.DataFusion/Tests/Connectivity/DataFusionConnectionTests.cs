using System.Data;
using System.Data.Common;
using System.Runtime.InteropServices;
using DataFusionSharp;
using DubUrl.Mapping;
using DubUrl.Querying.Parametrizing;
using NUnit.Framework;

namespace DubUrl.Provider.DataFusion.Tests.Connectivity;

public sealed class DataFusionConnectionTests
{
    [SetUp]
    public void RequireNativeRuntime()
    {
        if (RuntimeInformation.RuntimeIdentifier is not ("win-x64" or "linux-x64" or "linux-arm64" or "osx-arm64"))
            Assert.Ignore("DataFusionSharp does not ship a native library for this runtime identifier.");
    }

    [Test]
    public async Task OpensAndBindsNamedParametersThroughDubUrl()
    {
        var registry = new ProviderCatalogBuilder().AddApplicationProviders().Build();
        var url = new ConnectionUrl("datafusion://", registry);
        await using var connection = (DbConnection)url.Connect();
        Assert.That(connection.State, Is.EqualTo(ConnectionState.Closed));

        await using var command = connection.CreateCommand();
        Assert.That(command.Connection, Is.SameAs(connection));
        await connection.OpenAsync();
        Assert.That(connection.State, Is.EqualTo(ConnectionState.Open));

        command.CommandText = "SELECT 42";
        Assert.That(await command.ExecuteScalarAsync(), Is.EqualTo(42L));

        command.CommandText = "SELECT CAST(@amount AS BIGINT) + 1";
        command.Parameters.Add(url.Parametrizer.CreateParameter(command, new DubUrlParameterInt("amount", 41)));
        Assert.That(await command.ExecuteScalarAsync(), Is.EqualTo(42L));
    }

    [Test]
    public async Task QueriesLocalParquetAndKeepsTheCatalogWithinOneOpenSession()
    {
        var registry = new ProviderCatalogBuilder().AddApplicationProviders().Build();
        var url = new ConnectionUrl("datafusion://", registry);
        var directory = Directory.CreateTempSubdirectory("duburl-datafusion-");
        try
        {
            var path = Path.Combine(directory.FullName, "orders.parquet");
            var location = new Uri(path).AbsoluteUri.Replace("'", "''");
            await using var connection = (DbConnection)url.Open();
            await using var command = connection.CreateCommand();
            command.CommandText = $"COPY (SELECT 42 AS amount) TO '{location}' STORED AS PARQUET";
            await command.ExecuteNonQueryAsync();
            Assert.That(File.Exists(path), Is.True);

            command.CommandText = $"CREATE EXTERNAL TABLE orders (amount BIGINT) STORED AS PARQUET LOCATION '{location}'";
            await command.ExecuteNonQueryAsync();

            command.CommandText = "SELECT amount FROM orders";
            await using (var reader = await command.ExecuteReaderAsync())
            {
                Assert.That(await reader.ReadAsync(), Is.True);
                Assert.That(reader.GetInt64(0), Is.EqualTo(42L));
                Assert.That(await reader.ReadAsync(), Is.False);
            }

            await using var otherConnection = (DbConnection)url.Open();
            await using var otherCommand = otherConnection.CreateCommand();
            otherCommand.CommandText = command.CommandText;
            Assert.That((await Assert.ThrowsAsync<DataFusionException>(() => otherCommand.ExecuteScalarAsync()))!.Message,
                Does.Contain("datafusion.public.orders"));

            connection.Close();
            Assert.That(connection.State, Is.EqualTo(ConnectionState.Closed));
            connection.Open();
            Assert.That((await Assert.ThrowsAsync<DataFusionException>(() => command.ExecuteScalarAsync()))!.Message,
                Does.Contain("datafusion.public.orders"));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
