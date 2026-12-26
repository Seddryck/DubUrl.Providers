using DubUrl.Providers.QA.Contracts.Query;
using NUnit.Framework;

namespace DubUrl.Provider.Sqlite.QA.Query;

[TestFixture, Category("Sqlite")]
public sealed class SqliteQueryModelTests : QueryModelContract
{
    protected override ConnectionUrl CreateLiveConnectionUrl(ConnectionUrlFactory factory) => factory.Instantiate(SqliteTestDatabase.ConnectionUrl);
}
