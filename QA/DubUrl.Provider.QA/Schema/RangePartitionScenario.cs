using System.Data;
using System.Data.Common;
using DubUrl.Schema;
using DubUrl.Schema.Constraints;
using NUnit.Framework;
using ForeignKeyConstraint = DubUrl.Schema.Constraints.ForeignKeyConstraint;
using SchemaModel = DubUrl.Schema.Schema;

namespace DubUrl.Providers.QA.Contracts.Schema;

public sealed class RangePartitionScenario
{
    private readonly DatabaseObjectName accounts;
    private readonly DatabaseObjectName references;

    public RangePartitionScenario(string prefix, string schema)
    {
        accounts = new(prefix + "_accounts", schema);
        references = new(prefix + "_refs", schema);
        Parent = new(prefix + "_parent", schema);
        BeforeBoundary = new(prefix + "_first", schema);
        FromBoundary = new(prefix + "_next", schema);
        Sequence = new(prefix + "_ticket", schema);
        Schema = Build();
    }

    public DatabaseObjectName Parent { get; }
    public DatabaseObjectName BeforeBoundary { get; }
    public DatabaseObjectName FromBoundary { get; }
    public DatabaseObjectName Sequence { get; }
    public SchemaModel Schema { get; }

    private SchemaModel Build()
    {
        var tenant = new Column("tenant", DbType.Int32);
        var day = new Column("day", DbType.Date);
        var sku = new Column("sku", DbType.Int32);
        var ticket = new Column("ticket", DbType.Int64, defaultExpression: ColumnDefaultExpression.NextSequenceValue(Sequence));
        var firstDate = new DateTime(2026, 1, 1);
        var boundary = firstDate.AddDays(1);
        var layout = new PartitionLayout(PartitionStrategy.Range, ["day", "tenant"],
        [
            new(BeforeBoundary, new RangePartitionBounds(new([firstDate, PartitionInfinity.Minimum]), new([boundary, PartitionInfinity.Minimum]))),
            new(FromBoundary, new RangePartitionBounds(new([boundary, PartitionInfinity.Minimum]), new([boundary.AddDays(1), PartitionInfinity.Minimum])))
        ], [new(Sequence, "sequence", PartitionSupportOwnership.Shared)]);
        var partitioned = new Table(Parent, [day, tenant, sku, ticket],
            [new PrimaryKeyConstraint([day, tenant, ticket]), new UniquenessConstraint([day, tenant, sku]),
             new ForeignKeyConstraint("account_fk", ["tenant"], accounts, ["tenant"])],
            null, null, null, null, layout);
        var inbound = new Table(references, [day, tenant, sku],
            [new ForeignKeyConstraint("purchase_fk", ["day", "tenant", "sku"], Parent, ["day", "tenant", "sku"])]);
        var account = new Table(accounts, [tenant], [new PrimaryKeyConstraint(tenant)]);
        return new([inbound, partitioned, account]);
    }

    public void VerifyRoutingAndConstraints(ConnectionUrl url, Func<DbConnection, DatabaseObjectName, string[]> routedChildNames,
        string noPartitionCode, string uniqueViolationCode, string foreignKeyViolationCode, Func<DbException, string> errorCode)
    {
        using var connection = (DbConnection)url.Open();
        var parent = Quote(url, Parent);
        var inbound = Quote(url, references);
        QaSql.Execute(connection, $"INSERT INTO {Quote(url, accounts)} (tenant) VALUES (1), (2)");
        VerifyFailure(connection, $"INSERT INTO {parent} (day, tenant, sku) VALUES (DATE '2025-12-31', 1, 10)", noPartitionCode, errorCode);
        QaSql.Execute(connection, $"INSERT INTO {parent} (day, tenant, sku) VALUES (DATE '2026-01-01', 1, 10), (DATE '2026-01-02', 1, 10)");
        VerifyFailure(connection, $"INSERT INTO {parent} (day, tenant, sku) VALUES (DATE '2026-01-03', 1, 20)", noPartitionCode, errorCode);
        VerifyFailure(connection, $"INSERT INTO {parent} (day, tenant, sku) VALUES (DATE '2026-01-02', 1, 10)", uniqueViolationCode, errorCode);
        VerifyFailure(connection, $"INSERT INTO {parent} (day, tenant, sku) VALUES (DATE '2026-01-02', 3, 30)", foreignKeyViolationCode, errorCode);
        QaSql.Execute(connection, $"INSERT INTO {inbound} (day, tenant, sku) VALUES (DATE '2026-01-02', 1, 10)");
        VerifyFailure(connection, $"INSERT INTO {inbound} (day, tenant, sku) VALUES (DATE '2026-01-02', 1, 20)", foreignKeyViolationCode, errorCode);
        Assert.That(routedChildNames(connection, Parent), Is.EqualTo(new[] { BeforeBoundary.Name, FromBoundary.Name }));
    }

    public IEnumerable<DatabaseObjectName> ManagedTables
        => Schema.Tables.Values.Select(table => table.Identity).Concat([BeforeBoundary, FromBoundary]);

    private static void VerifyFailure(DbConnection connection, string sql, string expected, Func<DbException, string> errorCode)
    {
        var exception = Assert.Catch<DbException>(() => QaSql.Execute(connection, sql));
        Assert.That(errorCode(exception!), Is.EqualTo(expected));
    }

    public static string Quote(ConnectionUrl url, DatabaseObjectName name)
        => url.Dialect.SchemaSqlRenderer.RenderObjectName(url.Dialect, name.Catalog, name.Database, name.Schema, name.Name);
}
