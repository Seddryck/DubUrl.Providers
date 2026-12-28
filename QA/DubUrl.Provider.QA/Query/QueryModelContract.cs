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
    protected virtual string YearEndTimestamp => "TIMESTAMP '2024-12-31 23:59:58.900'";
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

    [Test]
    public async Task FractionalDivisionAndZeroDivisors()
    {
        var two = Q.Literal.From(2);
        var half = new Q.Arithmetic(Amount, Q.ArithmeticOperator.Divide, two);
        Assert.That(await Execute(half, null), Is.EqualTo(new decimal?[] { 49.5m, 50m, 50.5m, null }));
        var denominator = new Q.Arithmetic(Amount, Q.ArithmeticOperator.Subtract, new Q.Parameter("threshold"));
        var ratio = new Q.Arithmetic(two, Q.ArithmeticOperator.Divide, denominator);
        Assert.That(await Execute(ratio, null), Is.EqualTo(new decimal?[] { -2, null, 2, null }));
    }

    [Test]
    public async Task ArithmeticPreservesGroupingAndFilterBindings()
    {
        var sum = new Q.Arithmetic(Amount, Q.ArithmeticOperator.Add, Q.Literal.From(5));
        var product = new Q.Arithmetic(sum, Q.ArithmeticOperator.Multiply, Q.Literal.From(2));
        var keep = new Q.Comparison(product, Q.ComparisonOperator.GreaterThan, Q.Literal.From(208));
        Assert.That(await Execute(product, keep), Is.EqualTo(new decimal?[] { 210, 212 }));
        var minus = Q.ArithmeticOperator.Subtract;
        var left = new Q.Arithmetic(new Q.Arithmetic(Amount, minus, Id), minus, Q.Literal.From(1));
        var right = new Q.Arithmetic(Amount, minus, new Q.Arithmetic(Id, minus, Q.Literal.From(1)));
        Assert.That(await Execute(new Q.Arithmetic(right, minus, left), null),
            Is.EqualTo(new decimal?[] { 2, 2, 2, null }));
    }

    [Test]
    public async Task TrimAndLengthPreserveTrailingSpacesAndNulls()
    {
        var original = new Q.Conditional(new Q.NullTest(Amount), new Q.Literal(typeof(string), null), Q.Literal.From("\tAb  "));
        var trimmed = new Q.Call(Q.Function.Trim, original);
        var length = new Q.Call(Q.Function.Length, trimmed);
        var raw = new Q.Call(Q.Function.Length, original);
        Assert.That(await Execute(raw, null), Is.EqualTo(new decimal?[] { 5, 5, 5, null }));
        var keep = new Q.Comparison(length, Q.ComparisonOperator.Equal, Q.Literal.From(2));
        Assert.That(await Execute(length, keep), Is.EqualTo(new decimal?[] { 2, 2, 2 }));
    }

    [Test]
    public async Task SearchValuesAreLiteralEvenInComputedText()
    {
        const string needle = "50%_![x]'";
        var raw = new Q.Conditional(Raw, Q.Literal.From(" Ab" + needle + "z "), Q.Literal.From("Ab50abc!xz"));
        var trimmed = new Q.Call(Q.Function.Trim, raw);
        var search = new Q.TextMatch(trimmed, Q.TextMatchOperator.Contains, Q.Literal.From(needle));
        Assert.That(await Project(search), Is.EqualTo(new bool?[] { false, false, true, false }));
        Assert.That(await Filter(new Q.Not(search)), Is.EqualTo(new[] { 0, 1, 3 }));
        var start = new Q.TextMatch(trimmed, Q.TextMatchOperator.StartsWith, Q.Literal.From("aB"), Q.TextComparison.IgnoreCase);
        var end = new Q.TextMatch(trimmed, Q.TextMatchOperator.EndsWith, Q.Literal.From(needle + "z"));
        Assert.That(await Filter(new Q.Logical(start, Q.LogicalOperator.And, end)), Is.EqualTo(new[] { 2 }));
        Assert.That(await Filter(new Q.TextMatch(trimmed, Q.TextMatchOperator.StartsWith, Q.Literal.From("aB"))), Is.Empty);
    }

    [Test]
    public async Task CalendarAndClockPartsUseTheSuppliedTimestamp()
    {
        var date = new Q.ScalarConversion(Q.Literal.From("2024-02-29T23:59:58"), Q.ScalarType.Text, Q.ScalarType.DateTime);
        var parts = new[] { Q.DatePart.Year, Q.DatePart.Month, Q.DatePart.Day, Q.DatePart.Hour, Q.DatePart.Minute, Q.DatePart.Second };
        int[] expected = [2024, 2, 29, 23, 59, 58];
        var comparisons = parts.Select((part, i) => (Q.Predicate)new Q.Comparison(
            new Q.Extract(date, part), Q.ComparisonOperator.Equal, Q.Literal.From(expected[i])));
        var all = comparisons.Aggregate((a, b) => new Q.Logical(a, Q.LogicalOperator.And, b));
        Assert.That(await Execute(new Q.Extract(date, Q.DatePart.Day), all), Is.EqualTo(new[] { 29, 29, 29, 29 }));
        var midnight = new Q.ScalarConversion(Q.Literal.From("2025-01-01T00:00:00"), Q.ScalarType.Text, Q.ScalarType.DateTime);
        Assert.That(await Execute(new Q.Extract(midnight, Q.DatePart.Hour), null), Is.EqualTo(new[] { 0, 0, 0, 0 }));
    }

    [Test]
    public async Task InvalidAndOutOfRangeNumbersYieldNull()
    {
        var text = new Q.Conditional(Raw, Q.Literal.From("12.50"), Q.Literal.From("oops"));
        var number = new Q.ScalarConversion(text, Q.ScalarType.Text, Q.ScalarType.Decimal);
        Assert.That(await Execute(number, null), Is.EqualTo(new decimal?[] { null, null, 12.5m, null }));
        var keep = new Q.Comparison(number, Q.ComparisonOperator.GreaterThan, Q.Literal.From(12));
        Assert.That(await Filter(keep), Is.EqualTo(new[] { 2 }));
        var overflow = new Q.ScalarConversion(Q.Literal.From("2147483648"), Q.ScalarType.Text, Q.ScalarType.Integer);
        Assert.That(await Filter(new Q.NullTest(overflow)), Is.EqualTo(new[] { 0, 1, 2, 3 }));
    }

    [Test]
    public async Task BooleanAndIntegerConversionsCompose()
    {
        var flag = new Q.ScalarConversion(Q.Literal.From("True"), Q.ScalarType.Text, Q.ScalarType.Boolean);
        var number = new Q.ScalarConversion(flag, Q.ScalarType.Boolean, Q.ScalarType.Integer);
        var text = new Q.ScalarConversion(Id, Q.ScalarType.Integer, Q.ScalarType.Text);
        var keep = new Q.TextMatch(text, Q.TextMatchOperator.Contains, Q.Literal.From("2"));
        Assert.That(await Execute(number, keep), Is.EqualTo(new[] { 1 }));
    }

    [Test]
    public async Task TextMatchingPreservesUnicodeEmptyInputAndUnknown()
    {
        var subject = new Q.Conditional(new Q.NullTest(Amount), new Q.Literal(typeof(string), null), Q.Literal.From("Été"));
        var contains = new Q.TextMatch(subject, Q.TextMatchOperator.Contains, Q.Literal.From("té"));
        Assert.That(await Project(contains), Is.EqualTo(new bool?[] { true, true, true, null }));
        var empty = new Q.TextMatch(subject, Q.TextMatchOperator.StartsWith, Q.Literal.From(""));
        // Oracle stores an empty string as NULL.
        var expected = EmptyTextIsNull ? new bool?[4] : new bool?[] { true, true, true, null };
        Assert.That(await Project(empty), Is.EqualTo(expected));
    }

    [Test]
    public async Task DecimalThresholdsCompareNumericallyAgainstComputedValues()
    {
        var half = new Q.Arithmetic(Amount, Q.ArithmeticOperator.Divide, Q.Literal.From(2));
        var keep = new Q.Comparison(half, Q.ComparisonOperator.GreaterThan, new Q.Parameter("minimum"));
        Assert.That(await Filter(keep), Is.EqualTo(new[] { 1, 2 }));
        var below = new Q.Comparison(half, Q.ComparisonOperator.LessThan, Q.Literal.From(49.75m));
        Assert.That(await Project(below), Is.EqualTo(new bool?[] { true, false, false, null }));
    }

    [Test]
    public async Task RepeatedParametersAtIntegerBoundaries()
    {
        var difference = new Q.Arithmetic(Amount, Q.ArithmeticOperator.Subtract, new Q.Parameter("threshold"));
        var result = new Q.Arithmetic(difference, Q.ArithmeticOperator.Add, Q.Literal.From(int.MaxValue - 1));
        var keep = new Q.Comparison(result, Q.ComparisonOperator.GreaterThanOrEqual, Q.Literal.From(int.MaxValue - 1));
        Assert.That(await Execute(result, keep), Is.EqualTo(new[] { int.MaxValue - 1, int.MaxValue }));
        Assert.That(await Filter(keep), Is.EqualTo(new[] { 1, 2 }));
    }

    [Test]
    public async Task TextColumnsSupportCaseTransformsAndLiteralSearch()
    {
        var label = new Q.Column("label", "s");
        var starts = new Q.TextMatch(label, Q.TextMatchOperator.StartsWith, Q.Literal.From("Ab"));
        Assert.That(await Filter(starts), Is.EqualTo(new[] { 0 }));
        var upper = new Q.Call(Q.Function.Upper, label);
        var lower = new Q.Call(Q.Function.Lower, upper);
        var contains = new Q.TextMatch(lower, Q.TextMatchOperator.Contains, Q.Literal.From("abc"));
        Assert.That(await Filter(contains), Is.EqualTo(new[] { 0, 1 }));
        var blank = new Q.Call(Q.Function.Trim, Q.Literal.From(" \t\r\n "));
        var length = new Q.Call(Q.Function.Length, blank);
        Assert.That(await Execute(length, null), Is.EqualTo(EmptyTextIsNull ? new decimal?[4] : new decimal?[4] { 0, 0, 0, 0 }));
    }

    [Test]
    public async Task SupplementaryCharacterLengthIncludesTrailingSpace()
    {
        var text = Q.Literal.From("\U0001F642 ");
        var lengths = await Execute(new Q.Call(Q.Function.Length, text), null);
        // Some collations count UTF-16 code units instead of Unicode scalar values.
        Assert.That(lengths, Has.All.EqualTo(lengths[0]));
        Assert.That(lengths[0], Is.EqualTo(2).Or.EqualTo(3));
    }

    [Test]
    public async Task YearEndTimestampDiscardsFractionalSecondsAndPropagatesNull()
    {
        var timestamp = new Q.Column("stamp", "s");
        var parts = new[] { Q.DatePart.Year, Q.DatePart.Month, Q.DatePart.Day, Q.DatePart.Hour, Q.DatePart.Minute, Q.DatePart.Second };
        int[] expected = [2024, 12, 31, 23, 59, 58];
        for (var i = 0; i < parts.Length; i++)
        {
            var part = new Q.Extract(timestamp, parts[i]);
            Assert.That(await Execute(part, null), Is.EqualTo(new decimal?[] { expected[i], null, null, null }), parts[i].ToString());
        }
        var keep = new Q.Comparison(new Q.Extract(timestamp, Q.DatePart.Second), Q.ComparisonOperator.Equal, Q.Literal.From(58));
        Assert.That(await Filter(keep), Is.EqualTo(new[] { 0 }));
    }

    [Test]
    public async Task DecimalConversionTruncatesTowardZeroAndPreservesNull()
    {
        var input = new Q.Conditional(new Q.NullTest(Amount), new Q.Literal(typeof(string), null),
            new Q.Conditional(Raw, Q.Literal.From("12.99"), Q.Literal.From("-12.99")));
        var number = new Q.ScalarConversion(input, Q.ScalarType.Text, Q.ScalarType.Decimal);
        var integer = new Q.ScalarConversion(number, Q.ScalarType.Decimal, Q.ScalarType.Integer);
        Assert.That(await Execute(integer, null), Is.EqualTo(new decimal?[] { -12, -12, 12, null }));
        Assert.That(await Filter(new Q.NullTest(number)), Is.EqualTo(new[] { 3 }));
    }

    protected virtual bool EmptyTextIsNull => false;

    [Test]
    public async Task InvalidDatesAndEmptyNumbersAreNull()
    {
        var invalid = new Q.ScalarConversion(Q.Literal.From("2025-02-29"), Q.ScalarType.Text, Q.ScalarType.Date);
        var empty = new Q.ScalarConversion(Q.Literal.From(""), Q.ScalarType.Text, Q.ScalarType.Decimal);
        var both = new Q.Logical(new Q.NullTest(invalid), Q.LogicalOperator.And, new Q.NullTest(empty));
        Assert.That(await Filter(both), Is.EqualTo(new[] { 0, 1, 2, 3 }));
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

    protected async Task<decimal?[]> Execute(Q.Expression projection, Q.Predicate? filter)
    {
        var dialect = (IQueryDialect)_url.Dialect;
        var renderer = new QueryRenderer(dialect, _url.Parametrizer);
        var source = new Q.NamedSource(new Q.ObjectName("sales"), "s");
        var query = renderer.Render(new Q.SelectQuery(source, [new(projection)], filter),
            new Dictionary<string, object?> { ["threshold"] = 100, ["minimum"] = 49.75m });

        using var connection = await _url.OpenAsync();
        using var command = connection.CreateCommand();
        string Quote(string name) => dialect.Renderer.Render(name, "identity");
        command.CommandText = $"""
            WITH {Quote("sales")}({Quote("id")}, {Quote("amount")}, {Quote("label")}, {Quote("stamp")}) AS (
                SELECT 0, 99, 'Abc', {YearEndTimestamp}{FromClause} UNION ALL
                SELECT 1, 100, 'aBC', NULL{FromClause} UNION ALL
                SELECT 2, 101, 'xyz', NULL{FromClause} UNION ALL
                SELECT 3, NULL, NULL, NULL{FromClause}
            )
            {query.Sql} ORDER BY {Quote("id")}
            """;
        _url.Parametrizer.ConfigureTemplateCommand(command);
        for (var i = 0; i < query.Bindings.Count; i++)
        {
            var name = $"p{i + 1}";
            DubUrlParameter parameter = query.Bindings[i] switch
            {
                { Value: string text } => new DubUrlParameterStringUnicodeSized(name, Math.Max(1, text.Length), text),
                { Value: null, LiteralType: var type } when type == typeof(string) => new DubUrlParameterStringUnicodeSized(name, 1, null),
                { Value: DateTimeOffset instant } => new DubUrlParameterDateTimeOffset(name, instant),
                { Value: decimal number } => new DubUrlParameterDecimal(name, 12, 2, number),
                { Value: int value } => new DubUrlParameterInt(name, value),
                { Value: null } => new DubUrlParameterInt(name, null),
                _ => throw new AssertionException($"Unexpected binding type at {name}."),
            };
            command.Parameters.Add(_url.Parametrizer.CreateTemplateParameter(command, parameter));
        }

        using var reader = command.ExecuteReader();
        var values = new List<decimal?>();
        while (reader.Read())
            values.Add(reader.IsDBNull(0) ? null : Convert.ToDecimal(reader.GetValue(0), CultureInfo.InvariantCulture));
        return values.ToArray();
    }
}
