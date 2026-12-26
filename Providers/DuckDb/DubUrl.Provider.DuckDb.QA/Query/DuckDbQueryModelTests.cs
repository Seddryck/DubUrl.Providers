using DubUrl.Providers.QA.Contracts.Query;
using NUnit.Framework;

namespace DubUrl.Provider.DuckDb.QA.Query;

[TestFixture, Category("DuckDB"), NonParallelizable]
public sealed class DuckDbQueryModelTests : QueryModelContract
{
    protected override ConnectionUrl CreateLiveConnectionUrl(ConnectionUrlFactory factory) => factory.Instantiate(DuckDbTestDatabase.ConnectionUrl);
}
