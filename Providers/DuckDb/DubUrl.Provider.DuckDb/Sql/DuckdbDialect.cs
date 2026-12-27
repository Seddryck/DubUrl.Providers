using DubUrl.Querying.Parametrizing;
using DubUrl.Querying.Templating;
using DubUrl.Provider.DuckDb.Schema.Generation;
using DubUrl.Provider.DuckDb.Sql.Functions;
using DubUrl.Provider.DuckDb.Sql.Rendering;
using DubUrl.Provider.DuckDb.Sql.Types;
using DubUrl.Querying;
using DubUrl.Provider.Shared;
using DubUrl.Querying.Dialects;
using DubUrl.Querying.Dialects.Casters;
using DubUrl.Querying.Dialects.Functions;
using DubUrl.Querying.Dialects.Renderers;
using DubUrl.Querying.TypeMapping;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace DubUrl.Provider.DuckDb.Sql;

[DbTypeMapper<DuckDbTypeMapper>]
[SqlFunctionMapper<DuckDbFunctionMapper>]
[Renderer<DuckDBRenderer>()]
[ReturnCaster<Converter<DateOnly>>]
[ReturnCaster<Converter<TimeOnly>>]
[ReturnCaster<Converter<DateTime>>]
[ReturnCaster<Converter<TimeSpan>>]
[ParentLanguage<SqlLanguage>]
public class DuckDbDialect : BaseDialect, IQueryExpressionDialect
{
    IQueryExpressionSql IQueryExpressionDialect.Expressions { get; } = new ProviderExpressionSql(QueryEngine.DuckDb);

    /// <summary>Offline renderer using the native connector's parameter convention.</summary>
    public static QueryRenderer CreateQueryRenderer()
        => new(new DuckDbDialect(new SqlLanguage(), [], new DuckDBRenderer(), [],
            DuckDbTypeMapper.Instance, DuckDbFunctionMapper.Instance), new PositionalParametrizer());

    public string NullSafeEquals(Func<string> left, Func<string> right) => $"{left()} IS NOT DISTINCT FROM {right()}";
    public string TestTrue(string condition) => $"({condition} IS TRUE)";
    public string ProjectBoolean(Func<string> condition) => condition();

    public override string RenderPredicate(SqlPredicateContext context) => context.Predicate.Kind switch
    {
        SqlPredicateKind.NullSafeEquals => $"{context.Column} IS NOT DISTINCT FROM {context.Operand()}",
        SqlPredicateKind.JsonPathExists => $"COALESCE(json_exists({context.Column}, {context.Operand()}), FALSE)",
        SqlPredicateKind.WithinLast => ProviderPredicateSql.IntervalWindow(context, withOffset: false),
        SqlPredicateKind.LikeIgnoreCase => ProviderPredicateSql.ILike(context),
        _ => base.RenderPredicate(context)
    };

    public override ISchemaSqlRenderer SchemaSqlRenderer => DuckDbSchemaSqlRenderer.Default;
    public override DialectCapabilities Capabilities { get; } = DuckdbSchemaCapabilities.Create();

    public override TableSqlRenderer TableSqlRenderer { get; } = new ProviderTableSqlRenderer
    {
        TruncateQuery = ProviderTableSqlRenderer.TruncateTable,
        CountRowsQuery = ProviderTableSqlRenderer.CountAll,
        HasRowsQuery = ProviderTableSqlRenderer.LimitOne,
        MissingTable = IsMissingTable
    };

    private static bool IsMissingTable(Exception error)
        => error.GetType().FullName == "DuckDB.NET.Data.DuckDBException"
            && error.Message.StartsWith("Catalog Error: Table with name ", StringComparison.Ordinal)
            && error.Message.Split('\n', 2)[0].TrimEnd('\r').EndsWith(" does not exist!", StringComparison.Ordinal);

    internal DuckDbDialect(ILanguage language, string[] aliases, IRenderer renderer, ICaster[] casters, IDbTypeMapper dbTypeMapper, ISqlFunctionMapper sqlFunctionMapper)
        : base(language, aliases, renderer, casters, dbTypeMapper, sqlFunctionMapper) { }
}
