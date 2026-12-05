using System.Data.Common;
using DubUrl.Discovery;
using DubUrl.Mapping;
using DubUrl.Provider.PostgreSql.Sql;
using DubUrl.Providers.QA.Contracts.Schema;
using DubUrl.Querying.Dialects;
using DubUrl.Schema;
using Npgsql;
using NUnit.Framework;

namespace DubUrl.Provider.PostgreSql.QA;

public sealed partial class PostgreSqlSchemaTests
{
    [Test]
    [Category("PublicCommandPlan")]
    public async Task PublicRangePlanRoutesBoundsAndPreservesSharedSequence()
    {
        DbProviderFactories.RegisterFactory("Npgsql", NpgsqlFactory.Instance);
        var registry = new ProviderCatalogBuilder().AddModule(new AttributeProviderModule(typeof(PgsqlDialect).Assembly)).Build();
        using var target = QaSql.Public("pgsql", CreateConnection(), uri => new QualifiedPartitionUrl(uri, registry, serverVersion));
        var url = target.Url;
        var scenario = new RangePartitionScenario("p" + Guid.NewGuid().ToString("N")[..8], "public");
        if (serverVersion.Major != 17)
        {
            Assert.That(() => url.DeploySchema(scenario.Schema),
                Throws.TypeOf<NotSupportedException>().With.Message.Contains("qualified for PostgreSQL 17"));
            return;
        }

        using var connection = (DbConnection)url.Open();
        var sequence = RangePartitionScenario.Quote(url, scenario.Sequence);
        QaSql.Execute(connection, $"CREATE SEQUENCE {sequence}");
        try
        {
            url.DeploySchema(scenario.Schema);
            scenario.VerifyRoutingAndConstraints(url, (db, parent) => RoutedChildNames(url, db, parent),
                PostgresErrorCodes.CheckViolation, PostgresErrorCodes.UniqueViolation, PostgresErrorCodes.ForeignKeyViolation,
                DatabaseErrorCode);
            await VerifyPartitionInspectionAsync(url, scenario.Parent, MetadataCoverage.Unrepresentable);
            await VerifyPartitionInspectionAsync(url, scenario.BeforeBoundary, MetadataCoverage.Unrepresentable);
            var referencingTable = scenario.Schema.Tables.Values.First().Identity;
            await VerifyPartitionInspectionAsync(url, referencingTable, MetadataCoverage.Absent);
            await VerifyPartitionInspectionAsync(url, referencingTable, MetadataCoverage.Unrepresentable, includeReferences: true);

            var sequenceBeforeReplacement = SequenceValue(connection, sequence);
            url.DeploySchema(scenario.Schema, SchemaCreationOptions.DropIfExists);
            Assert.That(SequenceValue(connection, sequence), Is.EqualTo(sequenceBeforeReplacement));
            var parent = RangePartitionScenario.Quote(url, scenario.Parent);
            Assert.That(Convert.ToInt32(QaSql.Rows(connection, $"SELECT COUNT(*) FROM {parent}").Single()[0]), Is.Zero);

            url.DropSchema(scenario.Schema);
            Assert.That(scenario.ManagedTables.All(table => !ObjectExists(connection, table, false)), Is.True);
            Assert.That(SequenceValue(connection, sequence), Is.EqualTo(sequenceBeforeReplacement));
        }
        finally
        {
            url.DropSchema(scenario.Schema);
            QaSql.Execute(connection, $"DROP SEQUENCE {sequence}");
        }
    }

    private static long SequenceValue(DbConnection connection, string sequence)
        => Convert.ToInt64(QaSql.Rows(connection, $"SELECT last_value FROM {sequence}").Single()[0]);

    private static string[] RoutedChildNames(ConnectionUrl url, DbConnection connection, DatabaseObjectName parent)
    {
        var table = RangePartitionScenario.Quote(url, parent);
        return QaSql.Rows(connection, $"""
            SELECT c.relname
            FROM {table} AS sale JOIN pg_catalog.pg_class AS c ON c.oid = sale.tableoid
            ORDER BY sale.day
            """).Select(row => QaSql.Text(row[0])).ToArray();
    }

    private static async Task VerifyPartitionInspectionAsync(ConnectionUrl url, DatabaseObjectName selected, MetadataCoverage expected,
        bool includeReferences = false)
    {
        var inspection = await new SchemaInspector { RequirePartitionMetadata = true }.InspectAsync(url,
            new DiscoveryOptions
            {
                Features = includeReferences
                    ? [SchemaFeature.Tables, SchemaFeature.Columns, SchemaFeature.ForeignKeys]
                    : [SchemaFeature.Tables, SchemaFeature.Columns],
                Tables = [new(selected.Name, selected.Schema)],
                IncludeReferencedTables = includeReferences
            });

        using (Assert.EnterMultipleScope())
        {
            Assert.That(inspection.PartitionCoverage, Is.EqualTo(expected));
            Assert.That(inspection.IsComplete, Is.EqualTo(expected == MetadataCoverage.Absent));
            Assert.That(inspection.Diagnostics.Any(item => item.Code == "SDI025"),
                Is.EqualTo(expected == MetadataCoverage.Unrepresentable));
        }
    }

    private sealed class QualifiedPartitionUrl(string uri, ISchemeRegistry registry, Version version) : ConnectionUrl(uri, registry)
    {
        public override IDialect Dialect => ((PgsqlDialect)base.Dialect).WithServerVersion(version);
    }
}
