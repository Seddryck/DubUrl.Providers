using DubUrl.ProviderTesting;
using DubUrl.Providers.QA.Contracts.Connection;
using DubUrl.Providers.QA.Contracts.Query;
using NUnit.Framework;

namespace DubUrl.Provider.Sqlite.QA.Query;

[TestFixture]
[Category("Sqlite")]
public sealed class SqliteProviderTests : ProviderContract
{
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
