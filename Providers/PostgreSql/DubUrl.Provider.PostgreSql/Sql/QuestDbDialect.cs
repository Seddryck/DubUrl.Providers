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
[ReturnCaster<DecimalConverter>]
[ParentLanguage<SqlLanguage>]
public class QuestDbDialect : BaseDialect
{
    public override string RenderPredicate(SqlPredicateContext context) => context.Predicate.Kind switch
    {
        SqlPredicateKind.NullSafeEquals => ProviderPredicateSql.NullSafeEquals(context),
        SqlPredicateKind.WithinLast => ProviderPredicateSql.Window(context, unit =>
            $"dateadd('{unit[0]}', -{context.Bind(context.Predicate.Amount)}, {context.Bind(context.Predicate.AsOf.UtcDateTime)})"),
        _ => base.RenderPredicate(context)
    };

    public override ISchemaSqlRenderer SchemaSqlRenderer => QuestDbSchemaSqlRenderer.Default;

    public override DialectCapabilities Capabilities { get; } = QuestDbSchemaCapabilities.Create();

    internal Version? ServerVersion { get; private set; }

    /// <summary>Qualifies version-dependent structured column types.</summary>
    public QuestDbDialect WithServerVersion(Version serverVersion)
    {
        ArgumentNullException.ThrowIfNull(serverVersion);
        var dialect = (QuestDbDialect)MemberwiseClone();
        dialect.ServerVersion = serverVersion;
        return dialect;
    }

    public override string RenderTableName(SchemaSqlObjectName table)
        => ProviderTableNames.RenderUnqualified(this, table);

    public override TableSqlRenderer TableSqlRenderer { get; } = new ProviderTableSqlRenderer
    {
        TruncateQuery = ProviderTableSqlRenderer.TruncateTable,
        CountRowsQuery = "SELECT COUNT() FROM {0}",
        HasRowsQuery = ProviderTableSqlRenderer.LimitOne
    };

    internal QuestDbDialect(ILanguage language, string[] aliases, IRenderer renderer, ICaster[] casters, IDbTypeMapper dbTypeMapper, ISqlFunctionMapper sqlFunctionMapper)
        : base(language, aliases, renderer, casters, dbTypeMapper, sqlFunctionMapper) { }
}
