using DubUrl.Querying.Templating;
using DubUrl.Provider.FirebirdSql.Sql.Functions;
using DubUrl.Provider.FirebirdSql.Sql.Rendering;
using DubUrl.Provider.FirebirdSql.Sql.Types;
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

namespace DubUrl.Provider.FirebirdSql.Sql;

[DbTypeMapper<FirebirdSqlTypeMapper>]
[SqlFunctionMapper<FirebirdSqlFunctionMapper>]
[Renderer<FirebirdSqlRenderer>()]
[ReturnCaster<DateTimeCaster<DateOnly>>]
[ReturnCaster<TimeSpanCaster<TimeOnly>>]
[ParentLanguage<SqlLanguage>]
public class FirebirdSqlDialect : BaseDialect
{
    public override string RenderPredicate(SqlPredicateContext context) => context.Predicate.Kind switch
    {
        SqlPredicateKind.NullSafeEquals => $"{context.Column} IS NOT DISTINCT FROM {context.Operand()}",
        SqlPredicateKind.WithinLast => ProviderPredicateSql.Window(context, unit =>
            $"DATEADD({unit}, -{context.Bind(context.Predicate.Amount)}, CAST({context.Bind(context.Predicate.AsOf.UtcDateTime)} AS TIMESTAMP))"),
        SqlPredicateKind.LikeIgnoreCase => ProviderPredicateSql.LowerLike(context),
        _ => base.RenderPredicate(context)
    };

    internal Version? ServerVersion { get; private set; }

    /// <summary>Sets the Firebird server version for typed column-default planning.</summary>
    public FirebirdSqlDialect WithServerVersion(Version serverVersion)
    {
        ArgumentNullException.ThrowIfNull(serverVersion);
        var dialect = (FirebirdSqlDialect)MemberwiseClone();
        dialect.ServerVersion = serverVersion;
        return dialect;
    }

    public override ISchemaSqlRenderer SchemaSqlRenderer => FirebirdColumnDefaults.Instance;

    public override DialectCapabilities Capabilities { get; } = new() { SupportsComments = true };

    public override string RenderTableName(SchemaSqlObjectName table)
        => ProviderTableNames.RenderUnqualified(this, table);

    private static readonly TableSqlRenderer ModernTableSql = new ProviderTableSqlRenderer
    {
        CountRowsQuery = ProviderTableSqlRenderer.CountAll,
        HasRowsQuery = "SELECT FIRST 1 1 FROM {0}"
    };

    private static readonly TableSqlRenderer LegacyTableSql = new ProviderTableSqlRenderer
    {
        HasRowsQuery = "SELECT FIRST 1 1 FROM {0}"
    };

    public override TableSqlRenderer TableSqlRenderer => ServerVersion is { Major: < 3 } ? LegacyTableSql : ModernTableSql;

    internal FirebirdSqlDialect(ILanguage language, string[] aliases, IRenderer renderer, ICaster[] casters, IDbTypeMapper dbTypeMapper, ISqlFunctionMapper sqlFunctionMapper)
        : base(language, aliases, renderer, casters, dbTypeMapper, sqlFunctionMapper) { }
}
