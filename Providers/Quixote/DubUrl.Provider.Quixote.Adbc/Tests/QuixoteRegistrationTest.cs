using System.Data;
using System.Data.Common;
using DubUrl.Adbc;
using DubUrl.BulkCopy;
using DubUrl.Core.Testing;
using DubUrl.Mapping;
using DubUrl.Provider.DuckDb.Adbc;
using DubUrl.Provider.Quixote.Sql;
using NUnit.Framework;

namespace DubUrl.Provider.Quixote.Adbc.Tests;

[NonParallelizable]
public class QuixoteRegistrationTest
{
    private static SchemeRegistry Registry() => new ProviderCatalogBuilder()
        .AddModule(ConnectorFixture.Create("quixote-adbc")).Build();

    [TestCase("adbc+quixote://")]
    [TestCase("quixote+adbc://")]
    public void EmbeddedUrl_DiscoveryIsLazy(string rawUrl)
    {
        var registry = Registry();
        Assert.That(registry.GetProviderFactory(["adbc", "quixote"]), Is.SameAs(QuixoteAdbcFactory.Instance));
        Assert.That(registry.CanHandle("quixote"), Is.False);
        var url = new ConnectionUrl(rawUrl, registry);
        Assert.That(url.Dialect, Is.TypeOf<QuixoteDialect>());
        Assert.That(url.Dialect.Renderer.Render("a\"b", "identity"), Is.EqualTo("\"a\"\"b\""));
        Assert.That(url.Parametrizer.GetPlaceholder(1), Is.EqualTo("?"));
        var settings = new DbConnectionStringBuilder { ConnectionString = url.Parse() };
        Assert.That(settings["uri"], Is.EqualTo("quixote://"));
        using var connection = url.Connect();
        Assert.That(connection.State, Is.EqualTo(ConnectionState.Closed));
    }

    [TestCase("quixote.cpu_threads", "2")]
    [TestCase("quixote.io_threads", "2")]
    [TestCase("quixote.memory_limit", "67108864")]
    [TestCase("quixote.query_memory_limit", "33554432")]
    public void Options_MapToNativeOption(string name, string value)
    {
        var settings = new DbConnectionStringBuilder {
            ConnectionString = new ConnectionUrl($"adbc+quixote://?{name.ToUpperInvariant()}={value}", Registry()).Parse()
        };
        Assert.That(settings[name], Is.EqualTo(value));
    }

    [TestCase("adbc+quixote://server")]
    [TestCase("adbc+quixote:///database")]
    [TestCase("adbc+quixote://alice@server")]
    [TestCase("adbc+quixote://?catalog=other")]
    [TestCase("adbc+quixote://?quixote.cpu_threads=0")]
    [TestCase("adbc+quixote://?uri=quixote%3A%2F%2F")]
    public void UnsupportedUrl_ReportsInvalidOption(string rawUrl)
        => Assert.That(() => new ConnectionUrl(rawUrl, Registry()).Parse(), Throws.Exception);

    [Test]
    public void ApplicationRegistration_PreservesDuckDb()
    {
        var registry = new ProviderCatalogBuilder().AddApplicationProviders().Build();
        Assert.That(registry.GetProviderFactory(["adbc", "duckdb"]), Is.SameAs(DuckdbAdbcFactory.Instance));
        Assert.That(registry.GetProviderFactory(["adbc", "quixote"]), Is.SameAs(QuixoteAdbcFactory.Instance));
    }

    [Test]
    public void OpenSessionCapabilitiesAreRegisteredIndependently()
    {
        var url = new ConnectionUrl("adbc+quixote://", Registry());
        Assert.That(url.TryGetCapability<ArrowBulkCopyCapability>(out var arrow), Is.True);
        Assert.That(arrow!.Provider, Is.TypeOf<QuixoteArrowBulkCopyProvider>());
        Assert.That(arrow.Support.SupportsOpenSession, Is.True);
        Assert.That(arrow.Support.SupportsUrl, Is.False);
        Assert.That(arrow.Support.Modes, Is.EqualTo(ArrowBulkCopyMode.Append | ArrowBulkCopyMode.Create
            | ArrowBulkCopyMode.Replace | ArrowBulkCopyMode.CreateOrAppend));
        Assert.That(url.TryGetCapability<Func<AdbcSession, IBulkCopyEngine>>(out _), Is.True);
        Assert.That(url.TryGetCapability<OpenBulkCopyCapability<AdbcSession>>(out var row), Is.True);
        Assert.That(row!.Provider, Is.TypeOf<QuixoteOpenBulkCopyProvider>());
        Assert.That(url.TryGetCapability<BulkCopyCapability>(out _), Is.False);
    }
}
