using DubUrl.Providers.QA.Contracts.Query;
using NUnit.Framework;

namespace DubUrl.Provider.PostgreSql.QA.Query;

[TestFixture, Category("Postgresql")]
public sealed class PostgreSqlQueryModelTests : QueryModelContract
{
    protected override ConnectionUrl CreateLiveConnectionUrl(ConnectionUrlFactory factory) => factory.Instantiate(PostgreSqlTestDatabase.ConnectionUrl);
}
