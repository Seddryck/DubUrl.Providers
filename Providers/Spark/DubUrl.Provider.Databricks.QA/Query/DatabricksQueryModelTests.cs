using DubUrl.Provider.Databricks.QA.Connection;
using DubUrl.Provider.Odbc.Authentication;
using DubUrl.Providers.QA.Contracts.Query;
using NUnit.Framework;

namespace DubUrl.Provider.Databricks.QA.Query;

[TestFixture, Category("Live"), Category("ODBC")]
public sealed class DatabricksQueryModelTests : QueryModelContract
{
    protected override ConnectionUrl CreateLiveConnectionUrl(ConnectionUrlFactory factory)
    {
        var oauth = Environment.GetEnvironmentVariable("DATABRICKS_OAUTH_TOKEN");
        return string.IsNullOrWhiteSpace(oauth)
            ? factory.Instantiate(DatabricksWarehouse.Url).WithAuthentication(DatabricksWarehouse.Authentication)
            : factory.Instantiate(DatabricksWarehouse.Location).WithAuthentication(DatabricksAuthentication.OAuthAccessToken(oauth));
    }
}
