using NUnit.Framework;

namespace DubUrl.Providers.Testing;

public partial class ProviderTableOperationTests
{
    [TestCase("postgresql", "\"orders\"")]
    [TestCase("sqlserver", "[orders]")]
    [TestCase("mysql", "`orders`")]
    [TestCase("sqlite", "\"orders\"")]
    [TestCase("duckdb", "orders")]
    [TestCase("excel", "[orders]")]
    [TestCase("text", "[orders]")]
    public void Exists_ReusesCoreZeroRowProjection(string alias, string expected)
    {
        var dialect = Dialects.Get(alias);
        var table = dialect.RenderTableName(new("orders"));
        Assert.That(dialect.TableSqlRenderer.RenderExists(table), Is.EqualTo($"SELECT 1 FROM {expected} WHERE 1 = 0"));
    }

    [Test]
    public void Exists_LeavesUnrelatedErrorsUnclassified()
    {
        foreach (var alias in new[] { "sqlite", "duckdb", "oracle", "sqlserver" })
            Assert.That(Dialects.Get(alias).TableSqlRenderer.IsMissingTable(new InvalidOperationException("Connection failed.")),
                Is.False, alias);
    }
}
