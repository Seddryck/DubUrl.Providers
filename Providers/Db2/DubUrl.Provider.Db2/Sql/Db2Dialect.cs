using DubUrl.Querying.Templating;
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

namespace DubUrl.Provider.Db2.Sql;

[DbTypeMapper<Db2ColumnDefaultTypeMapper>]
[SqlFunctionMapper<AnsiFunctionMapper>]
[Renderer<AnsiRenderer>()]
[ReturnCaster<DateTimeCaster<DateOnly>>]
[ReturnCaster<TimeSpanCaster<TimeOnly>>]
[ParentLanguage<SqlLanguage>]
public class Db2Dialect : BaseDialect
{
    public override string RenderPredicate(SqlPredicateContext context) => context.Predicate.Kind switch
    {
        SqlPredicateKind.NullSafeEquals => ProviderPredicateSql.NullSafeEquals(context),
        SqlPredicateKind.WithinLast => ProviderPredicateSql.Window(context, unit =>
            $"ADD_{unit}S({context.Bind(context.Predicate.AsOf.UtcDateTime)}, -{context.Bind(context.Predicate.Amount)})"),
        SqlPredicateKind.LikeIgnoreCase => ProviderPredicateSql.LowerLike(context),
        _ => base.RenderPredicate(context)
    };

    internal Version? LuwVersion { get; private set; }

    /// <summary>Qualifies typed defaults for Db2 LUW. Db2 for i and z/OS use separate rules.</summary>
    public Db2Dialect WithLuwColumnDefaults(Version serverVersion)
    {
        ArgumentNullException.ThrowIfNull(serverVersion);
        var dialect = (Db2Dialect)MemberwiseClone();
        dialect.LuwVersion = serverVersion;
        return dialect;
    }

    public override ISchemaSqlRenderer SchemaSqlRenderer => Db2ColumnDefaults.Instance;

    public override DialectCapabilities Capabilities { get; } = new() { SupportsComments = true };

    public override TableSqlRenderer TableSqlRenderer { get; } = new ProviderTableSqlRenderer
    {
        TruncateQuery = "TRUNCATE TABLE {0} IMMEDIATE",
        CountRowsQuery = ProviderTableSqlRenderer.CountBig,
        HasRowsQuery = ProviderTableSqlRenderer.FetchOne
    };

    internal Db2Dialect(ILanguage language, string[] aliases, IRenderer renderer, ICaster[] casters, IDbTypeMapper dbTypeMapper, ISqlFunctionMapper sqlFunctionMapper)
        : base(language, aliases, renderer, casters, dbTypeMapper, sqlFunctionMapper) { }
}
