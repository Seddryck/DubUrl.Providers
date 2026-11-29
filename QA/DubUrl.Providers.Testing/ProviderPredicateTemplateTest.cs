using System.Data;
using DubUrl.Provider.MySql.Sql;
using DubUrl.Provider.Oracle.Sql;
using DubUrl.Provider.PostgreSql.Mapping;
using DubUrl.Provider.PostgreSql.Sql;
using DubUrl.Provider.SqlServer.Sql;
using DubUrl.Querying.Dialects;
using DubUrl.Querying.Parametrizing;
using DubUrl.Querying.Templating;
using NUnit.Framework;

namespace DubUrl.Providers.Testing;

public class ProviderPredicateTemplateTest
{
    private static readonly IDialectRegistry Dialects = CreateDialects();
    private static readonly SqlColumn Column = new("x");

    [Test]
    public void NullSafeEqualityFallbackRepeatsPositionalOperandsInOrder()
    {
        var predicate = SqlPredicate.NullSafeEquals(Column, new TemplateParameter(null, DbType.String));
        var result = Render(Dialects.Get("sqlserver"), predicate, new PositionalParametrizer());

        Assert.That(result.CommandText, Is.EqualTo("(([x] IS NOT NULL AND ? IS NOT NULL AND [x] = ?) OR ([x] IS NULL AND ? IS NULL))"));
        Assert.That(result.Parameters.Select(p => p.Name), Is.EqualTo(new[] { "p1", "p2", "p3" }));
        Assert.That(result.Parameters.All(p => p.DbType == DbType.String && p.Value is null), Is.True);
    }

    [Test]
    public void SqlServerUsesNativeEqualityForKnownModernVersion()
    {
        var dialect = ((TSqlDialect)Dialects.Get("sqlserver")).WithServerVersion(new Version(16, 0));
        var result = Render(dialect, SqlPredicate.NullSafeEquals(Column, new SqlColumn("y")), new NamedParametrizer());

        Assert.That(result.CommandText, Is.EqualTo("([x] IS NOT DISTINCT FROM [y])"));
        Assert.That(result.Parameters, Is.Empty);
    }

    [Test]
    public void PostgreSqlBindsTheStrictJsonPath()
    {
        var predicate = SqlPredicate.JsonPathExists(Column, "$.customer.items[0]");
        var result = Render(Dialects.Get("postgresql"), predicate, new NpgsqlParametrizer());

        Assert.That(result.CommandText, Is.EqualTo("(COALESCE(jsonb_path_exists(\"x\", CAST($1 AS jsonpath), '{}', true), false))"));
        Assert.That(result.Parameters.Single().Value, Is.EqualTo("strict $.customer.items[0]"));
    }

    [Test]
    public void AProviderThatRequiresALiteralRejectsBoundJsonPaths()
    {
        var predicate = SqlPredicate.JsonPathExists(Column, "$.customer");
        Assert.That(() => Render(Dialects.Get("oracle"), predicate, new NamedParametrizer()),
            Throws.TypeOf<NotSupportedException>().With.Message.Contains("JsonPathExists").And.Message.Contains("OracleDialect"));
    }

    [TestCase(SqlTimeUnit.Seconds, "second")]
    [TestCase(SqlTimeUnit.Minutes, "minute")]
    [TestCase(SqlTimeUnit.Hours, "hour")]
    public void SqlServerBindsDurationBeforeAnchor(SqlTimeUnit unit, string datePart)
    {
        var dialect = Dialects.Get("sqlserver");
        var anchor = new DateTimeOffset(2024, 3, 10, 5, 0, 0, TimeSpan.FromHours(-4));
        var window = Render(dialect, SqlPredicate.WithinLast(Column, 2, unit, anchor), new PositionalParametrizer());
        Assert.That(window.CommandText, Is.EqualTo($"([x] >= DATEADD({datePart}, -?, ?) AND [x] < ?)"));
        Assert.That(window.Parameters.Select(p => p.Value), Is.EqualTo(new object[] { 2, anchor.ToUniversalTime(), anchor.ToUniversalTime() }));
    }

    [TestCase(SqlTimeUnit.Days, "2024-03-30T10:00:00Z")]
    [TestCase(SqlTimeUnit.Months, "2024-02-29T10:00:00Z")]
    [TestCase(SqlTimeUnit.Years, "2023-03-31T10:00:00Z")]
    public void SqlServerBindsBothUtcEndpointsForDayAndCalendarUnits(SqlTimeUnit unit, string expectedStart)
    {
        var anchor = new DateTimeOffset(2024, 3, 31, 12, 0, 0, TimeSpan.FromHours(2));
        var window = Render(Dialects.Get("sqlserver"),
            SqlPredicate.WithinLast(Column, 1, unit, anchor), new PositionalParametrizer());

        Assert.That(window.CommandText, Is.EqualTo("([x] >= ? AND [x] < ?)"));
        Assert.That(window.Parameters.Select(p => p.Value), Is.EqualTo(new object[]
        {
            DateTimeOffset.Parse(expectedStart, System.Globalization.CultureInfo.InvariantCulture), anchor.ToUniversalTime()
        }));
    }

    [Test]
    public void SqlServerEscapesBrackets()
    {
        var dialect = Dialects.Get("sqlserver");
        var pattern = Render(dialect, SqlPredicate.LikeIgnoreCase(Column, "[a]!_%"), new NamedParametrizer());
        Assert.That(pattern.CommandText, Is.EqualTo("([x] COLLATE Latin1_General_100_CI_AS LIKE @p1 ESCAPE '!')"));
        Assert.That(pattern.Parameters.Single().Value, Is.EqualTo("[[]a]!_%"));
    }


    [Test]
    public void SingleStoreBindsItsNativeEscapeSyntax()
    {
        var predicate = SqlPredicate.LikeIgnoreCase(Column, @"[a]!_%!!\");
        var result = Render(Dialects.Get("singlestore"), predicate, new NamedParametrizer());

        Assert.That(result.CommandText, Is.EqualTo("(LOWER(" + Dialects.Get("singlestore").Renderer.Render("x", "identity") + ") LIKE LOWER(@p1))"));
        Assert.That(result.Parameters.Single().Value, Is.EqualTo(@"[a]\_%!\\"));
    }

    private static RenderedTemplateCommand Render(IDialect dialect, SqlPredicate predicate, IParametrizer parametrizer)
        => new InlineTemplateCommandFactory(dialect, parametrizer).Create("$condition; format=\"predicate\"$")
            .RenderCommand(new Dictionary<string, object?> { ["condition"] = predicate });

    private static IDialectRegistry CreateDialects()
    {
        var builder = new DialectRegistryBuilder();
        builder.AddDialect<PgsqlDialect>(["postgresql"]);
        builder.AddDialect<SingleStoreDialect>(["singlestore"]);
        builder.AddDialect<TSqlDialect>(["sqlserver"]);
        builder.AddDialect<OracleDialect>(["oracle"]);
        return builder.Build();
    }
}
