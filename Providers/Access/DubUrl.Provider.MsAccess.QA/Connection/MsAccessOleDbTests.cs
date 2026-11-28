using DubUrl.Provider.Odbc.Rewriting;
using DubUrl.Mapping;
using DubUrl.OleDb.Mapping;
using DubUrl.ProviderTesting;
using DubUrl.Providers.QA.Contracts.Connection;
using DubUrl.Providers.QA.Contracts.Query;
using DubUrl.Registering;
using NUnit.Framework;

namespace DubUrl.Provider.MsAccess.QA.Connection;

[TestFixture, Category("MsAccess"), NonParallelizable]
public sealed class MsAccessOleDbTests : OleDbContract
{
    private SchemeRegistry? registry;
    protected override ISchemeRegistry CliRegistry => registry!;

    [OneTimeSetUp]
    public void RegisterProviderFactories()
    {
        var assemblies = new[] { typeof(OdbcRewriter).Assembly, typeof(OleDbRewriter).Assembly };
        new ProviderFactoriesRegistrator(new BinFolderDiscoverer(assemblies)).Register();
        registry = new ProviderCatalogBuilder()
            .AddModule(new AttributeProviderModule([.. new AssemblyTypesProbe().Assemblies, .. assemblies])).Build();
    }

    protected override ConnectionUrl CreateConnectionUrl() => new("oledb+accdb:///MsAccess/DubUrl.accdb", registry!);
    [Test]
    public async Task TableHasRows_UsesDesktopDriverQuery()
    {
        await using var database = new DatabaseUrl(CreateLiveConnectionUrl(), new(), DubUrl.Querying.NullQueryLogger.Instance);
        Assert.That(await database.Table("Customer").HasRowsAsync(), Is.True);
    }

    protected override string SelectFirstCustomerSql => "select [FullName] from [Customer] where [CustomerId]=1";
    protected override string SelectCustomerByIdSql => "select [FullName] from [Customer] where [CustomerId]=?";
}
