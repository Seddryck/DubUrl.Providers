using DubUrl.Querying.Templating;
using DubUrl.ProviderTesting;
using DubUrl.Providers.QA.Contracts.Connection;
using DubUrl.Providers.QA.Contracts.Query;
using NUnit.Framework;

namespace DubUrl.Provider.Sqlite.QA.Query;

[TestFixture]
[Category("Sqlite")]
public sealed class SqliteProviderTests : ProviderContract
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
    public async Task TableCountRows_ReturnsTheExactCount()
    {
        await using var database = new DatabaseUrl(ConnectionUrl);
        var target = database.Table("Customer");
        var expected = await database.ReadScalarAsync<long>("SELECT COUNT(*) FROM Customer");

        Assert.That(expected, Is.Positive);
        Assert.That(await target.CountRowsAsync(), Is.EqualTo(expected));
        Assert.That(await target.HasRowsAsync(), Is.True);
    }

    protected override bool SupportsSchemaDiscovery => true;
    protected override string ConnectionUrl => SqliteTestDatabase.ConnectionUrl;
    protected override string SelectFirstCustomerSql => "select FullName from Customer where CustomerId=1";
    protected override string SelectCustomerByIdSql => "select FullName from Customer where CustomerId=@CustId";
    protected override string SelectCustomerByPositionSql => "select FullName from Customer where CustomerId=($1)";
    protected override string SelectAllCustomersSql => "select * from Customer";
    protected override string SelectYoungestCustomersSql => "select CustomerId, FullName, BirthDate from Customer order by BirthDate desc limit $count$";
    protected override string SelectWhereCustomersTemplate => """
        select $fields:{field | $field; format="identity"$}; separator=", "$ from $table; format="identity"$
        where $clauses:{clause | $clause.Field; format="identity"$ $clause.Operator$ $clause.Value; format="value"$}; separator=" and "$
        """;
    protected override bool SupportsPositionalParameters => false;
    protected override bool SupportsDbReader => false;
}
