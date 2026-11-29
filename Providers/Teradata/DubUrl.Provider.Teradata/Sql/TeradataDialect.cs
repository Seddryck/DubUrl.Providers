using DubUrl.Querying.Templating;
using DubUrl.Provider.Teradata.Schema.Generation;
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

namespace DubUrl.Provider.Teradata.Sql;

[DbTypeMapper<TeradataColumnDefaultTypeMapper>]
[SqlFunctionMapper<AnsiFunctionMapper>]
[Renderer<AnsiRenderer>()]
[ParentLanguage<SqlLanguage>]
public class TeradataDialect : BaseDialect
{
    public override string RenderPredicate(SqlPredicateContext context) => context.Predicate.Kind switch
    {
        SqlPredicateKind.NullSafeEquals => ProviderPredicateSql.NullSafeEquals(context),
        SqlPredicateKind.WithinLast => ProviderPredicateSql.BoundUtcWindow(context),
        SqlPredicateKind.LikeIgnoreCase => ProviderPredicateSql.LowerLike(context),
        _ => base.RenderPredicate(context)
    };

    internal Version? VantageVersion { get; private set; }

    /// <summary>Qualifies typed defaults against the documented Teradata Vantage syntax.</summary>
    public TeradataDialect WithVantageColumnDefaults(Version serverVersion)
    {
        ArgumentNullException.ThrowIfNull(serverVersion);
        var dialect = (TeradataDialect)MemberwiseClone();
        dialect.VantageVersion = serverVersion;
        return dialect;
    }

    public override ISchemaSqlRenderer SchemaSqlRenderer => TeradataSchemaSqlRenderer.Default;
    public override DialectCapabilities Capabilities { get; } = new()
    {
        SupportsComments = true,
        NativeTypes = new HashSet<string>(["VARCHAR", "CHAR", "CLOB"], StringComparer.OrdinalIgnoreCase)
    };

    public override string RenderTableName(SchemaSqlObjectName table)
    {
        if (table.Database is null) return base.RenderTableName(table);
        if (table.Schema is not null)
            throw new NotSupportedException("Teradata accepts one database qualifier.");
        return base.RenderTableName(table with { Schema = table.Database, Database = null });
    }

    public override TableSqlRenderer TableSqlRenderer { get; } = new ProviderTableSqlRenderer
    {
        CountRowsQuery = "SELECT CAST(COUNT(*) AS BIGINT) FROM {0}",
        HasRowsQuery = "SELECT TOP 1 1 FROM {0}"
    };

    internal TeradataDialect(ILanguage language, string[] aliases, IRenderer renderer, ICaster[] casters, IDbTypeMapper dbTypeMapper, ISqlFunctionMapper sqlFunctionMapper)
        : base(language, aliases, renderer, casters, dbTypeMapper, sqlFunctionMapper) { }
}
