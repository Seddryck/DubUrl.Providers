using System.Data;
using System.Globalization;
using DubUrl.Querying.Templating;

namespace DubUrl.Provider.Shared;

internal static class ProviderPredicateSql
{
    internal static string NullSafeEquals(SqlPredicateContext context)
    {
        var column = context.Column;
        return $"({column} IS NOT NULL AND {context.Operand()} IS NOT NULL AND {column} = {context.Operand()}) OR "
            + $"({column} IS NULL AND {context.Operand()} IS NULL)";
    }

    internal static string PostgreSqlJsonPathExists(SqlPredicateContext context)
        => $"COALESCE(jsonb_path_exists({context.Column}, CAST({context.Bind("strict " + context.Predicate.Value)} AS jsonpath), '{{}}', true), false)";

    internal static string SnowflakeJsonPathExists(SqlPredicateContext context)
    {
        var path = (string)context.Predicate.Value!;
        if (path == "$")
            return $"{context.Column} IS NOT NULL";

        // GET_PATH omits the JSONPath root and accepts bracket notation for a leading index.
        var nativePath = path[1] == '.' ? path[2..] : path[1..];
        return $"GET_PATH({context.Column}, {context.Bind(nativePath)}) IS NOT NULL";
    }
}
