using NUnit.Framework;

namespace DubUrl.Providers.Testing;

public partial class ProviderTableOperationTests
{
    [TestCase("access", "SELECT TOP 1 * FROM target")]
    [TestCase("db2", "SELECT 1 FROM target FETCH FIRST 1 ROW ONLY")]
    [TestCase("drill", "SELECT 1 FROM target LIMIT 1")]
    [TestCase("duckdb", "SELECT 1 FROM target LIMIT 1")]
    [TestCase("excel", "SELECT TOP 1 * FROM target")]
    [TestCase("firebird", "SELECT FIRST 1 1 FROM target")]
    [TestCase("hive", "SELECT 1 FROM target LIMIT 1")]
    [TestCase("mysql", "SELECT 1 FROM target LIMIT 1")]
    [TestCase("singlestore", "SELECT 1 FROM target LIMIT 1")]
    [TestCase("oracle", "SELECT 1 FROM target WHERE ROWNUM <= 1")]
    [TestCase("postgresql", "SELECT 1 FROM target LIMIT 1")]
    [TestCase("cockroachdb", "SELECT 1 FROM target LIMIT 1")]
    [TestCase("cratedb", "SELECT 1 FROM target LIMIT 1")]
    [TestCase("questdb", "SELECT 1 FROM target LIMIT 1")]
    [TestCase("snowflake", "SELECT 1 FROM target LIMIT 1")]
    [TestCase("spark", "SELECT 1 FROM target LIMIT 1")]
    [TestCase("sqlserver", "SELECT TOP (1) 1 FROM target")]
    [TestCase("sqlite", "SELECT 1 FROM target LIMIT 1")]
    [TestCase("teradata", "SELECT TOP 1 1 FROM target")]
    [TestCase("text", "SELECT TOP 1 * FROM target")]
    [TestCase("trino", "SELECT 1 FROM target LIMIT 1")]
    [TestCase("mariadb", "SELECT 1 FROM target LIMIT 1")]
    [TestCase("timescale", "SELECT 1 FROM target LIMIT 1")]
    [TestCase("databricks", "SELECT 1 FROM target LIMIT 1")]
    public void HasRows_UsesDialectBoundedQuery(string alias, string expected)
        => Assert.That(Dialects.Get(alias).TableSqlRenderer.RenderHasRows("target"), Is.EqualTo(expected));
}
