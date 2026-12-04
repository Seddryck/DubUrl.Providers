using System.Data;
using DubUrl.Provider.SqlServer.Sql;
using DubUrl.Querying.Dialects;
using DubUrl.Schema;
using NUnit.Framework;

namespace DubUrl.Provider.SqlServer.Tests.Schema;

public sealed class SqlServerSensitivityClassificationTests
{
    [TestCase(null)]
    [TestCase("db]name")]
    public void PlansClassificationAfterCreatingTheTargetTable(string? database)
    {
        var renderer = new SchemaScriptRenderer(Dialect(new Version(16, 0)));
        var plan = renderer.Plan(ClassifiedSchema(database, "Équipe's label"));
        var sql = plan[1].CommandText;
        if (database is not null)
        {
            Assert.That(sql, Does.StartWith("EXEC [db]]name].[sys].[sp_executesql] N'"));
            sql = sql["EXEC [db]]name].[sys].[sp_executesql] N'".Length..^2]
                .Replace("''", "'", StringComparison.Ordinal);
        }

        Assert.Multiple(() =>
        {
            Assert.That(renderer.SupportsColumnSensitivityClassifications, Is.True);
            Assert.That(plan[0].Operation, Is.EqualTo(SchemaSqlOperation.CreateTable));
            Assert.That(sql, Is.EqualTo("ADD SENSITIVITY CLASSIFICATION TO [sales].[customer]]s].[e]]mail] WITH (LABEL = N'Équipe''s label', RANK = HIGH);"));
        });
    }

    [Test]
    public void KnownOlderServerRejectsClassificationDuringPreflight()
    {
        var renderer = new SchemaScriptRenderer(Dialect(new Version(14, 0)));
        Assert.That(renderer.SupportsColumnSensitivityClassifications, Is.False);
        Assert.That(() => renderer.Plan(ClassifiedSchema(null, "Confidential")), Throws.TypeOf<NotSupportedException>());
    }

    [Test]
    public void RejectsClassificationValuesThatCannotFitTheCatalog()
    {
        var renderer = new SchemaScriptRenderer(Dialect(new Version(16, 0)));
        Assert.That(() => renderer.Plan(ClassifiedSchema(null, new string('x', 129))), Throws.TypeOf<NotSupportedException>());
    }

    private static TSqlDialect Dialect(Version version)
    {
        var builder = new DialectRegistryBuilder();
        builder.AddDialect<TSqlDialect>(["mssql"]);
        return builder.Build().Get<TSqlDialect>().WithServerVersion(version);
    }

    private static DubUrl.Schema.Schema ClassifiedSchema(string? database, string label)
        => new([new Table(new DatabaseObjectName("customer]s", "sales", database),
            [new Column("e]mail", DbType.Int32) { SensitivityClassification = new(label: label, rank: SensitivityRank.High) }])]);
}
