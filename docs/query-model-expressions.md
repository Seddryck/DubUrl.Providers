# Portable QueryModel expressions

The SQL Server, PostgreSQL, SQLite, DuckDB, MySQL, Databricks and Oracle dialects implement IQueryExpressionDialect. The tests in [QueryModelContract](../QA/DubUrl.Provider.QA/Query/QueryModelContract.cs) build the same trees for each engine. They need no Expressif package. Run a provider's QA project with the TestCategory=QueryModel filter after configuring its normal live connection.

All seven preserve parentheses, use fractional division and return null for a zero divisor. Precision and overflow follow the engine type. SQLite uses REAL for division. Microsoft.Data.Sqlite binds decimals as text. The SQLite renderer wraps decimal placeholders in CAST(... AS NUMERIC) so comparisons with computed values use numeric ordering. Bind a string with its actual size or an inferred template size. A zero parameter size can truncate it in SQLite.

Text matching uses literal substring operations. It does not interpret %, _, !, quotes or brackets as SQL patterns. Ignore-case comparisons fold both operands using the database's LOWER. Use ASCII for identical casing behavior across all engines. Trimming covers spaces, tabs and line breaks. Length includes trailing spaces. SQL Server uses a sentinel with LEN and MySQL uses CHAR_LENGTH. Unicode counting follows the column's character model. Oracle represents empty strings as null.

The live contract checks the length of one supplementary character followed by a space. The native length function determines whether the character uses one or two units. No dialect counts user-perceived grapheme clusters.

| Engine | Length behavior | Empty text |
|---|---|---|
| SQL Server | LEN with a sentinel includes trailing spaces. Supplementary-character collations count a surrogate pair once. Other collations count two units. | Zero length |
| PostgreSQL | LENGTH counts characters in the database encoding. | Zero length |
| SQLite | LENGTH counts Unicode code points up to the first embedded NUL. | Zero length |
| DuckDB | LENGTH counts Unicode code points. | Zero length |
| MySQL | CHAR_LENGTH counts characters. Use utf8mb4 for supplementary characters. | Zero length |
| Databricks | LENGTH counts characters in a string. | Zero length |
| Oracle | LENGTH follows the input character set. National character data can count two units for a surrogate pair. | Null |

## Conversions

| Input | Targets | Notes |
|---|---|---|
| Text | Integer, decimal, Boolean | Use signed digits, a period as decimal point, or true/false and 1/0. Invalid input returns null. Use up to 18 integral and 10 fractional digits and a 32-bit signed integer range. SQLite stores numeric values with dynamic precision. |
| Text | Date, time, date-time | Use ISO calendar dates, 24-hour times with seconds or a local date-time with a T separator. Unsupported time-only conversions throw before SQL is issued. |
| Integer | Text, decimal, Boolean | Zero is false. |
| Decimal | Integer, Boolean | Truncate toward zero inside the 32-bit range. Out-of-range integer results are null. |
| Boolean | Integer, text | Values become 1/0 or True/False. |
| Date-time | Date, time | Extract calendar or clock parts from the stored local clock. |

Date, time and local date-time extraction returns numeric components. Seconds exclude fractions. SQL Server can extract the local components of a datetimeoffset. The other dialects reject offset-aware extraction because the original offset is not guaranteed to survive storage. Oracle and Databricks reject the time-only type. MySQL uses its native TRIM before numeric conversion to avoid a fractional truncation in CAST of an ICU REGEXP_REPLACE result.

The QA suite checks projections and filters over inline rows. It covers binding order, nulls, invalid dates, grouping, zero denominators, literal wildcards, leap day, all six components at 23:59:58.900 on December 31, signed integer bounds and truncation in both directions. The SQL Server fixture also verifies that a local leap day survives a UTC date boundary. Dialects without an implementation fail explicitly.
