using DubUrl.Provider.FirebirdSql.Sql;
using NUnit.Framework;

namespace DubUrl.Providers.Testing;

public partial class ProviderTableOperationTests
{
    [TestCase("db2", "SELECT COUNT_BIG(*) FROM target")]
    [TestCase("drill", "SELECT COUNT(*) FROM target")]
    [TestCase("duckdb", "SELECT COUNT(*) FROM target")]
    [TestCase("excel", "SELECT COUNT(*) FROM target")]
    [TestCase("firebird", "SELECT COUNT(*) FROM target")]
    [TestCase("hive", "SELECT COUNT(*) FROM target")]
    [TestCase("mysql", "SELECT COUNT(*) FROM target")]
    [TestCase("singlestore", "SELECT COUNT(*) FROM target")]
    [TestCase("oracle", "SELECT COUNT(*) FROM target")]
    [TestCase("postgresql", "SELECT COUNT(*) FROM target")]
    [TestCase("cockroachdb", "SELECT COUNT(*) FROM target")]
    [TestCase("cratedb", "SELECT COUNT(*) FROM target")]
    [TestCase("questdb", "SELECT COUNT() FROM target")]
    [TestCase("snowflake", "SELECT COUNT(*) FROM target")]
    [TestCase("spark", "SELECT COUNT(*) FROM target")]
    [TestCase("sqlserver", "SELECT COUNT_BIG(*) FROM target")]
    [TestCase("sqlite", "SELECT COUNT(*) FROM target")]
    [TestCase("teradata", "SELECT CAST(COUNT(*) AS BIGINT) FROM target")]
    [TestCase("trino", "SELECT COUNT(*) FROM target")]
    [TestCase("mariadb", "SELECT COUNT(*) FROM target")]
    [TestCase("timescale", "SELECT COUNT(*) FROM target")]
    [TestCase("databricks", "SELECT COUNT(*) FROM target")]
    public void CountRows_UsesExactDialectAggregate(string alias, string expected)
        => Assert.That(Dialects.Get(alias).TableSqlRenderer.RenderCountRows("target"), Is.EqualTo(expected));

    [TestCase("access")]
    [TestCase("text")]
    public void CountRows_RejectsRoutesWithoutAnExactCount(string alias)
        => Assert.Throws<NotSupportedException>(() => Dialects.Get(alias).TableSqlRenderer.RenderCountRows("target"));

    [Test]
    public void CountRows_RejectsExplicitLegacyFirebirdVersionWithNarrowCount()
    {
        var dialect = ((FirebirdSqlDialect)Dialects.Get("firebird")).WithServerVersion(new Version(2, 5));
        Assert.Throws<NotSupportedException>(() => dialect.TableSqlRenderer.RenderCountRows("target"));
    }
}
