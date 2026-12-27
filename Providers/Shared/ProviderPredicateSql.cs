using System.Data;
using System.Globalization;
using System.Text;
using DubUrl.Querying.Templating;

namespace DubUrl.Provider.Shared;

internal static class ProviderPredicateSql
{
    internal static string NullSafeEquals(SqlPredicateContext context)
        => NullSafeEquals(() => context.Column, context.Operand);

    internal static string NullSafeEquals(Func<string> left, Func<string> right)
        => $"({left()} IS NOT NULL AND {right()} IS NOT NULL AND {left()} = {right()}) OR "
            + $"({left()} IS NULL AND {right()} IS NULL)";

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

    // Use native arithmetic for sub-day durations. Binding the other endpoints preserves
    // 24-hour days and UTC calendar clamping across server time zones and SQL dialects.
    internal static string Window(SqlPredicateContext context, Func<string, string> lowerBound, bool withOffset = false)
    {
        var unit = context.Predicate.Unit switch
        {
            SqlTimeUnit.Seconds => "second",
            SqlTimeUnit.Minutes => "minute",
            SqlTimeUnit.Hours => "hour",
            _ => null
        };
        if (unit is null)
            return BoundUtcWindow(context, withOffset);

        return $"{context.Column} >= {lowerBound(unit)} AND {context.Column} < {context.Bind(Timestamp(context.Predicate.AsOf, withOffset))}";
    }

    internal static string IntervalWindow(SqlPredicateContext context, bool withOffset)
        => Window(context, unit => $"{context.Bind(Timestamp(context.Predicate.AsOf, withOffset))} "
            + $"- {context.Bind(context.Predicate.Amount)} * INTERVAL '1 {unit}'", withOffset);

    internal static string BoundUtcWindow(SqlPredicateContext context, bool withOffset = false)
        => $"{context.Column} >= {context.Bind(Timestamp(context.Predicate.Start, withOffset))} "
            + $"AND {context.Column} < {context.Bind(Timestamp(context.Predicate.AsOf, withOffset))}";

    private static object Timestamp(DateTimeOffset value, bool withOffset)
        => withOffset ? (object)value : value.UtcDateTime;

    internal static string SqliteWindow(SqlPredicateContext context)
    {
        // SQLite TEXT timestamps compare lexically; require the same fixed-width UTC encoding in storage.
        static string Encode(DateTimeOffset value)
            => value.ToString("yyyy-MM-dd HH:mm:ss.fffffff", CultureInfo.InvariantCulture);

        return $"{context.Column} >= {context.Bind(Encode(context.Predicate.Start))} AND {context.Column} < {context.Bind(Encode(context.Predicate.AsOf))}";
    }

    internal static string ILike(SqlPredicateContext context)
        => $"{context.Column} ILIKE {BindPattern(context)} ESCAPE '!'";

    internal static string LowerLike(SqlPredicateContext context)
        => $"LOWER({context.Column}) LIKE LOWER({BindPattern(context)}) ESCAPE '!'";

    internal static string MySqlLike(SqlPredicateContext context)
        => $"LOWER(CONVERT({context.Column} USING utf8mb4)) COLLATE utf8mb4_bin "
            + $"LIKE LOWER(CONVERT({BindPattern(context)} USING utf8mb4)) ESCAPE '!'";

    internal static string SqlServerLike(SqlPredicateContext context)
    {
        // Brackets are SQL Server wildcards. Quote every opening bracket in the portable pattern.
        var pattern = ((string?)context.Predicate.Value)?.Replace("[", "[[]", StringComparison.Ordinal);
        return $"{context.Column} COLLATE Latin1_General_100_CI_AS LIKE {context.Bind(new TemplateParameter(pattern, DbType.String))} ESCAPE '!'";
    }


    internal static string SingleStoreLike(SqlPredicateContext context)
    {
        string? pattern = null;
        if (context.Predicate.Value is string value)
        {
            var native = new StringBuilder(value.Length);
            for (var index = 0; index < value.Length; index++)
            {
                var character = value[index];
                if (character == '!')
                {
                    character = value[++index];
                    if (character != '!')
                        native.Append('\\');
                }
                else if (character == '\\')
                    native.Append('\\');
                native.Append(character);
            }
            pattern = native.ToString();
        }
        return $"LOWER({context.Column}) LIKE LOWER({context.Bind(new TemplateParameter(pattern, DbType.String))})";
    }

    private static string BindPattern(SqlPredicateContext context)
        => context.Bind(new TemplateParameter(context.Predicate.Value, DbType.String));
}
