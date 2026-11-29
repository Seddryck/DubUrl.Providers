using DubUrl.Querying.Templating;
using DubUrl.Provider.PostgreSql.Schema.Generation;
using DubUrl.Provider.PostgreSql.Sql.Functions;
using DubUrl.Provider.PostgreSql.Sql.Rendering;
using DubUrl.Provider.PostgreSql.Sql.Types;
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

namespace DubUrl.Provider.PostgreSql.Sql;

[DbTypeMapper<PgsqlTypeMapper>]
[SqlFunctionMapper<PgsqlFunctionMapper>]
[Renderer<PgsqlRenderer>()]
[ReturnCaster<DateTimeCaster<DateOnly>>]
[ReturnCaster<TimeSpanCaster<TimeOnly>>]
[ReturnCaster<DecimalConverter>]
[ParentLanguage<SqlLanguage>]
public class CrateDbDialect : BaseDialect
{
    public override string RenderPredicate(SqlPredicateContext context) => context.Predicate.Kind switch
    {
        SqlPredicateKind.NullSafeEquals => ProviderPredicateSql.NullSafeEquals(context),
        SqlPredicateKind.WithinLast => ProviderPredicateSql.BoundUtcWindow(context),
        _ => base.RenderPredicate(context)
    };

    public override ISchemaSqlRenderer SchemaSqlRenderer => CrateDbSchemaSqlRenderer.Default;

    public override DialectCapabilities Capabilities { get; } = CrateDbSchemaCapabilities.Create();

    internal Version? ServerVersion { get; private set; }

    /// <summary>Qualifies version-dependent structured column types.</summary>
    public CrateDbDialect WithServerVersion(Version serverVersion)
    {
        ArgumentNullException.ThrowIfNull(serverVersion);
        var dialect = (CrateDbDialect)MemberwiseClone();
        dialect.ServerVersion = serverVersion;
        return dialect;
    }

    public override TableSqlRenderer TableSqlRenderer { get; } = new ProviderTableSqlRenderer
    {
        CountRowsQuery = ProviderTableSqlRenderer.CountAll,
        HasRowsQuery = ProviderTableSqlRenderer.LimitOne
    };

    internal CrateDbDialect(ILanguage language, string[] aliases, IRenderer renderer, ICaster[] casters, IDbTypeMapper dbTypeMapper, ISqlFunctionMapper sqlFunctionMapper)
       : base(language, aliases, renderer, casters, dbTypeMapper, sqlFunctionMapper) { }
}
