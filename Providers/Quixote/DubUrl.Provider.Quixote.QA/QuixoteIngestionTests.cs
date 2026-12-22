using System.Data;
using System.IO.Compression;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text.Json;
using Apache.Arrow;
using Apache.Arrow.Adbc;
using Apache.Arrow.Ipc;
using Apache.Arrow.Types;
using DubUrl.Adbc;
using DubUrl.BulkCopy;
using DubUrl.Core.ProviderPacks;
using DubUrl.Mapping;
using DubUrl.Provider.Quixote.Adbc;
using NUnit.Framework;
using ArrowSchema = Apache.Arrow.Schema;

namespace DubUrl.Provider.Quixote.QA;

[NonParallelizable]
public sealed class QuixoteIngestionTests
{
    private const string Url = QuixoteConnectionTests.Url;
    private static readonly ArrowBulkCopyDestination Orders = new("orders");
    private static readonly ArrowSchema IdSchema = new ArrowSchema.Builder().Field(new Field("id", Int64Type.Default, true)).Build();

    [SetUp]
    public void RequireDriver()
    {
        if (Environment.GetEnvironmentVariable("DUBURL_QUIXOTE_QA") != "1")
            Assert.Ignore("Set DUBURL_QUIXOTE_QA=1 and install Quixote 0.5.1.");
    }

    [TestCase(ArrowBulkCopyMode.Create, false, 4)]
    [TestCase(ArrowBulkCopyMode.Append, true, 5)]
    [TestCase(ArrowBulkCopyMode.Replace, true, 4)]
    [TestCase(ArrowBulkCopyMode.CreateOrAppend, false, 4)]
    [TestCase(ArrowBulkCopyMode.CreateOrAppend, true, 5)]
    public async Task ModesIngestSuccessiveBatchesOnTheSameConnection(ArrowBulkCopyMode mode, bool exists, long expected)
    {
        using var session = new AdbcConnectionUrl(Url).Open();
        if (exists)
        {
            Execute(session, "CREATE TABLE orders (id BIGINT)");
            Execute(session, "INSERT INTO orders VALUES (100)");
        }
        var initialCount = exists && mode is ArrowBulkCopyMode.Append or ArrowBulkCopyMode.CreateOrAppend ? 1 : 0;
        using var source = new TestStream(IdSchema, index =>
        {
            if (index == 1)
                Assert.That(Scalar(session, "SELECT COUNT(*) FROM orders"), Is.EqualTo(initialCount + 2),
                    "The first native batch was committed before requesting the next batch.");
            return index < 2 ? IdBatch(index * 2 + 1, index * 2 + 2) : null;
        });

        await session.BulkCopyArrowAsync(source, Orders, new(mode));

        Assert.That(source.Reads, Is.EqualTo(3));
        Assert.That(source.IsDisposed, Is.False);
        Assert.That(Scalar(session, "SELECT COUNT(*) FROM orders"), Is.EqualTo(expected));
        Assert.That(Scalar(session, "SELECT SUM(id)::BIGINT FROM orders"), Is.EqualTo(initialCount == 1 ? 110 : 10));
    }

    [TestCase(ArrowBulkCopyMode.Create, false, 0)]
    [TestCase(ArrowBulkCopyMode.Replace, true, 0)]
    [TestCase(ArrowBulkCopyMode.Append, true, 1)]
    [TestCase(ArrowBulkCopyMode.CreateOrAppend, false, 0)]
    [TestCase(ArrowBulkCopyMode.CreateOrAppend, true, 1)]
    public async Task EmptyStreamHonorsMode(ArrowBulkCopyMode mode, bool exists, long expected)
    {
        using var session = new AdbcConnectionUrl(Url).Open();
        if (exists)
        {
            Execute(session, "CREATE TABLE orders (id BIGINT)");
            Execute(session, "INSERT INTO orders VALUES (100)");
        }
        using var source = new TestStream(IdSchema, _ => null);
        await session.BulkCopyArrowAsync(source, Orders, new(mode));
        Assert.That(Scalar(session, "SELECT COUNT(*) FROM orders"), Is.EqualTo(expected));
        Assert.That(source.Reads, Is.EqualTo(1));
        Assert.That(source.IsDisposed, Is.False);
    }

