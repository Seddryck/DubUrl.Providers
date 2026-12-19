using DubUrl.Querying;
using DubUrl.Querying.Dialects;
using DubUrl.Querying.Dialects.Casters;
using DubUrl.Querying.Dialects.Functions;
using DubUrl.Querying.Dialects.Renderers;
using DubUrl.Querying.TypeMapping;
using DubUrl.Querying.Templating;
using DubUrl.Provider.Shared;

namespace DubUrl.Provider.Quixote.Sql;

[DbTypeMapper<QuixoteTypeMapper>]
[SqlFunctionMapper<AnsiFunctionMapper>]
[Renderer<AnsiRenderer>]
[ParentLanguage<SqlLanguage>]
public class QuixoteDialect : BaseDialect
{
    public override DialectCapabilities Capabilities { get; } = new()
    {
        SupportsViews = true
    };

    public override string RenderPredicate(SqlPredicateContext context) => context.Predicate.Kind switch
    {
        SqlPredicateKind.NullSafeEquals => $"{context.Column} IS NOT DISTINCT FROM {context.Operand()}",
        SqlPredicateKind.LikeIgnoreCase => ProviderPredicateSql.ILike(context),
        _ => base.RenderPredicate(context)
    };

    internal QuixoteDialect(ILanguage language, string[] aliases, IRenderer renderer, ICaster[] casters,
        IDbTypeMapper dbTypeMapper, ISqlFunctionMapper sqlFunctionMapper)
        : base(language, aliases, renderer, casters, dbTypeMapper, sqlFunctionMapper) { }
}
