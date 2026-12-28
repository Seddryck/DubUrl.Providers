using DubUrl.Provider.DuckDb.Sql;
using DubUrl.Provider.MySql.Sql;
using DubUrl.Provider.Oracle.Sql;
using DubUrl.Provider.PostgreSql.Sql;
using DubUrl.Provider.Spark.Sql;
using DubUrl.Provider.Sqlite.Sql;
using DubUrl.Provider.SqlServer.Sql;
using DubUrl.Querying.Dialects;
using NUnit.Framework;
using Q = DubUrl.QueryModel;

namespace DubUrl.Providers.Testing;

public class QueryRendererTests
{
    private static readonly Q.Column Amount = new("amount");
    private static readonly Q.Comparison Greater = new(Amount, Q.ComparisonOperator.GreaterThan, new Q.Parameter("limit"));
    private static readonly Dictionary<string, object?> Values = new() { ["limit"] = 100 };

    public enum Engine { SqlServer, PostgreSql, Sqlite, DuckDb, MySql, Databricks, Oracle }

    private static QueryRenderer Create(Engine engine) => engine switch
    {
        Engine.SqlServer => TSqlDialect.CreateQueryRenderer(),
        Engine.PostgreSql => PgsqlDialect.CreateQueryRenderer(),
        Engine.Sqlite => SqliteDialect.CreateQueryRenderer(),
        Engine.DuckDb => DuckDbDialect.CreateQueryRenderer(),
        Engine.MySql => MySqlDialect.CreateQueryRenderer(),
        Engine.Databricks => DatabricksSqlDialect.CreateQueryRenderer(),
        Engine.Oracle => OracleDialect.CreateQueryRenderer(),
        _ => throw new ArgumentOutOfRangeException(nameof(engine))
    };

    [TestCase(Engine.SqlServer, "@p6")]
    [TestCase(Engine.PostgreSql, "IS NOT DISTINCT FROM $2")]
    [TestCase(Engine.Sqlite, " IS @p2")]
    [TestCase(Engine.DuckDb, "IS NOT DISTINCT FROM ?")]
    [TestCase(Engine.MySql, "<=> @p2")]
    [TestCase(Engine.Databricks, "<=> ?")]
    [TestCase(Engine.Oracle, ":p6")]
    public void TemplateNodesAllocateEachOccurrenceInOrder(Engine engine, string expected)
    {
        var renderer = Create(engine);
        var computed = new Q.Call(Q.Function.Lower, new Q.Parameter("left"));
        var result = renderer.RenderPredicate(new Q.NullSafeEquals(computed, new Q.Parameter("right")),
            new Dictionary<string, object?> { ["left"] = "A", ["right"] = "a" });
        string[] names = engine is Engine.SqlServer or Engine.Oracle
            ? ["left", "right", "left", "right", "left", "right"] : ["left", "right"];
        Assert.That(result.Bindings.Select(binding => binding.Name), Is.EqualTo(names));
        Assert.That(result.Sql, Does.Contain(expected));
        var like = renderer.RenderPredicate(new Q.LikeIgnoreCase(new Q.Column("name"), "!%[!_"));
        Assert.That(like.Sql, Does.Contain("ESCAPE '!'"));
        Assert.That(like.Bindings.Count, Is.EqualTo(1));
        var json = new Q.JsonPathExists(new Q.Column("doc"), "$.x[0]");
        if (engine is Engine.Oracle or Engine.Databricks)
            Assert.Throws<NotSupportedException>(() => renderer.RenderPredicate(json));
        else
            Assert.That(renderer.RenderPredicate(json).Bindings.Single().Value,
                Is.EqualTo(engine == Engine.PostgreSql ? "strict $.x[0]" : "$.x[0]"));
        Assert.That(() => renderer.RenderPredicate(new Q.JsonPathExists(computed, "$.x")),
            Throws.TypeOf<NotSupportedException>().With.Message.Contains("requires a column"));
    }

