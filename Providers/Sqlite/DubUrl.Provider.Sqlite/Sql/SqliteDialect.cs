using DubUrl.Querying.Parametrizing;
using DubUrl.Querying.Templating;
using DubUrl.Provider.Sqlite.Schema.Generation;
using DubUrl.Provider.Sqlite.Sql.Functions;
using DubUrl.Provider.Sqlite.Sql.Rendering;
using DubUrl.Provider.Sqlite.Sql.Types;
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

namespace DubUrl.Provider.Sqlite.Sql;

[DbTypeMapper<SqliteTypeMapper>]
[SqlFunctionMapper<SqliteFunctionMapper>]
[Renderer<SqliteRenderer>()]
[ReturnCaster<BooleanConverter>]
[ReturnCaster<DecimalConverter>]
[ReturnCaster<Parser<DateOnly>>]
[ReturnCaster<Parser<TimeOnly>>]
[ReturnCaster<Parser<DateTime>>]
[ReturnCaster<Parser<TimeSpan>>]
[ParentLanguage<SqlLanguage>]
public class SqliteDialect : BaseDialect, IQueryExpressionDialect
{
    IQueryExpressionSql IQueryExpressionDialect.Expressions { get; } = new ProviderExpressionSql(QueryEngine.Sqlite);

    /// <summary>Offline renderer using the native connector's parameter convention.</summary>
    public static QueryRenderer CreateQueryRenderer()
        => new(new SqliteDialect(new SqlLanguage(), [], new SqliteRenderer(), [],
            SqliteTypeMapper.Instance, SqliteFunctionMapper.Instance), new NamedParametrizer());

    public string NullSafeEquals(Func<string> left, Func<string> right) => $"{left()} IS {right()}";
    public string TestTrue(string condition) => $"({condition} IS TRUE)";
    public string ProjectBoolean(Func<string> condition) => condition();

    public override string RenderPredicate(SqlPredicateContext context) => context.Predicate.Kind switch
    {
        SqlPredicateKind.NullSafeEquals => $"{context.Column} IS {context.Operand()}",
        SqlPredicateKind.JsonPathExists => $"json_type({context.Column}, {context.Operand()}) IS NOT NULL",
        SqlPredicateKind.WithinLast => ProviderPredicateSql.SqliteWindow(context),
        SqlPredicateKind.LikeIgnoreCase => $"{context.Column} LIKE {context.Bind(new TemplateParameter(context.Predicate.Value, System.Data.DbType.String))} ESCAPE '!'",
        _ => base.RenderPredicate(context)
    };

    public override ISchemaSqlRenderer SchemaSqlRenderer => SqliteSchemaSqlRenderer.Default;

    public override DialectCapabilities Capabilities { get; } = SqliteSchemaCapabilities.Create();

    internal Version? ServerVersion { get; private set; }

    /// <summary>Qualifies JSON support for the SQLite library used by the connection.</summary>
    public SqliteDialect WithServerVersion(Version serverVersion)
    {
        ArgumentNullException.ThrowIfNull(serverVersion);
        var dialect = (SqliteDialect)MemberwiseClone();
        dialect.ServerVersion = serverVersion;
        return dialect;
    }

    public override TableSqlRenderer TableSqlRenderer { get; } = new ProviderTableSqlRenderer
    {
        CountRowsQuery = ProviderTableSqlRenderer.CountAll,
        HasRowsQuery = ProviderTableSqlRenderer.LimitOne,
        MissingTable = IsMissingTable
    };

    private static bool IsMissingTable(Exception error)
        => error.GetType().FullName == "Microsoft.Data.Sqlite.SqliteException"
            && error.GetType().GetProperty("SqliteErrorCode")?.GetValue(error) is 1
            && error.Message.StartsWith("SQLite Error 1: 'no such table: ", StringComparison.Ordinal);

    internal SqliteDialect(ILanguage language, string[] aliases, IRenderer renderer, ICaster[] casters, IDbTypeMapper dbTypeMapper, ISqlFunctionMapper sqlFunctionMapper)
        : base(language, aliases, renderer, casters, dbTypeMapper, sqlFunctionMapper) { }
}
