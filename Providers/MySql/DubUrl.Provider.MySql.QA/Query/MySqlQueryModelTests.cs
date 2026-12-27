using DubUrl.Providers.QA.Contracts.Query;
using NUnit.Framework;

namespace DubUrl.Provider.MySql.QA.Query;

[TestFixture, Category("MySQL")]
public sealed class MySqlQueryModelTests : QueryModelContract
{
    protected override ConnectionUrl CreateLiveConnectionUrl(ConnectionUrlFactory factory)
        => factory.Instantiate(Environment.GetEnvironmentVariable("DUBURL_MYSQL_QA_URL") ?? MySqlProviderTests.DatabaseUrl);
}