    [TestCase("main", null)]
    [TestCase("main", "quixote")]
    [TestCase("temp", "quixote")]
    public async Task ExplicitCatalogSchemaAndQuotedTableName(string schema, string? catalog)
    {
        using var session = new AdbcConnectionUrl(Url).Open();
        using var source = new TestStream(IdSchema, index => index == 0 ? IdBatch(42) : null);
        await session.BulkCopyArrowAsync(source, new("a\"b.table", schema, catalog), new(ArrowBulkCopyMode.Create));
        Assert.That(Scalar(session, $"SELECT id FROM {schema}.\"a\"\"b.table\""), Is.EqualTo(42));
    }

    [Test]
    public async Task ColumnSelectionRenamesAndReordersToMatchDestination()
    {
        using var session = new AdbcConnectionUrl(Url).Open();
        Execute(session, "CREATE TABLE orders (id BIGINT NOT NULL, label VARCHAR)");
        var schema = new ArrowSchema.Builder()
            .Field(new Field("ignored", Int64Type.Default, true))
            .Field(new Field("name", StringType.Default, true))
            .Field(new Field("key", Int64Type.Default, true)).Build();
        using var source = new TestStream(schema, index => index == 0
            ? new RecordBatch(schema, [new Int64Array.Builder().Append(99).Build(),
                new StringArray.Builder().Append("text").Build(), new Int64Array.Builder().Append(42).Build()], 1)
            : null);
        var mapping = new Dictionary<string, string> { ["name"] = "label", ["key"] = "ID" };
        await session.BulkCopyArrowAsync(source, Orders, new(ColumnMapping: mapping));
        using var statement = session.Connection.CreateStatement();
        statement.SqlQuery = "SELECT id, label FROM orders";
        using var result = statement.ExecuteQuery().Stream!;
        using var batch = await result.ReadNextRecordBatchAsync();
        Assert.That(((Int64Array)batch!.Column(0)).GetValue(0), Is.EqualTo(42));
        Assert.That(((StringArray)batch.Column(1)).GetString(0), Is.EqualTo("text"));
    }

    [Test]
    public async Task InvalidOperationsRejectBeforeConsumingSource()
    {
        using var session = new AdbcConnectionUrl(Url).Open();
        Execute(session, "CREATE TABLE orders (id BIGINT, amount DECIMAL(8,2))");
        var schema = new ArrowSchema.Builder()
            .Field(new Field("id", Int64Type.Default, true))
            .Field(new Field("amount", new Decimal128Type(12, 4), true)).Build();
        using var source = new TestStream(schema, _ => throw new AssertionException("Input must not be consumed."));
        await Assert.ThrowsAsync<NotSupportedException>(() => session.BulkCopyArrowAsync(source, Orders));
        await Assert.ThrowsAsync<NotSupportedException>(() => session.BulkCopyArrowAsync(source, Orders,
            new(ColumnMapping: new Dictionary<string, string> { ["id"] = "id" })));
        await Assert.ThrowsAsync<NotSupportedException>(() => session.BulkCopyArrowAsync(source, Orders,
            new(ColumnMapping: new Dictionary<string, string> { ["missing"] = "id", ["amount"] = "amount" })));
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.BulkCopyArrowAsync(source, Orders,
            new(ArrowBulkCopyMode.Create)));
        await Assert.ThrowsAsync<NotSupportedException>(() => session.BulkCopyArrowAsync(source,
            Orders with { SchemaName = "unknown" }, new(ArrowBulkCopyMode.Create)));
        await Assert.ThrowsAsync<NotSupportedException>(() => session.BulkCopyArrowAsync(source,
            Orders with { CatalogName = "unknown" }, new(ArrowBulkCopyMode.Create)));
        var missing = await Assert.CatchAsync<AdbcException>(() => session.BulkCopyArrowAsync(source, new("missing")));
        Assert.That(missing!.Status, Is.EqualTo(AdbcStatusCode.NotFound));
        await Assert.ThrowsAsync<NotSupportedException>(() => new ConnectionUrl(Url).BulkCopyArrowAsync("orders", source));
        await Assert.ThrowsAsync<NotSupportedException>(() => new ConnectionUrl(Url).BulkCopyArrowAsync(source, Orders,
            new(ArrowBulkCopyMode.Create)));
        await Assert.CatchAsync<OperationCanceledException>(() => session.BulkCopyArrowAsync(source, Orders,
            cancellationToken: new CancellationToken(true)));

