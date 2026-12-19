using System.Data.Common;
using DubUrl.Adbc;
using DubUrl.Mapping;
using DubUrl.Provider.Quixote.Adbc;
using NUnit.Framework;

namespace DubUrl.Provider.Quixote.QA;

[NonParallelizable]
public class QuixoteConnectionTests
{
    internal const string Url = "adbc+quixote://";

    [SetUp]
    public void RequireDriver()
    {
        if (Environment.GetEnvironmentVariable("DUBURL_QUIXOTE_QA") != "1")
            Assert.Ignore("Set DUBURL_QUIXOTE_QA=1 and install the pinned Quixote native ADBC driver.");
    }

    [TestCase("")]
    [TestCase("?quixote.cpu_threads=2")]
    [TestCase("?quixote.io_threads=2")]
    [TestCase("?quixote.memory_limit=67108864")]
    [TestCase("?quixote.query_memory_limit=33554432")]
    public void OpenAndQuery(string options)
    {
        Assert.That(new DatabaseUrl(Url + options).ReadScalar<long>("SELECT CAST(42 AS BIGINT)"), Is.EqualTo(42L));
        using var connection = new ConnectionUrl(Url + options).Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT CAST(42 AS BIGINT)";
        using var reader = command.ExecuteReader();
        Assert.That(reader.Read(), Is.True);
        Assert.That(reader.GetInt64(0), Is.EqualTo(42L));
        using var session = new AdbcConnectionUrl(Url + options).Open();
        using var statement = session.Connection.CreateStatement();
        statement.SqlQuery = "SELECT CAST(42 AS BIGINT)";
        using var stream = statement.ExecuteQuery().Stream!;
        using var batch = stream.ReadNextRecordBatchAsync().AsTask().GetAwaiter().GetResult();
        Assert.That(batch!.Length, Is.EqualTo(1));
    }

    [Test]
    public void QuotedIdentifiersAndPositionalParameters()
    {
        using var connection = new ConnectionUrl(Url).Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT CAST(? AS BIGINT) AS \"a\"\"b\" LIMIT 1 OFFSET 0";
        var parameter = command.CreateParameter();
        parameter.Value = 42L;
        parameter.DbType = System.Data.DbType.Int64;
        command.Parameters.Add(parameter);
        using var reader = command.ExecuteReader();
        Assert.That(reader.Read(), Is.True);
        Assert.That(reader.GetName(0), Is.EqualTo("a\"b"));
        Assert.That(reader.GetInt64(0), Is.EqualTo(42L));
    }

    [Test]
    public void ExplicitNativeFactoryOverride()
    {
        var library = Environment.GetEnvironmentVariable("DUBURL_QUIXOTE_NATIVE_LIBRARY");
        if (string.IsNullOrEmpty(library))
            Assert.Ignore("Set DUBURL_QUIXOTE_NATIVE_LIBRARY to test explicit driver registration.");
        const string invariant = "DubUrl.Provider.Quixote.Adbc";
        DbProviderFactories.TryGetFactory(invariant, out var previous);
        try
        {
            var factory = AdbcProviderFactory.FromNative(library!, "AdbcDriverInit");
            DbProviderFactories.RegisterFactory(invariant, factory);
            var registry = new ProviderCatalogBuilder().AddApplicationProviders().Build();
            Assert.That(registry.GetProviderFactory(["adbc", "quixote"]), Is.SameAs(factory));
            using var connection = new ConnectionUrl(Url, registry).Open();
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT 42::BIGINT";
            Assert.That(command.ExecuteScalar(), Is.EqualTo(42L));
            using var session = new AdbcConnectionUrl(Url, registry).Open();
        }
        finally
        {
            DbProviderFactories.RegisterFactory(invariant, previous ?? QuixoteAdbcFactory.Instance);
        }
    }

    [Test]
    public void InvalidManifestFailsOnOpenWithActionableDiagnostic()
    {
        var previous = Environment.GetEnvironmentVariable("ADBC_DRIVER_PATH");
        var directory = Directory.CreateTempSubdirectory("quixote-invalid-driver-");
        try
        {
            File.WriteAllText(Path.Combine(directory.FullName, "quixote.toml"), "[Driver]\nshared = \"missing-native-driver\"\nentrypoint = \"AdbcDriverInit\"");
            Environment.SetEnvironmentVariable("ADBC_DRIVER_PATH", directory.FullName);
            using var connection = QuixoteAdbcFactory.Instance.CreateConnection();
            connection.ConnectionString = "uri=quixote://";
            Assert.That(() => connection.Open(), Throws.TypeOf<InvalidOperationException>()
                .With.Message.Contains("quixote").And.Message.Contains("ADBC_DRIVER_PATH"));
        }
        finally
        {
            Environment.SetEnvironmentVariable("ADBC_DRIVER_PATH", previous);
            directory.Delete(recursive: true);
        }
    }
}
