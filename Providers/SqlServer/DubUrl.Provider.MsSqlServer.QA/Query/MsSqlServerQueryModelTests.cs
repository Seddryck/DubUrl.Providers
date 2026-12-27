using DubUrl.Providers.QA.Contracts.Query;
using NUnit.Framework;

namespace DubUrl.Provider.MsSqlServer.QA.Query;

[TestFixture, Category("MsSqlServer")]
public sealed class MsSqlServerQueryModelTests : QueryModelContract
{
    protected override ConnectionUrl CreateLiveConnectionUrl(ConnectionUrlFactory factory)
        => factory.Instantiate(Environment.GetEnvironmentVariable("DUBURL_MSSQLSERVER_QA_URL") ?? MsSqlServerProviderTests.DatabaseUrl);
}
