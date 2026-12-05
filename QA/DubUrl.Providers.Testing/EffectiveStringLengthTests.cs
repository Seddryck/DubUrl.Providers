using System.Data;
using DubUrl.Provider.DuckDb.Sql;
using DubUrl.Provider.MySql.Sql;
using DubUrl.Provider.PostgreSql.Sql;
using DubUrl.Provider.Sqlite.Sql;
using DubUrl.Provider.SqlServer.Sql;
using DubUrl.Provider.Teradata.Sql;
using DubUrl.Querying.Dialects;
using DubUrl.Schema;
using NUnit.Framework;

namespace DubUrl.Providers.Testing;

public class EffectiveStringLengthTests
{
    private static readonly IDialectRegistry Dialects = CreateDialects();

    [TestCase("sqlserver", "nvarchar", 2, "NVARCHAR(2)", StringLengthEnforcementKind.Enforced, StringLengthUnit.Utf16CodeUnits, 2L)]
    [TestCase("sqlserver", "nvarchar", -1, "NVARCHAR(MAX)", StringLengthEnforcementKind.Unbounded, StringLengthUnit.Unknown, null)]
    [TestCase("sqlserver", "varchar", 2, "VARCHAR(2)", StringLengthEnforcementKind.Enforced, StringLengthUnit.Bytes, 2L)]
    [TestCase("postgres", "character varying", 2, "VARCHAR(2)", StringLengthEnforcementKind.Enforced, StringLengthUnit.Characters, 2L)]
    [TestCase("postgres", "character", null, "CHAR", StringLengthEnforcementKind.Enforced, StringLengthUnit.Characters, 1L)]
    [TestCase("postgres", "varchar", -1, "VARCHAR", StringLengthEnforcementKind.Unbounded, StringLengthUnit.Unknown, null)]
    [TestCase("mysql", "char", 2, "CHAR(2)", StringLengthEnforcementKind.Enforced, StringLengthUnit.Characters, 2L)]
    [TestCase("mysql", "longtext", null, "LONGTEXT", StringLengthEnforcementKind.Enforced, StringLengthUnit.Bytes, 4_294_967_295L)]
    [TestCase("teradata", "varchar", 2, "VARCHAR(2)", StringLengthEnforcementKind.Enforced, StringLengthUnit.Unknown, 2L)]
    [TestCase("teradata", "clob", 2, "CLOB(2)", StringLengthEnforcementKind.Enforced, StringLengthUnit.Unknown, 2L)]
    [TestCase("sqlite", "varchar", 2, "VARCHAR(2)", StringLengthEnforcementKind.DeclaredButUnenforced, StringLengthUnit.Unknown, 2L)]
    [TestCase("duckdb", "char", 2, "CHAR(2)", StringLengthEnforcementKind.DeclaredButUnenforced, StringLengthUnit.Unknown, 2L)]
    public void NativeOverrideUsesItsActualStorageType(string alias, string native, int? length, string sql,
        StringLengthEnforcementKind kind, StringLengthUnit unit, long? effectiveLength)
    {
        var dialect = Dialects.Get(alias);
        Assert.That(NativeTypeRegistry.Default.TryResolve(dialect, new NativeDatabaseType(native), out var type), Is.True);

        AssertResolution(dialect, type!, length, true, sql, kind, unit, effectiveLength);
    }

    [TestCase("postgres", DbType.String, null, "TEXT", StringLengthEnforcementKind.Unbounded, StringLengthUnit.Unknown, null)]
    [TestCase("postgres", DbType.AnsiString, 2, "VARCHAR(2)", StringLengthEnforcementKind.Enforced, StringLengthUnit.Characters, 2L)]
    [TestCase("mysql", DbType.String, 2, "VARCHAR(2)", StringLengthEnforcementKind.Enforced, StringLengthUnit.Characters, 2L)]
    [TestCase("teradata", DbType.AnsiString, 2, "CHARACTER VARYING(2)", StringLengthEnforcementKind.Enforced, StringLengthUnit.Unknown, 2L)]
    [TestCase("sqlite", DbType.String, null, "TEXT", StringLengthEnforcementKind.Unbounded, StringLengthUnit.Unknown, null)]
    [TestCase("duckdb", DbType.String, null, "VARCHAR", StringLengthEnforcementKind.Unbounded, StringLengthUnit.Unknown, null)]
    public void LogicalFallbackUsesTheMappedType(string alias, DbType logicalType, int? length, string sql,
        StringLengthEnforcementKind kind, StringLengthUnit unit, long? effectiveLength)
    {
        var dialect = Dialects.Get(alias);
        var unavailable = new NativeDatabaseType("NVARCHAR", typeof(TSqlDialect));
        Assert.That(NativeTypeRegistry.Default.TryResolve(dialect, unavailable, out _), Is.False);
        var type = dialect.DbTypeMapper.ToDictionary()[logicalType.ToString()].ToString()!;

        AssertResolution(dialect, type, length, false, sql, kind, unit, effectiveLength);
    }

