using DubUrl.Providers.QA.Contracts.Query;
using NUnit.Framework;

namespace DubUrl.Provider.FlightSql.QA;

[TestFixture(false)]
[TestFixture(true)]
[NonParallelizable]
public sealed class FlightSqlProviderTests(bool tls) : ProviderContract
{
    public override void RegisterProviderFactories()
    {
        FlightSqlFixture.Require();
        base.RegisterProviderFactories();
    }

    protected override string ConnectionUrl => FlightSqlFixture.Url(tls);
    protected override string SelectFirstCustomerSql => "select FullName from Customer where CustomerId=1";
    protected override string SelectCustomerByIdSql => string.Empty;
    protected override string SelectCustomerByPositionSql => "select FullName from Customer where CustomerId=?";
    protected override string SelectAllCustomersSql => "select CustomerId, FullName, BirthDate from Customer";
    protected override string SelectYoungestCustomersSql => "select * from Customer order by BirthDate desc limit $count$";
    protected override string SelectWhereCustomersTemplate => """
        select $fields:{field | $field; format="identity"$}; separator=", "$ from $table; format="identity"$
        where $clauses:{clause | $clause.Field; format="identity"$ $clause.Operator$ $clause.Value; format="value"$}; separator=" and "$
        """;

    // The shared contract binds without Prepare; the Go Flight SQL driver requires it.
    protected override bool SupportsPositionalParameters => false;
    protected override bool SupportsNamedParameters => false;
    // The shared ADBC reader does not accept Dapper's SequentialAccess flag.
    protected override bool SupportsDapper => false;
    protected override bool SupportsDapperRepository => false;
    protected override bool SupportsInterval => false;
}
