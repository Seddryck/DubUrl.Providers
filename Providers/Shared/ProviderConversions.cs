using DubUrl.QueryModel;

namespace DubUrl.Provider.Shared;

internal sealed partial class ProviderExpressionSql
{
    private bool NativeBoolean => engine is QueryEngine.PostgreSql or QueryEngine.DuckDb or QueryEngine.Databricks;
    private string Truth(bool value) => NativeBoolean ? (value ? "TRUE" : "FALSE") : (value ? "1" : "0");
    private string IntegerType => engine switch
    {
        QueryEngine.MySql => "SIGNED",
        QueryEngine.Oracle => "NUMBER(10)",
        _ => "INT",
    };

    public string ConvertScalar(ScalarType source, ScalarType target, Func<string> operand)
    {
        if (source == ScalarType.Text)
        {
            // MySQL 8.4 truncates the fractional part when casting the ICU
            // result of REGEXP_REPLACE directly to DECIMAL. Use native TRIM here.
            string Text() => engine == QueryEngine.MySql ? $"TRIM({operand()})" : Trim(operand);
            return target switch
            {
                ScalarType.Boolean => $"(CASE LOWER({Text()}) WHEN 'true' THEN {Truth(true)} WHEN '1' THEN {Truth(true)} WHEN 'false' THEN {Truth(false)} WHEN '0' THEN {Truth(false)} END)",
                ScalarType.Integer or ScalarType.Decimal => ParseNumber(Text, target),
                ScalarType.Date or ScalarType.Time or ScalarType.DateTime => ParseTemporal(Text, target),
                _ => throw Unsupported(source, target),
            };
        }

        return (source, target) switch
        {
            (ScalarType.Integer, ScalarType.Text) => engine switch
            {
                QueryEngine.MySql => $"CAST({operand()} AS CHAR)",
                QueryEngine.Oracle => $"TO_CHAR({operand()}, 'TM9')",
                QueryEngine.Databricks => $"CAST({operand()} AS STRING)",
                QueryEngine.Sqlite => $"CAST({operand()} AS TEXT)",
                _ => $"CAST({operand()} AS VARCHAR(12))",
            },
            (ScalarType.Integer, ScalarType.Decimal) => $"CAST({operand()} AS DECIMAL(28,10))",
            (ScalarType.Decimal, ScalarType.Integer) => TruncateInteger(operand),
            (ScalarType.Integer or ScalarType.Decimal, ScalarType.Boolean) =>
                $"(CASE WHEN {operand()} IS NULL THEN NULL WHEN {operand()} = 0 THEN {Truth(false)} ELSE {Truth(true)} END)",
            (ScalarType.Boolean, ScalarType.Integer) => BooleanCase(operand, "1", "0"),
            (ScalarType.Boolean, ScalarType.Text) => BooleanCase(operand, "'True'", "'False'"),
            (ScalarType.DateTime, ScalarType.Date) when engine == QueryEngine.Sqlite => $"DATE({operand()})",
            (ScalarType.DateTime, ScalarType.Date) when engine == QueryEngine.Oracle => $"TRUNC({operand()})",
            (ScalarType.DateTime, ScalarType.Date) => $"CAST({operand()} AS DATE)",
            (ScalarType.DateTime, ScalarType.Time) when engine == QueryEngine.Sqlite => $"TIME({operand()})",
            (ScalarType.DateTime, ScalarType.Time) when engine is not (QueryEngine.Oracle or QueryEngine.Databricks) =>
                $"CAST({operand()} AS TIME)",
            _ => throw Unsupported(source, target),
        };
    }

    private string BooleanCase(Func<string> operand, string yes, string no)
        => $"(CASE {operand()} WHEN {Truth(true)} THEN {yes} WHEN {Truth(false)} THEN {no} END)";

    private string TruncateInteger(Func<string> value)
    {
        string Truncated() => engine switch
        {
            QueryEngine.MySql => $"TRUNCATE({value()}, 0)",
            QueryEngine.Sqlite or QueryEngine.SqlServer => value(),
            QueryEngine.Databricks => value(),
            _ => $"TRUNC({value()})",
        };
        return $"(CASE WHEN {value()} > -2147483649 AND {value()} < 2147483648 THEN CAST({Truncated()} AS {IntegerType}) END)";
    }

    private string ParseNumber(Func<string> text, ScalarType target)
    {
        var integer = target == ScalarType.Integer;
        var type = integer ? IntegerType : "DECIMAL(28,10)";
        var pattern = integer ? "^[+-]?[0-9]{1,10}$" : "^[+-]?[0-9]{1,18}([.][0-9]{1,10})?$";
        switch (engine)
        {
            case QueryEngine.SqlServer:
                return $"TRY_CONVERT({type}, NULLIF({text()}, ''))";
            case QueryEngine.DuckDb:
                return $"(CASE WHEN regexp_full_match({text()}, '{pattern}') THEN TRY_CAST({text()} AS {type}) END)";
            case QueryEngine.Databricks:
                return $"(CASE WHEN {text()} RLIKE '{pattern}' THEN TRY_CAST({text()} AS {type}) END)";
            case QueryEngine.Sqlite:
                return ParseSqliteNumber(text, integer);
        }

        string Valid() => engine == QueryEngine.PostgreSql
            ? $"{text()} ~ '{pattern}'"
            : $"REGEXP_LIKE({text()}, '{pattern}')";
        string Number()
        {
            if (engine != QueryEngine.Oracle) return $"CAST({text()} AS DECIMAL(28,10))";
            // Avoid using the session's NLS decimal separator.
            return $"TO_NUMBER({text()} DEFAULT NULL ON CONVERSION ERROR, '999999999999999999D9999999999', 'NLS_NUMERIC_CHARACTERS=''.,''')";
        }
        // Never feed invalid text into a strict cast. Check bounds before narrowing.
        return integer
            ? $"(CASE WHEN {Valid()} THEN CASE WHEN {Number()} BETWEEN -2147483648 AND 2147483647 THEN CAST({Number()} AS {type}) END END)"
            : $"(CASE WHEN {Valid()} THEN {Number()} END)";
    }

