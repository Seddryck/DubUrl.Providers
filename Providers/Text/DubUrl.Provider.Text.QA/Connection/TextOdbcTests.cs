using DubUrl.ProviderTesting;
using DubUrl.Providers.QA.Contracts.Connection;
using DubUrl.Providers.QA.Contracts.Query;
using NUnit.Framework;

namespace DubUrl.Provider.Text.QA.Connection;

[TestFixture, Category("Text"), NonParallelizable]
public sealed class TextOdbcTests : OdbcContract
{
    private static string CurrentDirectory => Path.GetDirectoryName(typeof(TextOdbcTests).Assembly.Location) + "\\";
    protected override string ConnectionUrl => $"odbc+csv:///Text?Defaultdir={CurrentDirectory}";
    [Test]
    public async Task TableHasRows_UsesDesktopDriverQuery()
    {
        await using var database = new DatabaseUrl(CreateLiveConnectionUrl(), new(), DubUrl.Querying.NullQueryLogger.Instance);
        Assert.That(await database.Table("Customer.csv").HasRowsAsync(), Is.True);
    }

    protected override string SelectFirstCustomerSql => "select FullName from Customer.csv where CustomerId=1";
    protected override string SelectCustomerByIdSql => "select FullName from Customer.csv where CustomerId=?";
}
