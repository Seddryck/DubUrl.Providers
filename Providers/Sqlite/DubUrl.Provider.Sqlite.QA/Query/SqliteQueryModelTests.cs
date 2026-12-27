using DubUrl.Providers.QA.Contracts.Query;
using NUnit.Framework;

namespace DubUrl.Provider.Sqlite.QA.Query;

[TestFixture, Category("Sqlite")]
public sealed class SqliteQueryModelTests : QueryModelContract
{
    protected override string YearEndTimestamp => "'2024-12-31 23:59:58.900'";
    protected override ConnectionUrl CreateLiveConnectionUrl(ConnectionUrlFactory factory) => factory.Instantiate(SqliteTestDatabase.ConnectionUrl);
}