    [TestCase(Engine.SqlServer, "([amount] > @p1)", "a]b", "[a]]b]", "@p2")]
    [TestCase(Engine.PostgreSql, "(\"amount\" > $1)", "a\"b", "\"a\"\"b\"", "$2")]
    [TestCase(Engine.Sqlite, "(\"amount\" > @p1)", "a\"b", "\"a\"\"b\"", "@p2")]
    [TestCase(Engine.DuckDb, "(amount > ?)", "a\"b", "\"a\"\"b\"", "?")]
    [TestCase(Engine.MySql, "(`amount` > @p1)", "a`b", "`a``b`", "@p2")]
    [TestCase(Engine.Databricks, "(`amount` > ?)", "a`b", "`a``b`", "?")]
    [TestCase(Engine.Oracle, "(\"amount\" > :p1)", "total amount", "\"total amount\"", ":p2")]
    public void OfflineRendering(Engine engine, string comparison, string alias, string escaped, string second)
    {
        var renderer = Create(engine);
        var result = renderer.RenderPredicate(Greater, Values);
        Assert.That(result.Sql, Is.EqualTo(comparison));
        Assert.That(result.Bindings, Is.EqualTo(new[] { new QueryBinding("limit", 100) }));
        var grouped = new Q.Logical(Greater, Q.LogicalOperator.Or, new Q.Not(new Q.IsTrue(Greater)));
        var repeated = renderer.RenderPredicate(grouped, Values);
        Assert.That(repeated.Sql, Does.StartWith($"({comparison} OR (NOT ").And.Contain(second));
        Assert.That(repeated.Bindings.Select(binding => binding.Name), Is.EqualTo(new[] { "limit", "limit" }));
        var source = new Q.NamedSource(new Q.ObjectName("sales"), alias);
        var select = renderer.Render(new Q.SelectQuery(source, [new(Greater, alias)], Greater), Values);
        Assert.That(select.Sql, Does.StartWith("SELECT ").And.Contain($" AS {escaped} FROM ").And.Contain($" {escaped} WHERE "));
        Assert.That(select.Bindings.Count, Is.EqualTo(engine is Engine.SqlServer or Engine.Oracle ? 3 : 2));
        if (engine == Engine.SqlServer)
            Assert.That(select.Sql, Does.Contain("ELSE NULL END AS bit)").And.EndWith("WHERE ([amount] > @p3)"));
        else if (engine == Engine.Oracle)
            Assert.That(select.Sql, Does.Contain("WHEN NOT (\"amount\" > :p2) THEN 0 ELSE NULL END")
                .And.EndWith("WHERE (\"amount\" > :p3)"));
        else if (engine == Engine.PostgreSql)
            Assert.That(select.Sql, Does.EndWith("WHERE (\"amount\" > $2)"));
        Assert.That(renderer.RenderValue(new Q.Call(Q.Function.Upper, new Q.Column(alias))).Sql, Is.EqualTo($"UPPER({escaped})"));
        Assert.Throws<ArgumentException>(() => renderer.RenderPredicate(Greater));
        Assert.That(() => renderer.RenderValue(new Q.MdxMember(["Amount"])), Throws.TypeOf<NotSupportedException>().With.Message.Contains("MdxMember"));
    }

    [Test]
    public void PortableExpressionsBindInTextualOrder([Values] Engine engine)
    {
        var renderer = Create(engine);
        var a = new Q.Parameter("a");
        var b = new Q.Parameter("b");
        var text = new Q.Call(Q.Function.Trim, a);
        var test = new Q.TextMatch(text, Q.TextMatchOperator.EndsWith, b, Q.TextComparison.IgnoreCase);
        var filter = renderer.RenderPredicate(test, new Dictionary<string, object?> { ["a"] = "trail", ["b"] = "%_!'[]" });
        Assert.That(filter.Sql, Does.Not.Contain("trail").And.Not.Contain("%_!'[]"));
        Assert.That(filter.Bindings.Select(binding => binding.Name), Does.Contain("a").And.Contain("b"));
        Assert.That(filter.Bindings[0].Name, Is.EqualTo(engine == Engine.SqlServer ? "b" : "a"));
        var result = renderer.RenderValue(new Q.Arithmetic(new Q.Parameter("limit"), Q.ArithmeticOperator.Divide, Q.Literal.From(2)), Values);
        Assert.That(result.Sql, Does.Contain("NULLIF"));
        Assert.That(result.Bindings.Select(binding => binding.Value), Is.EqualTo(new object[] { 100, 2 }));
    }

    [Test]
    public void ConversionsAreTypedAndOffsetSupportIsExplicit([Values] Engine engine)
    {
        var renderer = Create(engine);
        var column = new Q.Column("raw");
        foreach (var source in Enum.GetValues<Q.ScalarType>())
        foreach (var target in Enum.GetValues<Q.ScalarType>().Where(t => Q.ScalarConversion.Supports(source, t)))
        {
            var conversion = new Q.ScalarConversion(column, source, target);
            if (target == Q.ScalarType.Time && engine is Engine.Oracle or Engine.Databricks)
                Assert.Throws<NotSupportedException>(() => renderer.RenderValue(conversion));
            else
                Assert.That(renderer.RenderValue(conversion).Sql, Does.Contain("raw"));
        }
        var part = new Q.Extract(column, Q.DatePart.Hour, Q.ScalarType.DateTimeOffset);
        if (engine == Engine.SqlServer)
            Assert.That(renderer.RenderValue(part).Sql, Does.Contain("DATEPART(HOUR"));
        else
            Assert.Throws<NotSupportedException>(() => renderer.RenderValue(part));
    }
}
