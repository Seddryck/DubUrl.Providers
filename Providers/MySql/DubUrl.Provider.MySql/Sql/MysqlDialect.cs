using DubUrl.Querying.Parametrizing;
using DubUrl.Querying.Templating;
using DubUrl.Provider.MySql.Schema.Generation;
using DubUrl.Provider.MySql.Sql.Functions;
using DubUrl.Provider.MySql.Sql.Rendering;
using DubUrl.Provider.MySql.Sql.Types;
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

[DbTypeMapper<MySqlTypeMapper>]
[SqlFunctionMapper<MySqlFunctionMapper>]
[Renderer<MySqlRenderer>()]
[ReturnCaster<BooleanConverter>]
[ReturnCaster<DateTimeCaster<DateOnly>>]
[ReturnCaster<TimeSpanCaster<TimeOnly>>]
[ParentLanguage<SqlLanguage>]
public class MySqlDialect : BaseDialect, IQueryExpressionDialect
{
    IQueryExpressionSql IQueryExpressionDialect.Expressions { get; } = new ProviderExpressionSql(QueryEngine.MySql);

    /// <summary>Offline renderer using the native connector's parameter convention.</summary>
    public static QueryRenderer CreateQueryRenderer()
        => new(new MySqlDialect(new SqlLanguage(), [], new MySqlRenderer(), [],
            MySqlTypeMapper.Instance, MySqlFunctionMapper.Instance), new NamedParametrizer());

    public string NullSafeEquals(Func<string> left, Func<string> right) => $"{left()} <=> {right()}";
    public string TestTrue(string condition) => $"({condition} IS TRUE)";
    public string ProjectBoolean(Func<string> condition) => condition();

    public override string RenderPredicate(SqlPredicateContext context) => context.Predicate.Kind switch
    {
        SqlPredicateKind.NullSafeEquals => $"{context.Column} <=> {context.Operand()}",
        SqlPredicateKind.JsonPathExists => $"COALESCE(JSON_CONTAINS_PATH({context.Column}, 'one', {context.Operand()}), 0) = 1",
        SqlPredicateKind.WithinLast => ProviderPredicateSql.Window(context, unit =>
            $"DATE_SUB({context.Bind(context.Predicate.AsOf.UtcDateTime)}, INTERVAL {context.Bind(context.Predicate.Amount)} {unit})"),
        SqlPredicateKind.LikeIgnoreCase => ProviderPredicateSql.MySqlLike(context),
        _ => base.RenderPredicate(context)
    };

    public override ISchemaSqlRenderer SchemaSqlRenderer => MySqlSchemaSqlRenderer.Default;

    internal Version? InnoDbVersion { get; private set; }
    internal Version? MariaDbVersion { get; private set; }

    /// <summary>Qualifies typed column defaults for an actual MySQL server whose DDL session uses InnoDB.</summary>
    public MySqlDialect WithInnoDbDefaults(Version serverVersion)
    {
        ArgumentNullException.ThrowIfNull(serverVersion);
        var dialect = (MySqlDialect)MemberwiseClone();
        dialect.InnoDbVersion = serverVersion;
        dialect.MariaDbVersion = null;
        return dialect;
    }

    /// <summary>Qualifies typed defaults and structured columns for MariaDB independently of MySQL capabilities.</summary>
    public MySqlDialect WithMariaDbDefaults(Version serverVersion)
    {
        ArgumentNullException.ThrowIfNull(serverVersion);
        var dialect = (MySqlDialect)MemberwiseClone();
        dialect.InnoDbVersion = null;
        dialect.MariaDbVersion = serverVersion;
        return dialect;
    }

    public override DialectCapabilities Capabilities { get; } = MysqlSchemaCapabilities.Create();

    public override TableSqlRenderer TableSqlRenderer { get; } = new ProviderTableSqlRenderer
    {
        TruncateQuery = ProviderTableSqlRenderer.TruncateTable,
        CountRowsQuery = ProviderTableSqlRenderer.CountAll,
        HasRowsQuery = ProviderTableSqlRenderer.LimitOne
    };

    internal MySqlDialect(ILanguage language, string[] aliases, IRenderer renderer, ICaster[] casters, IDbTypeMapper dbTypeMapper, ISqlFunctionMapper sqlFunctionMapper)
       : base(language, aliases, renderer, casters, dbTypeMapper, sqlFunctionMapper) { }
}