    private static string ParseSqliteNumber(Func<string> text, bool integer)
    {
        // SQLite casts a non-numeric prefix to zero. Validate the entire input first.
        string Digits() => $"SUBSTR({text()}, 1 + (SUBSTR({text()}, 1, 1) IN ('+', '-')))";
        if (integer)
            return $"(CASE WHEN LENGTH({Digits()}) BETWEEN 1 AND 10 AND {Digits()} NOT GLOB '*[^0-9]*' " +
                $"AND CAST({text()} AS INTEGER) BETWEEN -2147483648 AND 2147483647 THEN CAST({text()} AS INTEGER) END)";
        return $"(CASE WHEN {Digits()} GLOB '[0-9]*' AND {Digits()} NOT GLOB '*[^0-9.]*' " +
            $"AND {Digits()} NOT GLOB '*.*.*' AND {Digits()} NOT GLOB '*.' " +
            $"AND INSTR({Digits()} || '.', '.') <= 19 " +
            $"AND (INSTR({Digits()}, '.') = 0 OR LENGTH({Digits()}) - INSTR({Digits()}, '.') <= 10) " +
            $"THEN CAST({text()} AS NUMERIC) END)";
    }

    private string ParseTemporal(Func<string> text, ScalarType target)
    {
        if (target == ScalarType.Time && engine is QueryEngine.Oracle or QueryEngine.Databricks)
            throw Unsupported(ScalarType.Text, target);
        var type = target switch
        {
            ScalarType.Date => "DATE",
            ScalarType.Time => "TIME",
            _ when engine == QueryEngine.SqlServer => "DATETIME2",
            _ when engine == QueryEngine.Databricks => "TIMESTAMP_NTZ",
            _ => "TIMESTAMP",
        };
        const string date = "[0-9]{4}-(0[1-9]|1[0-2])-(0[1-9]|[12][0-9]|3[01])";
        const string time = "([01][0-9]|2[0-3]):[0-5][0-9]:[0-5][0-9]";
        var pattern = "^" + (target == ScalarType.Date ? date : target == ScalarType.Time ? time : date + "T" + time) + "$";
        switch (engine)
        {
            case QueryEngine.SqlServer:
                return $"TRY_CONVERT({type}, NULLIF({text()}, ''), 126)";
            case QueryEngine.PostgreSql:
                // PostgreSQL 14 and 15 have no pg_input_is_valid. Validate the month first
                // and compare the day with the end of that month before attempting a cast.
                if (target == ScalarType.Time)
                    return $"(CASE WHEN {text()} ~ '{pattern}' THEN CAST({text()} AS TIME) END)";
                return $"(CASE WHEN {text()} ~ '{pattern}' AND LEFT({text()}, 4) <> '0000' THEN " +
                    $"CASE WHEN CAST(SUBSTR({text()}, 9, 2) AS INT) <= EXTRACT(DAY FROM " +
                    $"(CAST(LEFT({text()}, 7) || '-01' AS DATE) + INTERVAL '1 month - 1 day')) " +
                    $"THEN CAST({text()} AS {type}) END END)";
            case QueryEngine.Oracle:
                return target == ScalarType.Date
                    ? $"TO_DATE({text()} DEFAULT NULL ON CONVERSION ERROR, 'FXYYYY-MM-DD')"
                    : $"TO_TIMESTAMP({text()} DEFAULT NULL ON CONVERSION ERROR, 'FXYYYY-MM-DD\"T\"HH24:MI:SS')";
            case QueryEngine.Sqlite:
                var format = target == ScalarType.Date ? "%Y-%m-%d" : target == ScalarType.Time ? "%H:%M:%S" : "%Y-%m-%dT%H:%M:%S";
                return $"(CASE WHEN STRFTIME('{format}', {text()}, '+0 days') = {text()} THEN {text()} END)";
            case QueryEngine.MySql:
                if (target == ScalarType.Time)
                    return $"(CASE WHEN REGEXP_LIKE({text()}, '{pattern}') THEN CAST({text()} AS TIME) END)";
                var sqlType = target == ScalarType.Date ? "DATE" : "DATETIME";
                return $"(CASE WHEN REGEXP_LIKE({text()}, '{pattern}') THEN CASE WHEN SUBSTRING({text()}, 9, 2) " +
                    $"BETWEEN '01' AND DAY(LAST_DAY(CONCAT(LEFT({text()}, 7), '-01'))) THEN CAST({text()} AS {sqlType}) END END)";
            case QueryEngine.DuckDb:
                return $"(CASE WHEN regexp_full_match({text()}, '{pattern}') THEN TRY_CAST({text()} AS {type}) END)";
            case QueryEngine.Databricks:
                return $"(CASE WHEN {text()} RLIKE '{pattern}' THEN TRY_CAST({text()} AS {type}) END)";
            default:
                throw Unsupported(ScalarType.Text, target);
        }
    }
}
