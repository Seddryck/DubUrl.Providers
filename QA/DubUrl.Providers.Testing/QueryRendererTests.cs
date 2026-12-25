using DubUrl.Provider.PostgreSql.Sql;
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

    [TestCase(true)]
    [TestCase(false)]
    public void TemplateNodesAllocateEachOccurrenceInOrder(bool sqlServer)
    {
        var renderer = sqlServer ? TSqlDialect.CreateQueryRenderer() : PgsqlDialect.CreateQueryRenderer();
        var computed = new Q.Call(Q.Function.Lower, new Q.Parameter("left"));
        var result = renderer.RenderPredicate(new Q.NullSafeEquals(computed, new Q.Parameter("right")),
            new Dictionary<string, object?> { ["left"] = "A", ["right"] = "a" });
        string[] names = sqlServer ? ["left", "right", "left", "right", "left", "right"] : ["left", "right"];
        Assert.That(result.Bindings.Select(binding => binding.Name), Is.EqualTo(names));
        Assert.That(result.Sql, Does.Contain(sqlServer ? "@p6" : "$2"));
        var like = renderer.RenderPredicate(new Q.LikeIgnoreCase(new Q.Column("name"), "!%[!_"));
        Assert.That(like.Sql, Does.Contain("ESCAPE '!'"));
        Assert.That(like.Bindings.Count, Is.EqualTo(1));
        var json = renderer.RenderPredicate(new Q.JsonPathExists(new Q.Column("doc"), "$.x[0]"));
        Assert.That(json.Bindings.Single().Value, Is.EqualTo(sqlServer ? "$.x[0]" : "strict $.x[0]"));
        Assert.That(() => renderer.RenderPredicate(new Q.JsonPathExists(computed, "$.x")),
            Throws.TypeOf<NotSupportedException>().With.Message.Contains("requires a column"));
    }

    [TestCase(true, "([amount] > @p1)", "[a]]b]", "@p2")]
    [TestCase(false, "(\"amount\" > $1)", "\"a\"\"b\"", "$2")]
    public void OfflineRendering(bool sqlServer, string comparison, string escaped, string second)
    {
        var renderer = sqlServer ? TSqlDialect.CreateQueryRenderer() : PgsqlDialect.CreateQueryRenderer();
        var result = renderer.RenderPredicate(Greater, Values);
        Assert.That(result.Sql, Is.EqualTo(comparison));
        Assert.That(result.Bindings, Is.EqualTo(new[] { new QueryBinding("limit", 100) }));
        var grouped = new Q.Logical(Greater, Q.LogicalOperator.Or, new Q.Not(new Q.IsTrue(Greater)));
        var repeated = renderer.RenderPredicate(grouped, Values);
        Assert.That(repeated.Sql, Does.StartWith($"({comparison} OR (NOT ").And.Contain(second));
        Assert.That(repeated.Bindings.Select(binding => binding.Name), Is.EqualTo(new[] { "limit", "limit" }));
        var source = new Q.NamedSource(new Q.ObjectName("sales"));
        var alias = sqlServer ? "a]b" : "a\"b";
        var select = renderer.Render(new Q.SelectQuery(source, [new(Greater, alias)], Greater), Values);
        Assert.That(select.Sql, Does.StartWith("SELECT ").And.Contain($" AS {escaped} FROM ").And.Contain(" WHERE "));
        Assert.That(select.Bindings.Count, Is.EqualTo(sqlServer ? 3 : 2));
        if (sqlServer)
            Assert.That(select.Sql, Does.Contain("ELSE NULL END AS bit)").And.EndWith("WHERE ([amount] > @p3)"));
        else
            Assert.That(select.Sql, Does.EndWith("WHERE (\"amount\" > $2)"));
        Assert.That(renderer.RenderValue(new Q.Call(Q.Function.Upper, new Q.Column(alias))).Sql, Is.EqualTo($"UPPER({escaped})"));
        Assert.Throws<ArgumentException>(() => renderer.RenderPredicate(Greater));
        Assert.That(() => renderer.RenderValue(new Q.MdxMember(["Amount"])), Throws.TypeOf<NotSupportedException>().With.Message.Contains("MdxMember"));
    }
}
