using System.Data.Common;
using Oracle.ManagedDataAccess.Client;
using DubUrl.Providers.QA.Contracts.Query;
using NUnit.Framework;

namespace DubUrl.Provider.Oracle.QA.Query;

[TestFixture, Category("Oracle")]
public sealed class OracleQueryModelTests : QueryModelContract
{
    protected override ConnectionUrl CreateLiveConnectionUrl(ConnectionUrlFactory factory) => factory.Instantiate(OracleTestDatabase.ConnectionUrl);
    protected override bool EmptyTextIsNull => true;
    protected override string FromClause => " FROM dual";

    public override void RegisterProviderFactories()
    {
        DbProviderFactories.RegisterFactory("Oracle.ManagedDataAccess", OracleClientFactory.Instance);
        base.RegisterProviderFactories();
    }
}
