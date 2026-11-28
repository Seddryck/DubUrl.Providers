using DubUrl.Querying.Dialects;
using DubUrl.Querying.Dialects.Formatters;

namespace DubUrl.Provider.Shared;

internal static class ProviderTableNames
{
    public static string RenderUnqualified(IDialect dialect, SchemaSqlObjectName table)
    {
        RequireUnqualified(table);
        return dialect.Renderer.Render(table.Name, "identity");
    }

    public static string RenderFile(SchemaSqlObjectName table)
    {
        RequireUnqualified(table);
        if (table.Name.IndexOfAny(['[', ']', '\0']) >= 0)
            throw new InvalidIdentifierException("Worksheet and file names cannot contain square brackets or NUL characters.");
        return $"[{table.Name}]";
    }

    private static void RequireUnqualified(SchemaSqlObjectName table)
    {
        if (table.Catalog is not null || table.Database is not null || table.Schema is not null)
            throw new NotSupportedException("The selected provider requires an unqualified table name.");
    }
}
