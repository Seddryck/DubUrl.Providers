using NUnit.Framework;

namespace DubUrl.Providers.Testing;

public partial class ProviderTableOperationTests
{
    [TestCase("db2", "TRUNCATE TABLE target IMMEDIATE")]
    [TestCase("duckdb", "TRUNCATE TABLE target")]
    [TestCase("hive", "TRUNCATE TABLE target")]
    [TestCase("mysql", "TRUNCATE TABLE target")]
    [TestCase("singlestore", "TRUNCATE TABLE target")]
    [TestCase("oracle", "TRUNCATE TABLE target")]
    [TestCase("postgresql", "TRUNCATE TABLE target CONTINUE IDENTITY RESTRICT")]
    [TestCase("cockroachdb", "TRUNCATE TABLE target RESTRICT")]
    [TestCase("questdb", "TRUNCATE TABLE target")]
    [TestCase("snowflake", "TRUNCATE TABLE target")]
    [TestCase("spark", "TRUNCATE TABLE target")]
    [TestCase("sqlserver", "TRUNCATE TABLE target")]
    [TestCase("trino", "TRUNCATE TABLE target")]
    [TestCase("mariadb", "TRUNCATE TABLE target")]
    [TestCase("timescale", "TRUNCATE TABLE target CONTINUE IDENTITY RESTRICT")]
    [TestCase("databricks", "TRUNCATE TABLE target")]
    public void Truncate_UsesNativeStatement(string alias, string expected)
        => Assert.That(Dialects.Get(alias).TableSqlRenderer.RenderTruncate("target"), Is.EqualTo(expected));

    [TestCase("access")]
    [TestCase("drill")]
    [TestCase("excel")]
    [TestCase("firebird")]
    [TestCase("cratedb")]
    [TestCase("sqlite")]
    [TestCase("teradata")]
    [TestCase("text")]
    public void Truncate_RejectsUnsupportedDialects(string alias)
        => Assert.Throws<NotSupportedException>(() => Dialects.Get(alias).TableSqlRenderer.RenderTruncate("target"));
}
