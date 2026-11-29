using DubUrl.Querying.Templating;
using DubUrl.Provider.SqlServer.Schema.Generation;
using DubUrl.Provider.SqlServer.Sql.Functions;
using DubUrl.Provider.SqlServer.Sql.Rendering;
using DubUrl.Provider.SqlServer.Sql.Types;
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

namespace DubUrl.Provider.SqlServer.Sql;

[DbTypeMapper<TSqlTypeMapper>]
[SqlFunctionMapper<TSqlFunctionMapper>]
[Renderer<TSqlRenderer>()]
[ReturnCaster<BooleanConverter>]
[ReturnCaster<DecimalConverter>]
[ReturnCaster<DateTimeCaster<DateOnly>>]
[ReturnCaster<TimeSpanCaster<TimeOnly>>]
[ParentLanguage<SqlLanguage>]
public class TSqlDialect : BaseDialect
{
    public override string RenderPredicate(SqlPredicateContext context) => context.Predicate.Kind switch
    {
        SqlPredicateKind.NullSafeEquals => ServerVersion is { Major: >= 16 } ? $"{context.Column} IS NOT DISTINCT FROM {context.Operand()}" : ProviderPredicateSql.NullSafeEquals(context),
        SqlPredicateKind.JsonPathExists => ServerVersion is { Major: < 16 } ? throw context.Unsupported() : $"COALESCE(JSON_PATH_EXISTS({context.Column}, {context.Operand()}), 0) = 1",
        SqlPredicateKind.WithinLast => ProviderPredicateSql.Window(context, unit =>
            $"DATEADD({unit}, -{context.Bind(context.Predicate.Amount)}, {context.Bind(context.Predicate.AsOf)})", withOffset: true),
        SqlPredicateKind.LikeIgnoreCase => ProviderPredicateSql.SqlServerLike(context),
        _ => base.RenderPredicate(context)
    };

    public override ISchemaSqlRenderer SchemaSqlRenderer => TSqlSchemaSqlRenderer.Default;

    internal Version? ServerVersion { get; private set; }

    /// <summary>Sets the SQL Server version for offline planning of version-dependent schema features.</summary>
    public TSqlDialect WithServerVersion(Version serverVersion)
    {
        ArgumentNullException.ThrowIfNull(serverVersion);
        var dialect = (TSqlDialect)MemberwiseClone();
        dialect.ServerVersion = serverVersion;
        return dialect;
    }

    public override DialectCapabilities Capabilities { get; } = TSqlSchemaCapabilities.Create();

    public override TableSqlRenderer TableSqlRenderer { get; } = new ProviderTableSqlRenderer
    {
        TruncateQuery = ProviderTableSqlRenderer.TruncateTable,
        CountRowsQuery = ProviderTableSqlRenderer.CountBig,
        HasRowsQuery = "SELECT TOP (1) 1 FROM {0}"
    };

    internal TSqlDialect(ILanguage language, string[] aliases, IRenderer renderer, ICaster[] casters, IDbTypeMapper dbTypeMapper, ISqlFunctionMapper sqlFunctionMapper)
        : base(language, aliases, renderer, casters, dbTypeMapper, sqlFunctionMapper) { }
}
