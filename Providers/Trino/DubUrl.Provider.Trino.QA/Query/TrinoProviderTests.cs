using DubUrl.ProviderTesting;
using DubUrl.Providers.QA.Contracts.Connection;
using DubUrl.Providers.QA.Contracts.Query;
using NUnit.Framework;
namespace DubUrl.Provider.Trino.QA.Query;
[TestFixture, Category("Trino"), NonParallelizable]
public sealed class TrinoProviderTests : ProviderContract
{
    [Test]
    public async Task TableTruncate_UsesPostgreSqlBackedCatalog()
    {
        await using var database = new DatabaseUrl(ConnectionUrl);
        await using var setup = await CreateLiveConnectionUrl().OpenAsync();
        await using var command = setup.CreateCommand();
        var name = $"duburl_truncate_{Guid.NewGuid():N}";
        var target = database.Table(name, schema: "public", catalog: "pg");

        command.CommandText = $"CREATE TABLE pg.public.{name} (item INTEGER)";
        await command.ExecuteNonQueryAsync();
        try
        {
            command.CommandText = $"INSERT INTO pg.public.{name} VALUES (1)";
            await command.ExecuteNonQueryAsync();
            Assert.That(await target.CountRowsAsync(), Is.EqualTo(1));
            await using (var reader = await target.SelectAllAsync())
                Assert.That(await reader.ReadAsync(), Is.True);

            await target.TruncateAsync();

            Assert.That(await target.ExistsAsync(), Is.True);
            Assert.That(await target.HasRowsAsync(), Is.False);
        }
        finally
        {
            command.CommandText = $"DROP TABLE pg.public.{name}";
            await command.ExecuteNonQueryAsync();
        }
    }

    protected override string ConnectionUrl => "trino://localhost:8080/pg/public?UseSsl=false";
    protected override string CliTableName => "customer";
    protected override string SelectFirstCustomerSql => "select FullName from Customer where CustomerId=1";
    protected override string SelectCustomerByIdSql => string.Empty;
    protected override string SelectCustomerByPositionSql => string.Empty;
    protected override string SelectAllCustomersSql => "select * from Customer";
    protected override string SelectYoungestCustomersSql => string.Empty;
    protected override string SelectWhereCustomersTemplate => """
        select $fields:{field | "$field$"}; separator=", "$ from "Customer"
        where $clauses:{clause | "$clause.Field$" $clause.Operator$ $clause.Value;format="value"$}; separator=" and "$
        """;
    protected override bool SupportsNamedParameters => false;
    protected override bool SupportsPositionalParameters => false;
    protected override bool SupportsDapper => false;
    protected override bool SupportsDapperRepository => false;
    protected override bool SupportsDbReader => false;
    protected override bool SupportsYoungestCustomers => false;
}
