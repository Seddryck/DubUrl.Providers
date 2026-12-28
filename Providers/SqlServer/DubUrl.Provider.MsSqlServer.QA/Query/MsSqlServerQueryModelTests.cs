using DubUrl.Providers.QA.Contracts.Query;
using NUnit.Framework;
using Q = DubUrl.QueryModel;

namespace DubUrl.Provider.MsSqlServer.QA.Query;

[TestFixture, Category("MsSqlServer")]
public sealed class MsSqlServerQueryModelTests : QueryModelContract
{
    protected override string YearEndTimestamp => "CAST('2024-12-31T23:59:58.900' AS datetime2)";
    protected override ConnectionUrl CreateLiveConnectionUrl(ConnectionUrlFactory factory)
        => factory.Instantiate(Environment.GetEnvironmentVariable("DUBURL_MSSQLSERVER_QA_URL") ?? MsSqlServerProviderTests.DatabaseUrl);

    [Test]
    public async Task OffsetExtractionUsesLocalDayAcrossUtcBoundary()
    {
        var local = new DateTimeOffset(2024, 2, 29, 0, 30, 0, TimeSpan.FromHours(2));
        var day = new Q.Extract(Q.Literal.From(local), Q.DatePart.Day, Q.ScalarType.DateTimeOffset);
        Assert.That(await Execute(day, null), Is.EqualTo(new[] { 29, 29, 29, 29 }));
    }
}
