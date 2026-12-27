using DubUrl.Querying.Dialects;
using DubUrl.QueryModel;

namespace DubUrl.Provider.Shared;

internal enum QueryEngine { SqlServer, PostgreSql, Sqlite, DuckDb, MySql, Databricks, Oracle }

/// <summary>Render operands lazily. Positional parameters need a separate binding at each occurrence.</summary>
internal sealed partial class ProviderExpressionSql(QueryEngine engine) : IQueryExpressionSql
{
    // Microsoft.Data.Sqlite binds Decimal as TEXT. A computed expression has no
    // column affinity to convert it before a comparison, so type the parameter.
    public string Placeholder(string placeholder, Type? valueType)
        => engine == QueryEngine.Sqlite && valueType == typeof(decimal)
            ? $"CAST({placeholder} AS NUMERIC)"
            : placeholder;

    public string Divide(Func<string> left, Func<string> right) => engine switch
    {
        QueryEngine.Sqlite => $"(CAST({left()} AS REAL) / NULLIF({right()}, 0))",
        QueryEngine.PostgreSql => $"(CAST({left()} AS numeric) / NULLIF({right()}, 0))",
        QueryEngine.SqlServer => $"(({left()} * 1.0) / NULLIF({right()}, 0))",
        _ => $"({left()} / NULLIF({right()}, 0))",
    };

    public string TextFunction(Function function, Func<string> operand)
    {
        if (function == Function.Upper) return $"UPPER({operand()})";
        if (function == Function.Lower) return $"LOWER({operand()})";
        if (function == Function.Length) return Length(operand);
        if (function == Function.Trim) return Trim(operand);
        throw new NotSupportedException($"Unsupported text function '{function.Name}'.");
    }

    private string Length(Func<string> value) => engine switch
    {
        // The sentinel keeps trailing spaces visible to LEN, including for fixed-length columns.
        QueryEngine.SqlServer => $"(LEN(CAST({value()} AS nvarchar(max)) + N'#') - 1)",
        QueryEngine.MySql => $"CHAR_LENGTH({value()})",
        _ => $"LENGTH({value()})",
    };

    private string Trim(Func<string> value) => engine switch
    {
        QueryEngine.SqlServer => $"TRIM(NCHAR(9) + NCHAR(10) + NCHAR(13) + N' ' FROM {value()})",
        QueryEngine.Sqlite => $"TRIM({value()}, CHAR(9,10,13,32))",
        QueryEngine.PostgreSql => $"BTRIM({value()}, CHR(9) || CHR(10) || CHR(13) || ' ')",
        QueryEngine.DuckDb => $"TRIM({value()}, CHR(9) || CHR(10) || CHR(13) || ' ')",
        QueryEngine.Oracle => $"LTRIM(RTRIM({value()}, CHR(9)||CHR(10)||CHR(13)||' '), CHR(9)||CHR(10)||CHR(13)||' ')",
        QueryEngine.MySql => $"REGEXP_REPLACE({value()}, '^[[:space:]]+|[[:space:]]+$', '')",
        QueryEngine.Databricks => $"regexp_replace({value()}, r'^\\s+|\\s+$', '')",
        _ => throw new NotSupportedException(),
    };

    public string Match(TextMatchOperator operation, TextComparison comparison, Func<string> operand, Func<string> search)
    {
        string Text(Func<string> render)
        {
            var value = comparison == TextComparison.IgnoreCase ? $"LOWER({render()})" : render();
            return engine switch
            {
                QueryEngine.SqlServer => $"({value} COLLATE Latin1_General_100_BIN2)",
                QueryEngine.MySql => $"CAST({value} AS BINARY)",
                QueryEngine.Oracle => $"({value} COLLATE BINARY)",
                _ => value,
            };
        }

        // Substring operations never interpret SQL wildcards. Reverse both operands
        // for suffix checks on engines without a native ends-with operation.
        var suffix = operation == TextMatchOperator.EndsWith;
        string Haystack() => Text(operand);
        string Needle() => Text(search);
        if (suffix)
        {
            switch (engine)
            {
                case QueryEngine.Sqlite:
                    return $"(SUBSTR({Haystack()}, LENGTH({Haystack()}) + 1 - LENGTH({Needle()})) = {Needle()} COLLATE BINARY)";
                case QueryEngine.Oracle:
                    return $"(SUBSTR({Haystack()}, -LENGTH({Needle()})) = {Needle()})";
                case QueryEngine.Databricks:
                    return $"endswith({Haystack()}, {Needle()})";
                case QueryEngine.DuckDb:
                    return $"ends_with({Haystack()}, {Needle()})";
            }
        }

        string Arg(Func<string> render) => suffix ? $"REVERSE({render()})" : render();
        var index = engine switch
        {
            QueryEngine.SqlServer => $"(CASE WHEN DATALENGTH({Needle()}) = 0 AND {Haystack()} IS NOT NULL THEN 1 " +
                $"ELSE CHARINDEX({Arg(Needle)}, {Arg(Haystack)}) END)",
            QueryEngine.PostgreSql => $"STRPOS({Arg(Haystack)}, {Arg(Needle)})",
            _ => $"INSTR({Arg(Haystack)}, {Arg(Needle)})",
        };
        return operation == TextMatchOperator.Contains ? $"({index} > 0)" : $"({index} = 1)";
    }

    public string Extract(DatePart part, ScalarType source, Func<string> operand)
    {
        if (source == ScalarType.DateTimeOffset && engine != QueryEngine.SqlServer)
            throw Unsupported(source, part);
        if (source == ScalarType.Time && engine is QueryEngine.Oracle or QueryEngine.Databricks)
            throw Unsupported(source, part);

        var unit = part switch
        {
            DatePart.Year => "YEAR",
            DatePart.Month => "MONTH",
            DatePart.Day => "DAY",
            DatePart.Hour => "HOUR",
            DatePart.Minute => "MINUTE",
            DatePart.Second => "SECOND",
            _ => throw Unsupported(source, part),
        };
        if (engine == QueryEngine.Sqlite)
        {
            var format = part switch
            {
                DatePart.Year => "%Y",
                DatePart.Month => "%m",
                DatePart.Day => "%d",
                DatePart.Hour => "%H",
                DatePart.Minute => "%M",
                _ => "%S",
            };
            return $"CAST(STRFTIME('{format}', {operand()}) AS INTEGER)";
        }
        if (engine == QueryEngine.SqlServer) return $"DATEPART({unit}, {operand()})";
        if (engine == QueryEngine.Oracle && source == ScalarType.DateTime)
            return $"TRUNC(EXTRACT({unit} FROM CAST({operand()} AS TIMESTAMP)))";
        if (engine is QueryEngine.PostgreSql or QueryEngine.DuckDb or QueryEngine.Oracle)
            return $"FLOOR(EXTRACT({unit} FROM {operand()}))";
        return $"{unit}({operand()})";
    }

    private NotSupportedException Unsupported(ScalarType source, object operation)
        => new($"{engine} cannot render {operation} for {source}.");
}
