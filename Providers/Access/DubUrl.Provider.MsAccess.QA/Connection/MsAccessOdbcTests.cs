using DubUrl.ProviderTesting;
using DubUrl.Providers.QA.Contracts.Connection;
using DubUrl.Providers.QA.Contracts.Query;
using NUnit.Framework;

namespace DubUrl.Provider.MsAccess.QA.Connection;

[TestFixture, Category("MsAccess"), NonParallelizable]
public sealed class MsAccessOdbcTests : OdbcContract
{
    private static string CurrentDirectory => Path.GetDirectoryName(typeof(MsAccessOdbcTests).Assembly.Location) + "\\";
    protected override string ConnectionUrl => $"odbc+accdb:///MsAccess/DubUrl.accdb?Defaultdir={CurrentDirectory}";
    [Test]
    public async Task TableHasRows_UsesDesktopDriverQuery()
    {
        await using var database = new DatabaseUrl(CreateLiveConnectionUrl(), new(), DubUrl.Querying.NullQueryLogger.Instance);
        Assert.That(await database.Table("Customer").HasRowsAsync(), Is.True);
    }

    protected override string SelectFirstCustomerSql => "select [FullName] from [Customer] where [CustomerId]=1";
    protected override string SelectCustomerByIdSql => "select [FullName] from [Customer] where [CustomerId]=?";
}
