using DubUrl.Mapping;
using DubUrl.Provider.PostgreSql.Sql;
using DubUrl.ProviderTesting;
using DubUrl.Querying.Templating;
using DubUrl.Providers.QA.Contracts.Connection;
using DubUrl.Providers.QA.Contracts.Query;
using NUnit.Framework;

namespace DubUrl.Provider.PostgreSql.QA.Query;

[TestFixture]
[Category("Postgresql")]
public sealed class PostgreSqlProviderTests : ProviderContract
{
    [TestCase(null, 1, 7200, SqlTimeUnit.Seconds)]
    [TestCase("public", 2, 120, SqlTimeUnit.Minutes)]
    [TestCase(null, 1, 1, SqlTimeUnit.Months)]
    public void PredicateTemplate_CombinesAllFourPredicates(string? key, int expected, int amount, SqlTimeUnit unit)
    {
        var registry = new ProviderCatalogBuilder()
            .AddModule(new AttributeProviderModule([typeof(PgsqlDialect).Assembly])).Build();
        using var database = new DatabaseUrl(new ConnectionUrlFactory(registry), ConnectionUrl);
        var template = database.CreateTemplate("""
            SELECT id
            FROM (VALUES
                (1, NULL, '{"customer":{"id":null}}'::jsonb, TIMESTAMPTZ '2024-03-10 07:00Z', 'A%'),
                (2, 'public', '{"customer":{"id":42}}'::jsonb, TIMESTAMPTZ '2024-03-10 08:00Z', 'a%'),
                (3, NULL, '{"customer":{"id":1}}'::jsonb, TIMESTAMPTZ '2024-03-10 09:00Z', 'A%'),
                (4, NULL, '{"customer":[{"id":1}]}'::jsonb, TIMESTAMPTZ '2024-03-10 08:00Z', 'A%'),
                (5, NULL, '{"customer":{"id":1}}'::jsonb, TIMESTAMPTZ '2024-03-10 08:00Z', 'AX')
            ) AS events(id, external_id, payload, ts, tag)
            WHERE $externalId; format="predicate"$ AND $hasCustomer; format="predicate"$
              AND $inWindow; format="predicate"$ AND $matchTag; format="predicate"$
            """);
        var parameters = new Dictionary<string, object?>
        {
            ["externalId"] = SqlPredicate.NullSafeEquals(new SqlColumn("external_id"), new TemplateParameter(key, System.Data.DbType.String)),
            ["hasCustomer"] = SqlPredicate.JsonPathExists(new SqlColumn("payload"), "$.customer.id"),
            ["inWindow"] = SqlPredicate.WithinLast(new SqlColumn("ts"), amount, unit,
                new DateTimeOffset(2024, 3, 10, 9, 0, 0, TimeSpan.Zero)),
            ["matchTag"] = SqlPredicate.LikeIgnoreCase(new SqlColumn("tag"), "a!%")
        };

        var result = (IDictionary<string, object?>)database.ReadMultiple(template, parameters).Single();
        Assert.That(result["id"], Is.EqualTo(expected));
    }

    protected override bool SupportsSchemaDiscovery => true;
    protected override string ConnectionUrl => PostgreSqlTestDatabase.ConnectionUrl;
    protected override string CliTableName => "\"Customer\"";
    protected override string SelectFirstCustomerSql => "select \"FullName\" from \"Customer\" where \"CustomerId\"=1";
    protected override string SelectCustomerByIdSql => "select \"FullName\" from \"Customer\" where \"CustomerId\"=@CustId";
    protected override string SelectCustomerByPositionSql => "select \"FullName\" from \"Customer\" where \"CustomerId\"=($1)";
    protected override string SelectAllCustomersSql => "select * from \"Customer\"";
    protected override string SelectYoungestCustomersSql => "select * from \"Customer\" order by \"BirthDate\" desc limit $count$";
    protected override string SelectWhereCustomersTemplate => """
        select $fields:{field | $field; format="identity"$}; separator=", "$ from $table; format="identity"$
        where $clauses:{clause | $clause.Field; format="identity"$ $clause.Operator$ $clause.Value; format="value"$}; separator=" and "$
        """;
}
