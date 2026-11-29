using DubUrl.Querying.Templating;
using System.Data;
using DubUrl.BulkCopy;
using DubUrl.ProviderTesting;
using DubUrl.Providers.QA.Contracts.Connection;
using DubUrl.Providers.QA.Contracts.Query;
using Moq;
using NUnit.Framework;

namespace DubUrl.Provider.DuckDb.QA.Query;

[TestFixture, Category("DuckDB"), NonParallelizable]
public sealed class DuckDbProviderTests : ProviderContract
{
    [TestCase(null, 1, 2)]
    [TestCase("alpha", 2, 1)]
    [TestCase("absent", 0, 3)]
    public void PredicateTemplate_NullSafeEqualsAndNegation(string? value, int matched, int rejected)
    {
        const string data = "SELECT 1 AS id, CAST(NULL AS VARCHAR(20)) AS filter_value UNION ALL SELECT 2, 'alpha' UNION ALL SELECT 3, 'alpha'";
        var predicate = SqlPredicate.NullSafeEquals(new SqlColumn("filter_value"), new TemplateParameter(value, System.Data.DbType.String));

        Assert.That(ReadPredicateRows(data, predicate), Is.EqualTo(matched));
        Assert.That(ReadPredicateRows(data, predicate, negate: true), Is.EqualTo(rejected));
    }

    [TestCase("$.customer.id", 2, 3)]
    [TestCase("$.customer.items[0]", 1, 4)]
    [TestCase("$.customer.missing", 0, 5)]
    public void PredicateTemplate_JsonPathExists(string path, int matched, int rejected)
    {
        const string data = """
            SELECT 1 AS id, '{"customer":{"id":null,"items":[null]}}' AS filter_value
            UNION ALL SELECT 2, '{"customer":{"id":42}}'
            UNION ALL SELECT 3, '{"customer":{}}'
            UNION ALL SELECT 4, NULL
            UNION ALL SELECT 5, '{}'
            """;
        var predicate = SqlPredicate.JsonPathExists(new SqlColumn("filter_value"), path);

        Assert.That(ReadPredicateRows(data, predicate), Is.EqualTo(matched));
        Assert.That(ReadPredicateRows(data, predicate, negate: true), Is.EqualTo(rejected));
    }

    private int ReadPredicateRows(string data, SqlPredicate predicate, bool negate = false)
    {
        using var database = new DatabaseUrl(ConnectionUrl);
        var sql = $"SELECT id FROM ({data}) AS inputs WHERE " + (negate ? "NOT " : string.Empty)
            + "$filter; format=\"predicate\"$";
        return database.ReadMultiple(database.CreateTemplate(sql),
            new Dictionary<string, object?> { ["filter"] = predicate }).Count();
    }

    [Test]
    public async Task TableExists_UsesQueryAndRecognizesMissingTarget()
    {
        await using var database = new DatabaseUrl(ConnectionUrl);
        Assert.That(await database.Table("Customer").ExistsAsync(), Is.True);
        Assert.That(await database.Table("duburl_missing_table_probe").ExistsAsync(), Is.False);
    }

    [Test]
    public async Task TableTruncate_EmptiesOnlyTheTargetTable()
    {
        await using var source = new ConnectionSourceUrl("duckdb://memory").Create(new()
        {
            ReuseMode = ConnectionReuseMode.RetainedExclusive
        });
        await using var database = new DatabaseUrl(source);
        await using (await database.ExecuteReaderAsync("CREATE TABLE target (item INTEGER)")) { }
        await using (await database.ExecuteReaderAsync("CREATE TABLE other_table (item INTEGER)")) { }
        await using (await database.ExecuteReaderAsync("INSERT INTO target VALUES (1), (2)")) { }
        await using (await database.ExecuteReaderAsync("INSERT INTO other_table VALUES (3)")) { }

        var target = database.Table("target");
        Assert.That(await target.CountRowsAsync(), Is.EqualTo(2));
        await target.TruncateAsync();

        Assert.Multiple(() =>
        {
            Assert.That(target.Exists(), Is.True);
            Assert.That(target.HasRows(), Is.False);
            Assert.That(database.Table("other_table").CountRows(), Is.EqualTo(1));
        });
    }

    protected override bool SupportsSchemaDiscovery => true;
    protected override bool SupportsBulkCopy => true;
    protected override string ConnectionUrl => DuckDbTestDatabase.ConnectionUrl;
    protected override string SelectFirstCustomerSql => "select FullName from Customer where CustomerId=1";
    protected override string SelectCustomerByIdSql => string.Empty;
    protected override string SelectCustomerByPositionSql => "select FullName from Customer where CustomerId=($1)";
    protected override string SelectAllCustomersSql => "select * from Customer";
    protected override string SelectYoungestCustomersSql => "select CustomerId, FullName, cast(BirthDate as DateTime) as \"BirthDate\" from Customer order by BirthDate desc limit $count$";
    protected override string SelectWhereCustomersTemplate => """
        select $fields:{field | $field; format="identity"$}; separator=", "$ from $table; format="identity"$
        where $clauses:{clause | $clause.Field; format="identity"$ $clause.Operator$ $clause.Value; format="value"$}; separator=" and "$
        """;
    protected override bool SupportsNamedParameters => false;
    protected override bool SupportsInterval => false;

    [Test]
    public void BulkCopy()
    {
        var connection = new ConnectionUrl(ConnectionUrl);
        using (var setupConnection = connection.Open()) { using var setupCommand = setupConnection.CreateCommand(); setupCommand.CommandText = "DROP TABLE IF EXISTS Sales; CREATE TABLE Sales (id INTEGER, amount DECIMAL(10,2));"; setupCommand.ExecuteNonQuery(); }
        var index = 0;
        var reader = new Mock<IDataReader>();
        reader.Setup(x => x.Read()).Returns(new Queue<bool>([true, true, true, false]).Dequeue);
        reader.SetupGet(x => x.FieldCount).Returns(2);
        reader.Setup(x => x[0]).Returns(() => ++index);
        reader.Setup(x => x[1]).Returns(new Queue<decimal>([10.2m, 105.23m, 1500m]).Dequeue);
        connection.BulkCopy("Sales", reader.Object);
        using var db = connection.Open(); using var command = db.CreateCommand(); command.CommandText = "SELECT COUNT(*) FROM Sales;";
        Assert.That(command.ExecuteScalar(), Is.EqualTo(3));
    }

}
