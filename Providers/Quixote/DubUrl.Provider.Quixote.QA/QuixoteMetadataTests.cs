using System.Data;
using System.Data.Common;
using Apache.Arrow.Adbc;
using DubUrl.Adbc;
using DubUrl.Discovery;
using NUnit.Framework;

namespace DubUrl.Provider.Quixote.QA;

public class QuixoteMetadataTests
{
    private const string Url = QuixoteConnectionTests.Url;

    [SetUp]
    public void RequireDriver()
    {
        if (Environment.GetEnvironmentVariable("DUBURL_QUIXOTE_QA") != "1")
            Assert.Ignore("Set DUBURL_QUIXOTE_QA=1 and install Quixote 0.5.1.");
    }

    [Test]
    public async Task NativeCatalogMetadata()
    {
        using var session = new AdbcConnectionUrl(Url).Open();
        using var statement = session.Connection.CreateStatement();
        statement.SqlQuery = "CREATE TABLE demo AS SELECT 1::BIGINT AS id, 'name' AS label";
        statement.ExecuteUpdate();
        using var objects = session.Connection.GetObjects(AdbcConnection.GetObjectsDepth.All, null, null, null, null, null);
        using var objectBatch = await objects.ReadNextRecordBatchAsync();
        Assert.That(objectBatch!.Length, Is.GreaterThan(0));
        Assert.That(objects.Schema.FieldsList.Select(field => field.Name), Does.Contain("catalog_name"));
        var schema = session.Connection.GetTableSchema(null, "main", "demo");
        Assert.That(schema.FieldsList.Select(field => field.Name), Is.EqualTo(new[] { "id", "label" }));
        using var info = session.Connection.GetInfo([AdbcInfoCode.VendorName, AdbcInfoCode.VendorVersion]);
        using var infoBatch = await info.ReadNextRecordBatchAsync();
        Assert.That(infoBatch!.Length, Is.EqualTo(2));
        using var types = session.Connection.GetTableTypes();
        using var typesBatch = await types.ReadNextRecordBatchAsync();
        Assert.That(typesBatch!.Length, Is.EqualTo(2));
    }

    [Test]
    public async Task SchemaCapabilityReadsBorrowedConnection()
    {
        var url = new ConnectionUrl(Url);
        Assert.That(url.TryGetCapability<SchemaDiscoveryCapability>(out var capability), Is.True);
        using var connection = (DbConnection)url.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "CREATE TABLE demo (id BIGINT NOT NULL, price DECIMAL(8,2), label VARCHAR)";
        command.ExecuteNonQuery();
        command.CommandText = "CREATE VIEW demo_view AS SELECT id FROM demo";
        command.ExecuteNonQuery();
        Assert.That(connection.GetSchema("Catalogs").Rows.Count, Is.GreaterThan(0));
        Assert.That(connection.GetSchema("Schemas").Rows.Count, Is.GreaterThan(0));
        var metadata = await capability!.Reader.ReadAsync(connection, new DiscoveryOptions { Catalogs = ["quixote"], Schemas = ["main"] });
        var table = metadata.Tables.Single();
        Assert.That(table.Identity, Is.EqualTo(new MetadataName("demo", "main", Catalog: "quixote")));
        Assert.That(table.Columns.Select(column => column.Type), Is.EqualTo(new[] { DbType.Int64, DbType.Decimal, DbType.String }));
        Assert.That(table.Columns[0].Nullable, Is.False);
        Assert.That(table.Columns[1].Precision, Is.EqualTo(8));
        Assert.That(table.Columns[1].Scale, Is.EqualTo(2));
        Assert.That(metadata.Views.Single().Identity.Name, Is.EqualTo("demo_view"));
        Assert.That(metadata.Diagnostics, Has.Some.Matches<DiscoveryDiagnostic>(diagnostic =>
            diagnostic!.Feature == SchemaFeature.Views && diagnostic.Coverage == MetadataCoverage.Unrepresentable));
        Assert.That(metadata.Coverage[SchemaFeature.PrimaryKeys], Is.EqualTo(MetadataCoverage.Unsupported));
        Assert.That(connection.State, Is.EqualTo(ConnectionState.Open));
        command.CommandText = "SELECT CAST(42 AS BIGINT)";
        Assert.That(command.ExecuteScalar(), Is.EqualTo(42L));
    }
}
