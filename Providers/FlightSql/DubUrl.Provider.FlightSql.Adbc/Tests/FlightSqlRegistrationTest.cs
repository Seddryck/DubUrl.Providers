using System.Data;
using System.Data.Common;
using DubUrl.Core.Testing;
using DubUrl.Mapping;
using DubUrl.Rewriting;
using NUnit.Framework;

namespace DubUrl.Provider.FlightSql.Adbc.Tests;

public sealed class FlightSqlRegistrationTest
{
    private static SchemeRegistry Registry() => new ProviderCatalogBuilder()
        .AddModule(ConnectorFixture.Create("flightsql-adbc")).Build();

    [TestCase("adbc+flightsql", "grpc+tls://server.example:31337")]
    [TestCase("adbc+flightsql+apache-go", "grpc+tls://server.example:31337")]
    [TestCase("ADBC+FLIGHTSQL+APACHE-GO", "grpc+tls://server.example:31337")]
    [TestCase("flightsql+adbc+apache-go", "grpc+tls://server.example:31337")]
    public void Aliases_SelectFactoryAndMapEndpoint(string alias, string endpoint)
    {
        var registry = Registry();
        var url = new ConnectionUrl($"{alias}://alice:example%40value@server.example:31337", registry);
        var settings = new DbConnectionStringBuilder { ConnectionString = url.Parse() };
        Assert.That(settings["uri"], Is.EqualTo(endpoint));
        Assert.That(settings["username"], Is.EqualTo("alice"));
        Assert.That(settings["password"], Is.EqualTo("example@value"));
        Assert.That(settings.Count, Is.EqualTo(3));
        Assert.That(url.Parametrizer.GetPlaceholder(1), Is.EqualTo("?"));
        Assert.That(registry.GetProviderFactory(Parsing.SchemeKey.Parse(alias)), Is.SameAs(FlightSqlAdbcFactory.Instance));
        using var connection = url.Connect();
        Assert.That(connection.State, Is.EqualTo(ConnectionState.Closed));
    }

    [TestCase("adbc+flightsql://[::1]:31337?transport=tcp", "grpc+tcp://[::1]:31337")]
    [TestCase("adbc+flightsql+apache-go://localhost:1234?transport=TLS", "grpc+tls://localhost:1234")]
    public void Transport_MapsExplicitProtocol(string rawUrl, string endpoint)
    {
        var settings = new DbConnectionStringBuilder { ConnectionString = new ConnectionUrl(rawUrl, Registry()).Parse() };
        Assert.That(settings["uri"], Is.EqualTo(endpoint));
    }

    [Test]
    public void Tls_UsesSelectedDriversVerifiedConfiguration()
    {
        var settings = new DbConnectionStringBuilder
        {
            ConnectionString = new ConnectionUrl("adbc+flightsql+apache-go+tls://host:31337", Registry()).Parse()
        };
        Assert.That(settings["uri"], Is.EqualTo("grpc+tls://host:31337"));
        Assert.That(settings["adbc.flight.sql.client_option.tls_skip_verify"], Is.EqualTo("false"));
    }

    [Test]
    public void AuthHeaderAndTimeout_MapToNativeOptions()
    {
        var url = new ConnectionUrl("adbc+flightsql://host:31337?adbc.flight.sql.authorization_header=Bearer%20example&adbc.flight.sql.rpc.timeout_seconds.connect=2.5", Registry());
        var settings = new DbConnectionStringBuilder { ConnectionString = url.Parse() };
        Assert.That(settings["adbc.flight.sql.authorization_header"], Is.EqualTo("Bearer example"));
        Assert.That(settings["adbc.flight.sql.rpc.timeout_seconds.connect"], Is.EqualTo("2.5"));
    }

    [TestCase("adbc+flightsql://")]
    [TestCase("adbc+flightsql://host")]
    [TestCase("adbc+flightsql://host:31337/database")]
    [TestCase("adbc+flightsql://host:31337?transport=invalid")]
    [TestCase("adbc+flightsql+tls://host:31337?transport=tcp")]
    [TestCase("adbc+flightsql://host:31337?uri=grpc%2Btcp%3A%2F%2Fother%3A31337")]
    [TestCase("adbc+flightsql://host:31337?adbc.flight.sql.client_option.tls_skip_verify=true")]
    [TestCase("adbc+flightsql://alice:example@host:31337?adbc.flight.sql.authorization_header=Bearer%20example")]
    [TestCase("adbc+flightsql://host:31337?adbc.flight.sql.rpc.timeout_seconds.connect=0")]
    public void InvalidEndpointOrUnsafeOption_IsRejected(string rawUrl)
        => Assert.That(() => new ConnectionUrl(rawUrl, Registry()).Parse(), Throws.Exception);

    [Test]
    public void ManagedDriver_IsUnavailableWithoutFallback()
        => Assert.Throws<SchemeNotFoundException>(() =>
            new ConnectionUrl("adbc+flightsql+apache-csharp://host:31337", Registry()).Connect());
}
