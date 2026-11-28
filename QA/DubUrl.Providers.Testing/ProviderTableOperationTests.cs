using DubUrl.Provider.Access.Sql;
using DubUrl.Provider.Db2.Sql;
using DubUrl.Provider.Drill.Sql;
using DubUrl.Provider.DuckDb.Sql;
using DubUrl.Provider.Excel.Sql;
using DubUrl.Provider.FirebirdSql.Sql;
using DubUrl.Provider.Hive.Sql;
using DubUrl.Provider.MySql.Sql;
using DubUrl.Provider.Oracle.Sql;
using DubUrl.Provider.PostgreSql.Sql;
using DubUrl.Provider.Snowflake.Sql;
using DubUrl.Provider.Spark.Sql;
using DubUrl.Provider.SqlServer.Sql;
using DubUrl.Provider.Sqlite.Sql;
using DubUrl.Provider.Teradata.Sql;
using DubUrl.Provider.Text.Sql;
using DubUrl.Provider.Trino.Sql;
using DubUrl.Querying.Dialects;
using NUnit.Framework;

namespace DubUrl.Providers.Testing;

public partial class ProviderTableOperationTests
{
    private static readonly IDialectRegistry Dialects = BuildDialects();

    private static IDialectRegistry BuildDialects()
    {
        var builder = new DialectRegistryBuilder();
        builder.AddDialect<MsAccessDialect>(["access"]);
        builder.AddDialect<Db2Dialect>(["db2"]);
        builder.AddDialect<DrillDialect>(["drill"]);
        builder.AddDialect<DuckDbDialect>(["duckdb"]);
        builder.AddDialect<MsExcelDialect>(["excel"]);
        builder.AddDialect<FirebirdSqlDialect>(["firebird"]);
        builder.AddDialect<HiveDialect>(["hive"]);
        builder.AddDialect<MySqlDialect>(["mysql", "mariadb"]);
        builder.AddDialect<SingleStoreDialect>(["singlestore"]);
        builder.AddDialect<OracleDialect>(["oracle"]);
        builder.AddDialect<PgsqlDialect>(["postgresql", "timescale"]);
        builder.AddDialect<CockRoachDialect>(["cockroachdb"]);
        builder.AddDialect<CrateDbDialect>(["cratedb"]);
        builder.AddDialect<QuestDbDialect>(["questdb"]);
        builder.AddDialect<SnowflakeDialect>(["snowflake"]);
        builder.AddDialect<SparkSqlDialect>(["spark"]);
        builder.AddDialect<TSqlDialect>(["sqlserver"]);
        builder.AddDialect<SqliteDialect>(["sqlite"]);
        builder.AddDialect<TeradataDialect>(["teradata"]);
        builder.AddDialect<TextDialect>(["text"]);
        builder.AddDialect<TrinoDialect>(["trino"]);
        builder.AddDialect<DatabricksSqlDialect>(["databricks"]);
        return builder.Build();
    }

    [TestCase("postgresql", "Order.Items", "Sales", null, null, "\"Sales\".\"Order.Items\"")]
    [TestCase("sqlserver", "Order]Items", "Sales", "SalesDb", null, "[SalesDb].[Sales].[Order]]Items]")]
    [TestCase("mysql", "Order`Items", null, "Sales", null, "`Sales`.`Order``Items`")]
    [TestCase("trino", "Order.Items", "sales", null, "warehouse", "\"warehouse\".\"sales\".\"Order.Items\"")]
    [TestCase("access", "Order Items", null, null, null, "[Order Items]")]
    [TestCase("excel", "Order Items$", null, null, null, "[Order Items$]")]
    [TestCase("text", "orders.csv", null, null, null, "[orders.csv]")]
    public void SelectAll_UsesCoreTemplateWithDialectQualifiedName(
        string alias, string name, string? schema, string? database, string? catalog, string expected)
    {
        var dialect = Dialects.Get(alias);
        var table = dialect.RenderTableName(new(name, schema, database, catalog));
        Assert.That(dialect.TableSqlRenderer.RenderSelectAll(table), Is.EqualTo($"SELECT * FROM {expected}"));
    }

    [TestCase("access")]
    [TestCase("excel")]
    [TestCase("text")]
    [TestCase("firebird")]
    [TestCase("questdb")]
    public void RenderTableName_RejectsUnsupportedSchema(string alias)
        => Assert.Throws<NotSupportedException>(() => Dialects.Get(alias).RenderTableName(new("orders", Schema: "sales")));

    [Test]
    public void RenderTableName_RejectsCatalogWithoutTrinoSchema()
        => Assert.Throws<NotSupportedException>(() => Dialects.Get("trino").RenderTableName(new("orders", Catalog: "warehouse")));
}
