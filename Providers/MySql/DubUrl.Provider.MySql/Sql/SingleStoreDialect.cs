using DubUrl.Querying.Templating;
using DubUrl.Provider.MySql.Schema.Generation;
using DubUrl.Provider.MySql.Sql.Rendering;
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

namespace DubUrl.Provider.MySql.Sql;

[DbTypeMapper<AnsiTypeMapper>]
[SqlFunctionMapper<AnsiFunctionMapper>]
[Renderer<SingleStoreRenderer>()]
[ReturnCaster<BooleanConverter>]
[ReturnCaster<DateTimeCaster<DateOnly>>]
[ReturnCaster<TimeSpanCaster<TimeOnly>>]
[ParentLanguage<SqlLanguage>]
public class SingleStoreDialect : BaseDialect
{
    public override string RenderPredicate(SqlPredicateContext context) => context.Predicate.Kind switch
    {
        SqlPredicateKind.NullSafeEquals => $"{context.Column} <=> {context.Operand()}",
        SqlPredicateKind.WithinLast => ProviderPredicateSql.Window(context, unit =>
            $"TIMESTAMPADD({unit}, -{context.Bind(context.Predicate.Amount)}, {context.Bind(context.Predicate.AsOf.UtcDateTime)})"),
        SqlPredicateKind.LikeIgnoreCase => ProviderPredicateSql.SingleStoreLike(context),
        _ => base.RenderPredicate(context)
    };

    public override ISchemaSqlRenderer SchemaSqlRenderer => SingleStoreSchemaSqlRenderer.Default;

    internal Version? ServerVersion { get; private set; }

    /// <summary>Sets the SingleStore server version for typed column-default planning.</summary>
    public SingleStoreDialect WithServerVersion(Version serverVersion)
    {
        ArgumentNullException.ThrowIfNull(serverVersion);
        var dialect = (SingleStoreDialect)MemberwiseClone();
        dialect.ServerVersion = serverVersion;
        return dialect;
    }

    public override DialectCapabilities Capabilities { get; } = SingleStoreSchemaCapabilities.Create();

    public override TableSqlRenderer TableSqlRenderer { get; } = new ProviderTableSqlRenderer
    {
        TruncateQuery = ProviderTableSqlRenderer.TruncateTable,
        CountRowsQuery = ProviderTableSqlRenderer.CountAll,
        HasRowsQuery = ProviderTableSqlRenderer.LimitOne
    };

    internal SingleStoreDialect(ILanguage language, string[] aliases, IRenderer renderer, ICaster[] casters, IDbTypeMapper dbTypeMapper, ISqlFunctionMapper sqlFunctionMapper)
       : base(language, aliases, renderer, casters, dbTypeMapper, sqlFunctionMapper) { }
}
