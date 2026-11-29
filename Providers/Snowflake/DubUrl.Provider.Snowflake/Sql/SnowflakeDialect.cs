using DubUrl.Querying.Templating;
using DubUrl.Provider.Snowflake.Schema.Generation;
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

namespace DubUrl.Provider.Snowflake.Sql;

[DbTypeMapper<SnowflakeColumnDefaultTypeMapper>]
[SqlFunctionMapper<AnsiFunctionMapper>]
[Renderer<AnsiRenderer>()]
[ParentLanguage<SqlLanguage>]
public class SnowflakeDialect : BaseDialect
{
    public override string RenderPredicate(SqlPredicateContext context) => context.Predicate.Kind switch
    {
        SqlPredicateKind.NullSafeEquals => $"{context.Column} IS NOT DISTINCT FROM {context.Operand()}",
        SqlPredicateKind.JsonPathExists => ProviderPredicateSql.SnowflakeJsonPathExists(context),
        SqlPredicateKind.WithinLast => ProviderPredicateSql.Window(context, unit =>
            $"DATEADD({unit}, -{context.Bind(context.Predicate.Amount)}, {context.Bind(context.Predicate.AsOf.UtcDateTime)})"),
        SqlPredicateKind.LikeIgnoreCase => ProviderPredicateSql.ILike(context),
        _ => base.RenderPredicate(context)
    };

    internal bool UsesStandardTableDefaults { get; private set; }

    /// <summary>Opts into the documented defaults for Snowflake standard tables.</summary>
    public SnowflakeDialect WithStandardTableDefaults()
    {
        var dialect = (SnowflakeDialect)MemberwiseClone();
        dialect.UsesStandardTableDefaults = true;
        return dialect;
    }

    public override ISchemaSqlRenderer SchemaSqlRenderer => SnowflakeSchemaSqlRenderer.Default;
    public override DialectCapabilities Capabilities { get; } = new()
    {
        ObjectNames = ObjectNameParts.Name | ObjectNameParts.Schema | ObjectNameParts.Database,
        SupportsComments = true,
        NativeTypes = new HashSet<string>(["VARCHAR", "CHAR", "TEXT"], StringComparer.OrdinalIgnoreCase)
    };

    public override TableSqlRenderer TableSqlRenderer { get; } = new ProviderTableSqlRenderer
    {
        TruncateQuery = ProviderTableSqlRenderer.TruncateTable,
        CountRowsQuery = ProviderTableSqlRenderer.CountAll,
        HasRowsQuery = ProviderTableSqlRenderer.LimitOne
    };

    internal SnowflakeDialect(ILanguage language, string[] aliases, IRenderer renderer, ICaster[] casters, IDbTypeMapper dbTypeMapper, ISqlFunctionMapper sqlFunctionMapper)
        : base(language, aliases, renderer, casters, dbTypeMapper, sqlFunctionMapper) { }
}