    [TestCase("sqlserver", "NCHAR", -1, typeof(NotSupportedException))]
    [TestCase("sqlserver", "NVARCHAR", null, typeof(ArgumentException))]
    [TestCase("postgres", "CHARACTER VARYING", 0, typeof(ArgumentException))]
    [TestCase("mysql", "TEXT", 2, typeof(ArgumentException))]
    [TestCase("teradata", "VARCHAR", -1, typeof(ArgumentException))]
    [TestCase("sqlite", "CHAR", -1, typeof(NotSupportedException))]
    [TestCase("duckdb", "CHAR", -1, typeof(NotSupportedException))]
    public void ExistingDimensionErrorsArePreserved(string alias, string type, int? length, Type errorType)
    {
        var dialect = Dialects.Get(alias);
        var renderer = dialect.SchemaSqlRenderer;
        var renderingError = Assert.Throws(errorType, () => renderer.RenderColumnType(dialect, type, length, 0, 0, true));
        Assert.That(() => renderer.ResolveColumnType(dialect, type, length, 0, 0, true),
            Throws.TypeOf(errorType).With.Message.EqualTo(renderingError!.Message));
    }

    [TestCase("sqlserver")]
    [TestCase("postgres")]
    [TestCase("mysql")]
    [TestCase("teradata")]
    [TestCase("sqlite")]
    [TestCase("duckdb")]
    [TestCase("cockroach")]
    public void NonStringTypesReportUnknown(string alias)
    {
        var dialect = Dialects.Get(alias);
        AssertResolution(dialect, "INTEGER", null, false, "INTEGER",
            StringLengthEnforcementKind.Unknown, StringLengthUnit.Unknown, null);
    }

    [Test]
    public void RelatedDialectDoesNotInheritPostgreSqlGuarantees()
    {
        var dialect = Dialects.Get("cockroach");
        AssertResolution(dialect, "VARCHAR", 2, false, "VARCHAR(2)",
            StringLengthEnforcementKind.Unknown, StringLengthUnit.Unknown, null);
    }

    private static void AssertResolution(IDialect dialect, string type, int? length, bool native, string sql,
        StringLengthEnforcementKind kind, StringLengthUnit unit, long? effectiveLength)
    {
        var renderer = dialect.SchemaSqlRenderer;
        var resolved = renderer.ResolveColumnType(dialect, type, length, 0, 0, native);
        Assert.Multiple(() =>
        {
            Assert.That(resolved.SqlType, Is.EqualTo(sql));
            Assert.That(renderer.RenderColumnType(dialect, type, length, 0, 0, native), Is.EqualTo(sql));
            Assert.That(resolved.StringLength.Kind, Is.EqualTo(kind));
            Assert.That(resolved.StringLength.Unit, Is.EqualTo(unit));
            Assert.That(resolved.StringLength.Length, Is.EqualTo(effectiveLength));
            Assert.That(resolved.StringLength.GuaranteesMaximum(effectiveLength ?? 2, unit),
                Is.EqualTo(kind == StringLengthEnforcementKind.Enforced && unit != StringLengthUnit.Unknown));
        });
    }

    private static IDialectRegistry CreateDialects()
    {
        var builder = new DialectRegistryBuilder();
        builder.AddDialect<TSqlDialect>(["sqlserver"]);
        builder.AddDialect<PgsqlDialect>(["postgres"]);
        builder.AddDialect<MySqlDialect>(["mysql"]);
        builder.AddDialect<TeradataDialect>(["teradata"]);
        builder.AddDialect<SqliteDialect>(["sqlite"]);
        builder.AddDialect<DuckDbDialect>(["duckdb"]);
        builder.AddDialect<CockRoachDialect>(["cockroach"]);
        return builder.Build();
    }
}
