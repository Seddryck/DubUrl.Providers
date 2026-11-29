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
}