        Assert.That(source.Reads, Is.Zero);
        Assert.That(source.IsDisposed, Is.False);
        Assert.That(Scalar(session, "SELECT COUNT(*) FROM orders"), Is.Zero);
    }

    [TestCase("source")]
    [TestCase("cancel")]
    [TestCase("schema")]
    [TestCase("null")]
    public async Task EarlierBatchSurvivesFailureOrCancellation(string failure)
    {
        using var session = new AdbcConnectionUrl(Url).Open();
        Execute(session, "CREATE TABLE orders (id BIGINT NOT NULL)");
        using var cts = new CancellationTokenSource();
        var original = new InvalidOperationException("source failed");
        using var source = new TestStream(IdSchema, index =>
        {
            if (index == 0)
                return IdBatch(10, 11);
            if (failure == "source")
                throw original;
            if (failure == "cancel")
            {
                cts.Cancel();
                return IdBatch(12);
            }
            if (failure == "null")
                return new RecordBatch(IdSchema, [new Int64Array.Builder().AppendNull().Build()], 1);
            var changed = new ArrowSchema.Builder().Field(new Field("other", Int64Type.Default, true)).Build();
            return new RecordBatch(changed, [new Int64Array.Builder().Append(12).Build()], 1);
        });

        if (failure == "cancel")
            await Assert.CatchAsync<OperationCanceledException>(() => session.BulkCopyArrowAsync(source, Orders, cancellationToken: cts.Token));
        else
        {
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => session.BulkCopyArrowAsync(source, Orders));
            if (failure == "source")
                Assert.That(error, Is.SameAs(original));
        }
        Assert.That(source.Reads, Is.EqualTo(2));
        Assert.That(source.IsDisposed, Is.False);
        Assert.That(Scalar(session, "SELECT COUNT(*) FROM orders"), Is.EqualTo(2));
        // The borrowed session is still usable after the failed or canceled operation.
        using var another = new TestStream(IdSchema, index => index == 0 ? IdBatch(12) : null);
        await session.BulkCopyArrowAsync(another, Orders);
        Assert.That(Scalar(session, "SELECT COUNT(*) FROM orders"), Is.EqualTo(3));
    }

    [Test]
    public async Task NativeErrorAfterFirstBatchPropagatesWithoutRetry()
    {
        using var session = new AdbcConnectionUrl(Url).Open();
        using var source = new TestStream(IdSchema, index =>
        {
            if (index == 0)
                return IdBatch(10, 11);

            // Change the destination between the two native operations, preserving its rows.
            Execute(session, "CREATE TABLE preserved AS SELECT * FROM orders");
            Execute(session, "DROP TABLE orders");
            Execute(session, "CREATE TABLE orders AS SELECT id, 0::BIGINT AS extra FROM preserved");
            return IdBatch(12);
        });

        var error = await Assert.CatchAsync<AdbcException>(() =>
            session.BulkCopyArrowAsync(source, Orders, new(ArrowBulkCopyMode.Create)));
        Assert.That(error!.Status, Is.EqualTo(AdbcStatusCode.AlreadyExists));
        Assert.That(source.Reads, Is.EqualTo(2));
        Assert.That(source.IsDisposed, Is.False);
        Assert.That(Scalar(session, "SELECT COUNT(*) FROM orders"), Is.EqualTo(2));
    }

    [Test]
    public async Task DifferentTimestampUnitsOrZonesRejectBeforeReading()
    {
        using var session = new AdbcConnectionUrl(Url).Open();
        var timestamp = new TimestampType(TimeUnit.Millisecond, "Europe/Paris");
        var schema = new ArrowSchema.Builder().Field(new Field("moment", timestamp, true)).Build();
        using var seed = new TestStream(schema, _ => null);
        await session.BulkCopyArrowAsync(seed, Orders, new(ArrowBulkCopyMode.Create));
        foreach (var incompatible in new[]
        {
            new TimestampType(TimeUnit.Microsecond, "Europe/Paris"),
            new TimestampType(TimeUnit.Millisecond, "UTC")
        })
        {
            var other = new ArrowSchema.Builder().Field(new Field("moment", incompatible, true)).Build();
            using var source = new TestStream(other, _ => throw new AssertionException("Input must not be consumed."));
            await Assert.ThrowsAsync<NotSupportedException>(() => session.BulkCopyArrowAsync(source, Orders));
            Assert.That(source.Reads, Is.Zero);
        }
    }

    [Test]
    public async Task ScalarWidthsDateAndTimeRetainNativeSchema()
    {
        using var session = new AdbcConnectionUrl(Url).Open();
        using var batch = ScalarWidthBatch();
        var schema = batch.Schema;
        using var source = new TestStream(schema, index => index == 0
            ? new RecordBatch(schema, batch.Arrays.Select(array => ArrowArrayFactory.SliceShared(array, 0, 1)), 1)
            : null);
        await session.BulkCopyArrowAsync(source, Orders, new(ArrowBulkCopyMode.Create));
        using var statement = session.Connection.CreateStatement();
        statement.SqlQuery = "SELECT * FROM orders";
        using var result = statement.ExecuteQuery().Stream!;
        using var returned = await result.ReadNextRecordBatchAsync();
        Assert.That(result.Schema.FieldsList.Select(field => field.DataType.TypeId),
            Is.EqualTo(schema.FieldsList.Select(field => field.DataType.TypeId)));
        Assert.That(returned!.Length, Is.EqualTo(1));
        Assert.That(((UInt64Array)returned.Column(8)).GetValue(0), Is.EqualTo(2UL));
        Assert.That(((Date32Array)returned.Column(11)).GetDateOnly(0), Is.EqualTo(new DateOnly(2026, 1, 1)));
        Assert.That(((Time64Array)returned.Column(14)).GetTime(0), Is.EqualTo(new TimeOnly(1, 2, 3)));
    }

    [Test]
    public async Task ScalarDecimalTimestampBinaryAndNullsRoundTrip()
    {
        using var session = new AdbcConnectionUrl(Url).Open();
        var decimalType = new Decimal128Type(12, 2);
        var timestampType = new TimestampType(TimeUnit.Millisecond, "Europe/Paris");
        var schema = new ArrowSchema.Builder()
            .Field(new Field("id", Int32Type.Default, true))
            .Field(new Field("value", decimalType, true))
            .Field(new Field("moment", timestampType, true))
            .Field(new Field("payload", BinaryType.Default, true))
            .Field(new Field("label", StringType.Default, true)).Build();
        var moment = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.FromHours(2));
        using var source = new TestStream(schema, index => index == 0
            ? new RecordBatch(schema, [new Int32Array.Builder().Append(1).AppendNull().Build(),
                new Decimal128Array.Builder(decimalType).Append(12.34m).AppendNull().Build(),
                new TimestampArray.Builder(timestampType).Append(moment).AppendNull().Build(),
                new BinaryArray.Builder().Append(new byte[] { 0, 255 }.AsSpan()).AppendNull().Build(),
                new StringArray.Builder().Append("text").AppendNull().Build()], 2)
            : null);
        await session.BulkCopyArrowAsync(source, Orders, new(ArrowBulkCopyMode.Create));

        using var statement = session.Connection.CreateStatement();
        statement.SqlQuery = "SELECT * FROM orders";
        using var result = statement.ExecuteQuery().Stream!;
        using var batch = await result.ReadNextRecordBatchAsync();
        var actualDecimal = (Decimal128Type)result.Schema.GetFieldByIndex(1).DataType;
        var actualTimestamp = (TimestampType)result.Schema.GetFieldByIndex(2).DataType;
        Assert.That(actualDecimal.Precision, Is.EqualTo(12));
        Assert.That(actualDecimal.Scale, Is.EqualTo(2));
        Assert.That(actualTimestamp.Unit, Is.EqualTo(TimeUnit.Millisecond));
        Assert.That(actualTimestamp.Timezone, Is.EqualTo("Europe/Paris"));
        Assert.That(((Decimal128Array)batch!.Column(1)).GetValue(0), Is.EqualTo(12.34m));
        Assert.That(((TimestampArray)batch.Column(2)).GetTimestamp(0), Is.EqualTo(moment));
        Assert.That(((BinaryArray)batch.Column(3)).GetBytes(0).ToArray(), Is.EqualTo(new byte[] { 0, 255 }));
        Assert.That(batch.Arrays.All(array => array.IsNull(1)), Is.True);
    }

    [Test]
    public async Task NestedTypesAndEmptyNestedSchemaRoundTrip()
    {
        using var session = new AdbcConnectionUrl(Url).Open();
        var list = new ListType(Int64Type.Default);
        var structure = new StructType([new Field("value", Int32Type.Default, true)]);
        var map = new MapType(StringType.Default, Int64Type.Default, false);
        var schema = new ArrowSchema([new Field("items", list, true), new Field("pair", structure, true),
            new Field("entries", map, true)], null);

        using var source = new TestStream(schema, i => i < 2 ? NestedBatch(schema) : null);
        await session.BulkCopyArrowAsync(source, Orders, new(ArrowBulkCopyMode.Create));
        Assert.That(Scalar(session, "SELECT COUNT(*) FROM orders"), Is.EqualTo(6));
        using (var statement = session.Connection.CreateStatement())
        {
            statement.SqlQuery = "SELECT * FROM orders";
            using var result = statement.ExecuteQuery().Stream!;
            using var batch = await result.ReadNextRecordBatchAsync();
            var items = (ListArray)batch!.Column(0);
            var entries = (MapArray)batch.Column(2);
            Assert.That(((Int64Array)items.GetSlicedValues(0)).GetValue(0), Is.EqualTo(7));
            Assert.That(items.IsNull(1), Is.True);
            Assert.That(items.GetValueLength(2), Is.Zero);
            Assert.That(((StringArray)entries.Keys).GetString(0), Is.EqualTo("key"));
            Assert.That(entries.IsNull(1), Is.True);
            Assert.That(entries.GetValueLength(2), Is.Zero);
            Assert.That(((Int32Array)((StructArray)batch.Column(1)).Fields[0]).GetValue(0), Is.EqualTo(10));
        }

        using var empty = new TestStream(schema, _ => null);
        await session.BulkCopyArrowAsync(empty, Orders, new(ArrowBulkCopyMode.Replace));
        Assert.That(Scalar(session, "SELECT COUNT(*) FROM orders"), Is.Zero);
    }

    [Test]
    public async Task RowCapabilityCreatesBorrowedEngineAndRejectsUnsupportedOptions()
    {
        using var session = new AdbcConnectionUrl(Url).Open();
        Execute(session, "CREATE TABLE orders (id BIGINT NOT NULL, label VARCHAR)");
        var url = new ConnectionUrl(Url);
        Assert.That(url.TryGetCapability<Func<AdbcSession, IBulkCopyEngine>>(out var create), Is.True);
        Assert.That(url.TryGetCapability<BulkCopyCapability>(out _), Is.False);
        using var engine = create!(session);
        using var table = new DataTable();
        table.Columns.Add("label", typeof(string));
        table.Columns.Add("id", typeof(long));
        table.Rows.Add("first", 1L);
        table.Rows.Add(DBNull.Value, 2L);
        using var reader = table.CreateDataReader();

        Assert.Throws<NotSupportedException>(() => engine.Write("orders", reader,
            new BulkCopyOptions { TransactionMode = BulkCopyTransactionMode.WholeCopy }));
        Assert.Throws<NotSupportedException>(() => engine.Write("orders", reader, new BulkCopyOptions { TableLock = true }));
        Assert.Throws<NotSupportedException>(() => engine.Write("orders", reader,
            new BulkCopyOptions { TransactionMode = BulkCopyTransactionMode.PerBatch, BatchSize = 1 }));

        using var bounded = new QuixoteSessionBulkCopyEngine(session, batchSize: 1);
        await bounded.WriteAsync(Orders, reader);
        bounded.Dispose();
        Assert.That(reader.IsClosed, Is.False);
        Assert.That(Scalar(session, "SELECT COUNT(*) FROM orders"), Is.EqualTo(2));
        Assert.That(Scalar(session, "SELECT COUNT(*) FROM orders WHERE label IS NULL"), Is.EqualTo(1));
        Assert.That(Scalar(session, "SELECT SUM(id)::BIGINT FROM orders"), Is.EqualTo(3));
        using var secondReader = table.CreateDataReader();
        engine.Write("orders", secondReader);
        Assert.That(secondReader.IsClosed, Is.False);
        Assert.That(Scalar(session, "SELECT COUNT(*) FROM orders"), Is.EqualTo(4));
    }

    [Test]
    public async Task SharedRowDispatchUsesTheExistingSessionAndRejectsUnsupportedOperations()
    {
        using var session = new AdbcConnectionUrl(Url).Open();
        using var other = new AdbcConnectionUrl(Url).Open();
        Execute(session, "CREATE TABLE orders (id BIGINT)");
        Execute(other, "CREATE TABLE orders (id BIGINT)");
        Assert.That(session.TryGetCapability<OpenBulkCopyCapability<AdbcSession>>(out var capability), Is.True);
        Assert.That(capability!.Provider, Is.TypeOf<QuixoteOpenBulkCopyProvider>());
        using var table = new DataTable();
        table.Columns.Add("id", typeof(long));
        table.Rows.Add(42L);
        using var reader = table.CreateDataReader();
        var target = new BulkCopyDestination("orders", "main", "quixote");

        await Assert.ThrowsAsync<NotSupportedException>(() => session.BulkCopyAsync(target, reader,
            new BulkCopyOptions { TransactionMode = BulkCopyTransactionMode.WholeCopy }));
        await Assert.ThrowsAsync<NotSupportedException>(() => session.BulkCopyAsync(target, reader,
            new BulkCopyOptions { TableLock = true }));
        await Assert.ThrowsAsync<NotSupportedException>(() => session.BulkCopyAsync(target with { SchemaName = "missing" }, reader));
        await Assert.CatchAsync<OperationCanceledException>(() => session.BulkCopyAsync(target, reader,
            cancellationToken: new CancellationToken(true)));
        Assert.That(Scalar(session, "SELECT COUNT(*) FROM orders"), Is.Zero);

        await session.BulkCopyAsync(target, reader);
        Assert.That(reader.IsClosed, Is.False);
        Assert.That(Scalar(session, "SELECT id FROM orders"), Is.EqualTo(42));
        Assert.That(Scalar(other, "SELECT COUNT(*) FROM orders"), Is.Zero);
        using var secondReader = table.CreateDataReader();
        session.BulkCopyOpen("orders", secondReader);
        Assert.That(Scalar(session, "SELECT COUNT(*) FROM orders"), Is.EqualTo(2));
        Assert.That(Scalar(other, "SELECT COUNT(*) FROM orders"), Is.Zero);
    }

    [Test]
    public async Task SharedRowDispatchPreservesEarlierCommittedBatchOnConversionFailure()
    {
        using var session = new AdbcConnectionUrl(Url).Open();
        Execute(session, "CREATE TABLE orders (id BIGINT)");
        using var table = new DataTable();
        table.Columns.Add("id", typeof(object));
        for (var index = 0; index < 4096; index++)
            table.Rows.Add((long)index);
        table.Rows.Add("invalid");
        using var reader = table.CreateDataReader();

        await Assert.ThrowsAsync<InvalidCastException>(() => session.BulkCopyAsync("orders", reader));
        Assert.That(reader.IsClosed, Is.False);
        Assert.That(Scalar(session, "SELECT COUNT(*) FROM orders"), Is.EqualTo(4096));
    }

    [Test]
    public async Task EmptyFirstBatchCreatesTableOnlyOnce()
    {
        using var session = new AdbcConnectionUrl(Url).Open();
        using var source = new TestStream(IdSchema, index => index switch
        {
            0 => IdBatch(),
            1 => IdBatch(42),
            _ => null
        });
        await session.BulkCopyArrowAsync(source, Orders, new(ArrowBulkCopyMode.Create));
        Assert.That(Scalar(session, "SELECT id FROM orders"), Is.EqualTo(42));
    }

    [Test]
    public async Task RowConversionFailurePreservesEarlierBatch()
    {
        using var session = new AdbcConnectionUrl(Url).Open();
        Execute(session, "CREATE TABLE orders (id BIGINT)");
        using var engine = new QuixoteSessionBulkCopyEngine(session, batchSize: 1);
        using var table = new DataTable();
        table.Columns.Add("id", typeof(object));
        table.Rows.Add(42L);
        table.Rows.Add("invalid");
        using var reader = table.CreateDataReader();

        await Assert.ThrowsAsync<InvalidCastException>(() => engine.WriteAsync(Orders, reader));
        Assert.That(reader.IsClosed, Is.False);
        Assert.That(Scalar(session, "SELECT id FROM orders"), Is.EqualTo(42));
    }

    [Test]
    public async Task InstalledConnectorSharesArrowAndRowEngineContracts()
    {
        const string family = "DubUrl.Provider.Quixote";
        const string driver = family + ".Adbc";
        var parent = Path.GetFullPath(TestContext.CurrentContext.WorkDirectory);
        var root = Path.Combine(parent, $"quixote-ingest-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var definition = new ConnectorDefinition
            {
                Provider = "quixote-adbc",
                Version = "0.0.0",
                DubUrlApiRange = "[0.93.0,1.0.0)",
                Assembly = family + ".dll",
                ImplementationAssemblies = [family + ".dll", driver + ".dll"],
                Driver = driver,
                Databases = [new("Quixote", ["adbc+quixote"])],
                TargetFrameworks = ["net8.0", "net9.0", "net10.0"],
                RuntimeIdentifiers = []
            };
            using var archive = new MemoryStream();
            using (var zip = new ZipArchive(archive, ZipArchiveMode.Create, true))
            {
                foreach (var file in Directory.EnumerateFiles(AppContext.BaseDirectory, "*.dll"))
                    zip.CreateEntryFromFile(file, Path.GetFileName(file));
                zip.CreateEntryFromFile(Path.Combine(AppContext.BaseDirectory, "DubUrl.Provider.Quixote.QA.deps.json"),
                    family + ".deps.json");
                using var manifest = new StreamWriter(zip.CreateEntry("provider-pack.json").Open());
                manifest.Write(JsonSerializer.Serialize(definition, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
            }
            archive.Position = 0;
            var digest = Convert.ToHexString(SHA256.HashData(archive));
            archive.Position = 0;
            var store = new ProviderPackStore(root);
            await store.InstallAsync(definition with
            {
                DownloadUri = new Uri("https://example.test/quixote-adbc.zip"),
                Sha256 = digest
            }, archive);
            var diagnostics = new List<ProviderPackDiagnostic>();
            using var loader = new InstalledProviderModuleLoader();
            var modules = loader.LoadActive(store, diagnostics);
            Assert.That(diagnostics, Is.Empty);
            Assert.That(modules, Has.Count.EqualTo(1));
            var registry = new ProviderCatalogBuilder().AddModule(modules.Single()).Build();
            var url = new ConnectionUrl(Url, registry);
            Assert.That(AssemblyLoadContext.GetLoadContext(url.GetProviderFactory().GetType().Assembly),
                Is.Not.SameAs(AssemblyLoadContext.Default));
            Assert.That(url.TryGetCapability<Func<AdbcSession, IBulkCopyEngine>>(out var create), Is.True);
            Assert.That(url.TryGetCapability<OpenBulkCopyCapability<AdbcSession>>(out var row), Is.True);

            using var session = new AdbcConnectionUrl(Url, registry).Open();
            Assert.That(session.TryGetCapability<OpenBulkCopyCapability<AdbcSession>>(out var sessionRow), Is.True);
            Assert.That(sessionRow, Is.SameAs(row));
            using var source = new TestStream(IdSchema, index => index == 0 ? IdBatch(1, 2) : null);
            await session.BulkCopyArrowAsync(source, Orders, new(ArrowBulkCopyMode.Create));
            using var table = new DataTable();
            table.Columns.Add("id", typeof(long));
            table.Rows.Add(3L);
            using var reader = table.CreateDataReader();
            using var engine = create!(session);
            engine.Write("orders", reader);
            using var sharedReader = table.CreateDataReader();
            await session.BulkCopyAsync("orders", sharedReader);
            Assert.That(Scalar(session, "SELECT SUM(id)::BIGINT FROM orders"), Is.EqualTo(9));
            Assert.That(source.IsDisposed, Is.False);
            Assert.That(reader.IsClosed, Is.False);
            Assert.That(sharedReader.IsClosed, Is.False);
        }
        finally
        {
            if (!Path.GetFullPath(root).StartsWith(parent + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Unexpected test directory.");
            Directory.Delete(root, recursive: true);
        }
    }

    private static RecordBatch NestedBatch(ArrowSchema schema)
    {
        var list = new ListArray.Builder(((ListType)schema.GetFieldByIndex(0).DataType).ValueField);
        list.Append();
        ((Int64Array.Builder)list.ValueBuilder).Append(7).AppendNull();
        list.AppendNull();
        list.Append();
        var structure = new StructArray(schema.GetFieldByIndex(1).DataType, 3,
            [new Int32Array.Builder().Append(10).AppendNull().Append(30).Build()], ArrowBuffer.Empty, 0, 0);
        var map = new MapArray.Builder((MapType)schema.GetFieldByIndex(2).DataType);
        map.Append();
        ((StringArray.Builder)map.KeyBuilder).Append("key");
        ((Int64Array.Builder)map.ValueBuilder).Append(1);
        map.AppendNull();
        map.Append();
        return new RecordBatch(schema, [list.Build(), structure, map.Build()], 3);
    }

    private static RecordBatch ScalarWidthBatch()
    {
        IArrowArray[] columns =
        [
            new BooleanArray.Builder().Append(true).Build(),
            new Int8Array.Builder().Append(2).Build(),
            new UInt8Array.Builder().Append(2).Build(),
            new Int16Array.Builder().Append(2).Build(),
            new UInt16Array.Builder().Append(2).Build(),
            new Int32Array.Builder().Append(2).Build(),
            new UInt32Array.Builder().Append(2).Build(),
            new Int64Array.Builder().Append(2).Build(),
            new UInt64Array.Builder().Append(2).Build(),
            new FloatArray.Builder().Append(1.25f).Build(),
            new DoubleArray.Builder().Append(1.25).Build(),
            new Date32Array.Builder().Append(new DateOnly(2026, 1, 1)).Build(),
            new Date64Array.Builder().Append(new DateOnly(2026, 1, 1)).Build(),
            new Time32Array.Builder(new Time32Type(TimeUnit.Second)).Append(new TimeOnly(1, 2, 3)).Build(),
            new Time64Array.Builder(new Time64Type(TimeUnit.Microsecond)).Append(new TimeOnly(1, 2, 3)).Build()
        ];
        var schema = new ArrowSchema(columns.Select((column, i) => new Field($"c{i}", column.Data.DataType, true)), null);
        return new RecordBatch(schema, columns, 1);
    }

    private static RecordBatch IdBatch(params long[] ids)
        => new(IdSchema, [new Int64Array.Builder().AppendRange(ids).Build()], ids.Length);

    private static void Execute(AdbcSession session, string sql)
    {
        using var statement = session.Connection.CreateStatement();
        statement.SqlQuery = sql;
        statement.ExecuteUpdate();
    }

    private static long Scalar(AdbcSession session, string sql)
    {
        using var statement = session.Connection.CreateStatement();
        statement.SqlQuery = sql;
        using var result = statement.ExecuteQuery().Stream!;
        using var batch = result.ReadNextRecordBatchAsync().AsTask().GetAwaiter().GetResult();
        return ((Int64Array)batch!.Column(0)).GetValue(0)!.Value;
    }

    private sealed class TestStream(ArrowSchema schema, Func<int, RecordBatch?> read) : IArrowArrayStream
    {
        public ArrowSchema Schema => schema;
        public int Reads { get; private set; }
        public bool IsDisposed { get; private set; }

        public ValueTask<RecordBatch?> ReadNextRecordBatchAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult(read(Reads++));
        }

        public void Dispose() => IsDisposed = true;
    }
}
