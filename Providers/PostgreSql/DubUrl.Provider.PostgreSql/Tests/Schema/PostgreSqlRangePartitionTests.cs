using System.Data;
using DubUrl.Provider.PostgreSql.Sql;
using DubUrl.Querying.Dialects;
using DubUrl.Schema;
using DubUrl.Schema.Constraints;
using NUnit.Framework;
using ForeignKeyConstraint = DubUrl.Schema.Constraints.ForeignKeyConstraint;
using SchemaModel = DubUrl.Schema.Schema;

namespace DubUrl.Provider.PostgreSql.Tests.Schema;

public sealed class PostgreSqlRangePartitionTests
{
    private static readonly DatabaseObjectName Parent = new("sales; parent", "data");
    private static readonly DatabaseObjectName First = new("Open\"; range", "archive");
    private static readonly DatabaseObjectName Second = new("later", "archive");
    private static readonly DatabaseObjectName Sequence = new("ticket", "shared");

    [TestCase(PartitionSupportOwnership.Shared)]
    [TestCase(PartitionSupportOwnership.External)]
    public void PlansQualifiedCommandsInDeclarationOrderAndDropsOnlyTheParent(PartitionSupportOwnership ownership)
    {
        var table = CreateTable(
            [new(Second, new RangePartitionBounds(new([10]), new([20]))),
             new(First, new RangePartitionBounds(new([PartitionInfinity.Minimum]), new([10]))),
             new(new("other", "archive"), new DefaultPartitionBounds())],
            support: [new(Sequence, "sequence", ownership)]);
        var schema = new SchemaModel([table]);
        var renderer = new SchemaScriptRenderer(Dialect(17), SchemaCreationOptions.DropIfExists);
        var plan = renderer.Plan(schema);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(renderer.Plan(schema), Is.EqualTo(plan));
            Assert.That(plan.Select(command => command.Operation), Is.EqualTo(new[]
            {
                SchemaSqlOperation.DropTable, SchemaSqlOperation.CreateTable, SchemaSqlOperation.CreateTable,
                SchemaSqlOperation.CreateTable, SchemaSqlOperation.CreateTable
            }));
            Assert.That(plan[0].CommandText, Does.Contain("DROP TABLE IF EXISTS \"data\".\"sales; parent\""));
            Assert.That(plan[1].CommandText, Does.Contain("PARTITION BY RANGE (\"key\");").And.Contain("nextval"));
            Assert.That(plan[2].CommandText, Does.Contain("FOR VALUES FROM (10) TO (20)"));
            Assert.That(plan[3].CommandText, Is.EqualTo("CREATE TABLE \"archive\".\"Open\"\"; range\" PARTITION OF \"data\".\"sales; parent\" FOR VALUES FROM (MINVALUE) TO (10);"));
            Assert.That(plan[4].CommandText, Does.EndWith(" DEFAULT;"));
            Assert.That(renderer.PlanDrop(schema), Is.EqualTo(plan.Take(1)));
        }
    }

    [Test]
    public void HandlesLexicographicBoundsAndPortableDates()
    {
        var start = new DateTime(2026, 1, 1);
        var columns = new[] { new Column("day", DbType.Date), new Column("key", DbType.Int16) };
        var layout = new PartitionLayout(PartitionStrategy.Range, ["day", "key"],
            [new(First, new RangePartitionBounds(new([start, PartitionInfinity.Minimum]), new([start.AddDays(1), PartitionInfinity.Minimum])))]);
        var table = new Table(Parent, columns, [new PrimaryKeyConstraint(columns)], null, null, null, null, layout);

        var sql = new SchemaScriptRenderer(Dialect(17)).Plan(new([table]));
        Assert.That(sql[1].CommandText, Does.EndWith("FROM (DATE '2026-01-01', MINVALUE) TO (DATE '2026-01-02', MINVALUE);"));
        Assert.That(sql[0].CommandText, Does.Contain("PARTITION BY RANGE (\"day\", \"key\")"));
    }

    [TestCase(null)]
    [TestCase(16)]
    [TestCase(18)]
    public void RejectsUnqualifiedVersions(int? major)
    {
        var schema = new SchemaModel([CreateTable([new(First, Bounds())])]);
        Assert.That(() => new SchemaScriptRenderer(Dialect(major)).Plan(schema),
            Throws.TypeOf<NotSupportedException>().With.Message.Contains("qualified for PostgreSQL 17"));
    }

    [TestCase(PartitionStrategy.Hash)]
    [TestCase(PartitionStrategy.List)]
    public void RejectsUnqualifiedStrategies(PartitionStrategy strategy)
    {
        PartitionBounds bounds = strategy == PartitionStrategy.Hash ? new HashPartitionBounds(2, 0)
            : new ListPartitionBounds([new([1])]);
        var table = CreateTable([new(First, bounds)], strategy: strategy);
        Assert.That(() => new SchemaScriptRenderer(Dialect(17)).Plan(new([table])),
            Throws.TypeOf<NotSupportedException>().With.Message.Contains("range partition strategy only"));
    }

    [TestCase("overlap", "cannot overlap")]
    [TestCase("empty", "strictly below")]
    [TestCase("inclusive", "exclusive upper bound")]
    [TestCase("type", "signed integer type")]
    [TestCase("overflow", "signed integer type")]
    [TestCase("unqualified", "explicit schema")]
    [TestCase("identifier", "63 UTF-8 bytes")]
    public void RejectsInvalidNativeBoundsAndNames(string scenario, string diagnostic)
    {
        TablePartition[] children = scenario switch
        {
            "overlap" => [new(First, Bounds()), new(Second, new RangePartitionBounds(new([9]), new([20])))],
            "empty" => [new(First, new RangePartitionBounds(new([0]), new([0])))],
            "inclusive" => [new(First, new RangePartitionBounds(new([0]), new([10]), UpperInclusive: true))],
            "type" => [new(First, new RangePartitionBounds(new(["0"]), new([10])))],
            "overflow" => [new(First, new RangePartitionBounds(new([0]), new([long.MaxValue])))],
            "unqualified" => [new(new("p"), Bounds())],
            _ => [new(new(new string('é', 32), "archive"), Bounds())]
        };
        var schema = new SchemaModel([CreateTable(children)]);
        Assert.That(() => new SchemaScriptRenderer(Dialect(17)).Plan(schema),
            Throws.TypeOf<NotSupportedException>().With.Message.Contains(diagnostic));
    }

    [Test]
    public void RejectsAnInfinityMarkerFollowedByAFiniteComponent()
    {
        var columns = new[] { new Column("tenant", DbType.Int32), new Column("key", DbType.Int32) };
        var layout = new PartitionLayout(PartitionStrategy.Range, ["tenant", "key"],
            [new(First, new RangePartitionBounds(new([PartitionInfinity.Minimum, 1]), new([10, 0])))]);
        var table = new Table(Parent, columns, null, null, null, null, null, layout);

        Assert.That(() => new SchemaScriptRenderer(Dialect(17)).Plan(new([table])),
            Throws.TypeOf<NotSupportedException>().With.Message.Contains("every later component"));
    }

    [Test]
    public void RejectsAUniqueIndexThatOmitsThePartitionKey()
    {
        var table = CreateTable([new(First, Bounds())]);
        var index = new DubUrl.Schema.Index(new("unique_id"), Parent, [new("id")], isUnique: true);

        Assert.That(() => new SchemaScriptRenderer(Dialect(17)).Plan(new([table], [index])),
            Throws.TypeOf<NotSupportedException>().With.Message.Contains("must include all partition columns"));
    }

    [Test]
    public void RejectsAForeignKeyToAnIncompletePartitionedKey()
    {
        var table = CreateTable([new(First, Bounds())]);
        var dependent = new Table("dependent", [new Column("id", DbType.Int32)],
            [new ForeignKeyConstraint("fk", ["id"], Parent, ["id"])]);
        var renderer = new SchemaScriptRenderer(Dialect(17));

        Assert.That(() => renderer.Plan(new([table, dependent])),
            Throws.TypeOf<NotSupportedException>().With.Message.Contains("must reference a declared primary or unique constraint"));
    }

    [Test]
    public void RejectsAReferenceToAUniqueIndexThatWouldBeCreatedTooLate()
    {
        var table = CreateTable([new(First, Bounds())]);
        var target = new Table("reference", [new Column("id", DbType.Int32)]);
        var key = new ForeignKeyConstraint("fk", ["id"], target.Identity, ["id"]);
        var parent = new Table(Parent, table.Columns.Values.ToArray(), [key], null, null, null, null, table.Partitioning);
        var index = new DubUrl.Schema.Index("unique_id", target.Name, [new("id")], isUnique: true);

        Assert.That(() => new SchemaScriptRenderer(Dialect(17)).Plan(new([parent, target], [index])),
            Throws.TypeOf<NotSupportedException>().With.Message.Contains("must reference a declared primary or unique constraint"));
    }

    [Test]
    public void RejectsAReplacementWhoseForeignKeyCyclePreventsDependencyOrderedDrop()
    {
        var reference = new DatabaseObjectName("reference");
        var key = new Column("key", DbType.Int32);
        var id = new Column("id", DbType.Int32);
        var layout = new PartitionLayout(PartitionStrategy.Range, ["key"], [new(First, Bounds())]);
        var parent = new Table(Parent, [key, id],
            [new PrimaryKeyConstraint([key, id]), new ForeignKeyConstraint("outgoing", ["id"], reference, ["id"])],
            null, null, null, null, layout);
        var dependent = new Table(reference, [key, id],
            [new PrimaryKeyConstraint(id), new ForeignKeyConstraint("incoming", ["key", "id"], Parent, ["key", "id"])]);
        var renderer = new SchemaScriptRenderer(Dialect(17), SchemaCreationOptions.DropIfExists);

        Assert.That(() => renderer.Plan(new([parent, dependent])),
            Throws.TypeOf<NotSupportedException>().With.Message.Contains("acyclic foreign-key dependencies"));
    }

    [TestCase(PartitionSupportOwnership.TableOwned, "sequence", true)]
    [TestCase(PartitionSupportOwnership.External, "placement", true)]
    [TestCase(PartitionSupportOwnership.External, "sequence", false)]
    public void RejectsOwnershipOrSupportDependenciesItCannotHonor(PartitionSupportOwnership ownership, string kind, bool referenced)
    {
        var name = referenced ? Sequence : new DatabaseObjectName("unreferenced", "shared");
        var table = CreateTable([new(First, Bounds())], support: [new(name, kind, ownership)]);

        Assert.That(() => new SchemaScriptRenderer(Dialect(17)).Plan(new([table])),
            Throws.TypeOf<NotSupportedException>().With.Message.Contains("external or shared sequences"));
    }

    private static Table CreateTable(TablePartition[] children, PartitionSupportObject[]? support = null,
        PartitionStrategy strategy = PartitionStrategy.Range)
    {
        var key = new Column("key", DbType.Int32);
        var id = new Column("id", DbType.Int32, defaultExpression: ColumnDefaultExpression.NextSequenceValue(Sequence));
        return new(Parent, [key, id], [new PrimaryKeyConstraint([key, id])], null, null, null, null,
            new(strategy, [key.Name], children, support));
    }

    private static RangePartitionBounds Bounds() => new(new([0]), new([10]));

    private static PgsqlDialect Dialect(int? major)
    {
        var builder = new DialectRegistryBuilder();
        builder.AddDialect<PgsqlDialect>(["pgsql"]);
        var dialect = builder.Build().Get<PgsqlDialect>();
        return major is { } version ? dialect.WithServerVersion(new Version(version, 0)) : dialect;
    }
}
