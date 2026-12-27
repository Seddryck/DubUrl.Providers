using System.Globalization;
using DubUrl.Mapping;
using DubUrl.Querying.Dialects;
using DubUrl.Querying.Parametrizing;
using DubUrl.Registering;
using NUnit.Framework;
using Q = DubUrl.QueryModel;

namespace DubUrl.Providers.QA.Contracts.Query;

[Category("Provider"), Category("QueryModel")]
[FixtureLifeCycle(LifeCycle.SingleInstance)]
public abstract class QueryModelContract
{
    protected abstract ConnectionUrl CreateLiveConnectionUrl(ConnectionUrlFactory factory);
    protected virtual string FromClause => string.Empty;

    [OneTimeSetUp]
    public virtual void RegisterProviderFactories()
    {
        new ProviderFactoriesRegistrator(new QaFactoryDiscovery(GetType().Assembly)).Register();
        // Exercise the providers built with this QA project, independent of user-installed packs.
        var catalog = new ProviderCatalogBuilder().AddApplicationProviders().Build();
        _url = CreateLiveConnectionUrl(new ConnectionUrlFactory(catalog));
    }

    private ConnectionUrl _url = null!;

    private static readonly Q.Column Amount = new("amount", "s");
    private static readonly Q.Column Id = new("id", "s");
    private static readonly Q.Comparison Raw = new(Amount, Q.ComparisonOperator.GreaterThan, new Q.Parameter("threshold"));
    private static readonly Q.IsTrue Truth = new(Raw);
    private static readonly Q.Not Negated = new(Truth);
    private static readonly Q.Not Twice = new(Negated);

    [Test]
    public async Task ProjectionPreservesUnknown()
        => Assert.That(await Project(Raw), Is.EqualTo(new bool?[] { false, false, true, null }));

    [Test]
    public async Task IsTrueMapsUnknownToFalse()
        => Assert.That(await Project(Truth), Is.EqualTo(new[] { false, false, true, false }));

    [Test]
    public async Task NegatedIsTrueIncludesUnknown()
        => Assert.That(await Project(Negated), Is.EqualTo(new[] { true, true, false, true }));

    [Test]
    public async Task DoubleNegationRestoresExplicitTruth()
        => Assert.That(await Project(Twice), Is.EqualTo(new[] { false, false, true, false }));

    [Test]
    public async Task FilterKeepsOnlyTrueRows()
        => Assert.That(await Filter(Truth), Is.EqualTo(new[] { 2 }));

    [Test]
    public async Task NegatedIsTrueFilterIncludesNull()
        => Assert.That(await Filter(Negated), Is.EqualTo(new[] { 0, 1, 3 }));

    [Test]
    public async Task DoubleNegationFilterKeepsOnlyTrueRows()
        => Assert.That(await Filter(Twice), Is.EqualTo(new[] { 2 }));

    [Test]
    public async Task NegatedComparisonFilterExcludesNull()
        => Assert.That(await Filter(new Q.Not(Raw)), Is.EqualTo(new[] { 0, 1 }));

    [Test]
    public async Task NullSafeEqualityMatchesTwoNulls()
        => Assert.That(await Project(new Q.NullSafeEquals(Amount, new Q.Literal(typeof(int), null))),
            Is.EqualTo(new[] { false, false, false, true }));

    [Test]
    public async Task ProjectionAndFilterBindInSqlOrder()
    {
        var filter = new Q.Comparison(Amount, Q.ComparisonOperator.GreaterThan, Q.Literal.From(99));
        Assert.That(await Project(Raw, filter), Is.EqualTo(new[] { false, true }));
    }

    private async Task<bool?[]> Project(Q.Predicate predicate, Q.Predicate? filter = null)
    {
        var values = await Execute(predicate, filter);
        // Some drivers expose SQL Boolean projections as numeric 0/1.
        return values.Select(value => value switch
        {
            null => (bool?)null,
            0 => false,
            1 => true,
            _ => throw new AssertionException($"Unexpected Boolean result {value}.")
        }).ToArray();
    }

    private Task<decimal?[]> Filter(Q.Predicate predicate) => Execute(Id, predicate);

    private async Task<decimal?[]> Execute(Q.Expression projection, Q.Predicate? filter)
    {
        var dialect = (IQueryDialect)_url.Dialect;
        var renderer = new QueryRenderer(dialect, _url.Parametrizer);
        var source = new Q.NamedSource(new Q.ObjectName("sales"), "s");
        var query = renderer.Render(new Q.SelectQuery(source, [new(projection)], filter),
            new Dictionary<string, object?> { ["threshold"] = 100 });

        using var connection = await _url.OpenAsync();
        using var command = connection.CreateCommand();
        string Quote(string name) => dialect.Renderer.Render(name, "identity");
        command.CommandText = $"""
            WITH {Quote("sales")}({Quote("id")}, {Quote("amount")}) AS (
                SELECT 0, 99{FromClause} UNION ALL
                SELECT 1, 100{FromClause} UNION ALL
                SELECT 2, 101{FromClause} UNION ALL
                SELECT 3, NULL{FromClause}
            )
            {query.Sql} ORDER BY {Quote("id")}
            """;
        _url.Parametrizer.ConfigureTemplateCommand(command);
        for (var i = 0; i < query.Bindings.Count; i++)
        {
            var parameter = new DubUrlParameterInt($"p{i + 1}", (int?)query.Bindings[i].Value);
            command.Parameters.Add(_url.Parametrizer.CreateTemplateParameter(command, parameter));
        }

        using var reader = command.ExecuteReader();
        var values = new List<decimal?>();
        while (reader.Read())
            values.Add(reader.IsDBNull(0) ? null : Convert.ToDecimal(reader.GetValue(0), CultureInfo.InvariantCulture));
        return values.ToArray();
    }
}
