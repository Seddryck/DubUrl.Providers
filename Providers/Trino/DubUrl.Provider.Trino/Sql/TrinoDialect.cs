using DubUrl.Querying.Templating;
using DubUrl.Provider.Trino.Sql.Casting;
using DubUrl.Provider.Trino.Sql.Rendering;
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

namespace DubUrl.Provider.Trino.Sql;

[DbTypeMapper<AnsiTypeMapper>]
[SqlFunctionMapper<AnsiFunctionMapper>]
[Renderer<TrinoRenderer>()]
[ReturnCaster<Parser<DateOnly>>]
[ReturnCaster<Parser<TimeOnly>>]
[ReturnCaster<Parser<DateTime>>]
[ReturnCaster<TrinoTimeSpanParser>]
[ReturnCaster<NumericParser<decimal>>]
[ParentLanguage<SqlLanguage>]
public class TrinoDialect : BaseDialect
{
    public override string RenderPredicate(SqlPredicateContext context) => context.Predicate.Kind switch
    {
        SqlPredicateKind.NullSafeEquals => $"{context.Column} IS NOT DISTINCT FROM {context.Operand()}",
        SqlPredicateKind.WithinLast => ProviderPredicateSql.Window(context, unit =>
            $"date_add('{unit}', -{context.Bind(context.Predicate.Amount)}, {context.Bind(context.Predicate.AsOf.UtcDateTime)})"),
        SqlPredicateKind.LikeIgnoreCase => ProviderPredicateSql.LowerLike(context),
        _ => base.RenderPredicate(context)
    };

    public override DialectCapabilities Capabilities { get; } = new() { SupportsComments = true };

    public override string RenderTableName(SchemaSqlObjectName table)
    {
        if (table.Database is not null)
            throw new NotSupportedException("Trino qualifies tables by catalog and schema.");
        if (table.Catalog is null) return base.RenderTableName(table);
        if (table.Schema is null)
            throw new NotSupportedException("A catalog-qualified Trino table requires a schema.");

        return string.Join('.', new[] { table.Catalog, table.Schema, table.Name }
            .Select(part => Renderer.Render(part, "identity")));
    }

    public override TableSqlRenderer TableSqlRenderer { get; } = new ProviderTableSqlRenderer
    {
        TruncateQuery = ProviderTableSqlRenderer.TruncateTable,
        CountRowsQuery = ProviderTableSqlRenderer.CountAll,
        HasRowsQuery = ProviderTableSqlRenderer.LimitOne
    };

    internal TrinoDialect(ILanguage language, string[] aliases, IRenderer renderer, ICaster[] casters, IDbTypeMapper dbTypeMapper, ISqlFunctionMapper sqlFunctionMapper)
        : base(language, aliases, renderer, casters, dbTypeMapper, sqlFunctionMapper) { }
}
