# Provider implementation packages

Projects are grouped by family under `Providers/<Family>/`. For example:

```text
Providers/DuckDb/
├── DubUrl.Provider.DuckDb/
└── DubUrl.Provider.DuckDb.QA/
```

Each QA project uses the singular `DubUrl.Provider.<Database>.QA` name and namespace.
PostgreSQL-compatible QA projects share the `PostgreSql` folder; SingleStore QA shares
`MySql`. Analysis Services and Power BI QA projects are grouped under `Adomd`.
Shared build settings live in `Providers/Provider.Build.props`.

DubUrl keeps provider-neutral contracts and runtime behavior in the `DubUrl` package (`DubUrl.Core.dll`). Database-specific dialects, mappers, rewriters, type mappings, and discovery code live in the following packages:

| Package | Database families |
| --- | --- |
| `DubUrl.Provider.Access` | Microsoft Access |
| `DubUrl.Provider.Db2` | IBM Db2 |
| `DubUrl.Provider.Drill` | Apache Drill |
| `DubUrl.Provider.DuckDb` | DuckDB |
| `DubUrl.Provider.Excel` | Microsoft Excel |
| `DubUrl.Provider.FirebirdSql` | Firebird SQL |
| `DubUrl.Provider.MySql` | MySQL, MariaDB, SingleStore |
| `DubUrl.Provider.Odbc` | Shared ODBC mapping, discovery, options, and ODBC adapters for the supported families |
| `DubUrl.Provider.Oracle` | Oracle Database |
| `DubUrl.Provider.PostgreSql` | PostgreSQL, CockroachDB, CrateDB, QuestDB, Timescale |
| `DubUrl.Provider.Snowflake` | Snowflake |
| `DubUrl.Provider.Sqlite` | SQLite |
| `DubUrl.Provider.SqlServer` | Microsoft SQL Server |
| `DubUrl.Provider.Teradata` | Teradata |
| `DubUrl.Provider.Text` | Delimited text files through ODBC |
| `DubUrl.Provider.Trino` | Trino |
| `DubUrl.Provider.Hive` | Apache Hive |

Shared family packages depend on `DubUrl`. For most families, install the concrete ADO.NET driver
alongside the provider package, such as `DubUrl.Provider.PostgreSql` and `Npgsql`.
`DubUrl.Provider.SqlServer` brings in `DubUrl.Provider.SqlServer.SqlClient.BulkCopy`,
`DubUrl.BulkCopy`, and `Microsoft.Data.SqlClient` for native bulk copy.
Core discovers provider attributes and the driver factory automatically.
Alternatively, provider archives carry the family implementation and selected driver together, with
an implementation-anchored `.deps.json` and local `provider-pack.json` definition. There are no empty
binding DLLs or per-driver binding NuGet packages.
The all-provider aggregate and the `DubUrl.Core` NuGet package are removed. The physical Core project,
`DubUrl.Core.dll`, and existing namespaces keep their names; its NuGet package is `DubUrl`.

Provider and connector project-reference dependencies are packed with a lower bound equal to their release version and an exclusive `1.0.0` upper bound. This keeps the modular packages on the compatible 0.x API line.

Provider-specific rewriting source files are physically owned by each package under
`Rewriting`, including their nested token mappers. PostgreSQL and
MySQL derivatives stay with their database family; ODBC adapters stay in
`DubUrl.Provider.Odbc`. The shared rewriter, token-mapping contracts, specificators,
and URL model remain in `DubUrl.Core`. Assembly identities remain unchanged; provider
namespaces now start with their owning project name.

Provider rewriting fixtures live under each package's `Tests/Rewriting`
directory. Production projects exclude `Tests/**/*.cs`; `DubUrl.Core.Testing` includes
these fixtures explicitly so the shared test runner and provider registrations are
preserved. Shared rewriting and cross-provider boundary tests remain central.

Database declarations, branding attributes, native mappers, and ODBC mappers are physically
owned under each provider's Metadata and Mapping directories. Provider-specific mapping fixtures live
under Tests/Mapping and are included by the shared DubUrl.Core.Testing runner. Core retains
only reusable mapping contracts and catalog infrastructure; connector modules select
the concrete driver and register these implementations.

Concrete dialects, SQL renderers, type/function mappings, database-specific formatters
and casters, and driver discovery sources also live in their owning provider projects.
DuckDB reserved-keyword resources live under Sql/Formatting and use the provider's
namespace in the DuckDb assembly. Shared ANSI components and locator contracts stay
in Core. Provider fixtures under Tests/Sql and Tests/Drivers/Discovery continue to
use the shared test runner.

See [namespace conventions and migration](NAMESPACES.md) for the complete layout,
including Schema.Generation, the reserved Schema.Discovery area, and ODBC's
Drivers.Discovery. Public provider namespaces change and consumers must recompile.

The isolated consumer `DubUrl.Provider.Testing` exercises PostgreSQL registration
with explicit family references and without friend access. The tests enforce source ownership, execute a
bound parameter through a fake driver, and reuse PostgreSQL behavior with a different
connector registration. See the provider modules documentation for setup and the
distinction between independent registration and official publication inventories.

DuckDB ADBC URL mappings belong to the DuckDB family package and use the optional
`DubUrl.Adbc` ADO.NET adapter. Register the adapter under
`DubUrl.Provider.DuckDb.Adbc` before building a registry, or install the
`DubUrl.Provider.DuckDb.Adbc` package / `duckdb-adbc` connector for automatic
factory and installed-driver discovery. Native libraries remain caller-installed. Core contains only
the shared ADBC locator contract and compound-scheme normalization.

## Table operations

DubUrl Core supplies the shared SQL for `SelectAll()` and the zero-row `Exists()` probe.
Provider dialects qualify the target and supply the bounded query for `HasRows()`,
the aggregate for `CountRows()`, and native `Truncate()` where available.
`CountRows()` uses the worksheet's bounded count for Excel. General Access and
Text counts and older Firebird versions with a narrow aggregate are unsupported.

A successful `Truncate()` preserves the table and empties it using the database's
native behavior. Storage, identity, and transaction semantics follow the selected engine.

- PostgreSQL and TimescaleDB continue identities and use `RESTRICT`. Native
  inheritance, table partition, and hypertable chunk behavior applies.
- SQL Server resets the identity counter. SQL Server supports rollback in an
  explicit transaction. Some SQL Server platform variants restrict transaction use.
- MySQL and MariaDB implicitly commit and reset the auto-increment counter.
  Refer to SingleStore's native `TRUNCATE` behavior when using that provider.
- Db2 uses `IMMEDIATE`. Oracle's native truncation is irreversible in a transaction.
- DuckDB implements its native `TRUNCATE` statement as an unfiltered delete.
- Hive, Spark, and Databricks apply catalog and table-type restrictions. Trino
  requires support from the target catalog's connector.
- SQLite, Firebird, CrateDB, Drill, Teradata, Access, Excel, and Text do not expose
  `Truncate()` through this API.

Provider references include [PostgreSQL](https://www.postgresql.org/docs/current/sql-truncate.html),
[SQL Server](https://learn.microsoft.com/en-us/sql/t-sql/statements/truncate-table-transact-sql),
[MySQL](https://dev.mysql.com/doc/refman/8.4/en/truncate-table.html),
[MariaDB](https://mariadb.com/docs/server/reference/sql-statements/table-statements/truncate-table),
[SingleStore](https://docs.singlestore.com/db/v9.0/reference/sql-reference/data-definition-language-ddl/truncate/),
[Db2](https://www.ibm.com/docs/en/db2/11.5.x?topic=statements-truncate),
[Oracle](https://docs.oracle.com/en/database/oracle/oracle-database/19/sqlrf/TRUNCATE-TABLE.html),
[DuckDB](https://duckdb.org/docs/lts/sql/statements/delete), and
[Trino](https://trino.io/docs/current/language/sql-support.html).

## SQL template predicates

A predicate is enabled only when its dialect renders the portable contract. Unknown
or disabled predicates fail during template rendering. The selected connector
still determines parameter markers and ordering.

`NullSafeEquals` uses native null-safe operators for PostgreSQL, TimescaleDB,
CockroachDB, DuckDB, Firebird, Snowflake, Trino, MySQL, MariaDB, SingleStore,
Spark, Databricks, and Hive. SQLite uses `IS`. SQL Server uses its native
operator when configured for SQL Server 2022 or later. The portable guarded
comparison is used otherwise, including for Db2, Drill, Oracle, CrateDB,
QuestDB, Teradata, Access, Excel, and delimited text. Operands must be comparable
on the route in use. ADOMD languages do not use this SQL template contract.

`JsonPathExists` supports bound paths on PostgreSQL, TimescaleDB, supported
CockroachDB versions with JSONPath, MySQL, MariaDB, SQLite with JSON functions,
DuckDB, Snowflake VARIANT, and SQL Server 2022 or Azure SQL with
`JSON_PATH_EXISTS`. Use JSON-compatible columns, `jsonb` for PostgreSQL-family
engines, and semi-structured VARIANT for Snowflake. Snowflake's root path is an
SQL NULL check. PostgreSQL-family paths use strict traversal with absent items
treated as missing. Invalid documents can still raise engine errors.

Other dialects report unsupported. Some require a path literal or a different
JSON storage model. Runtime paths use bound parameters on the enabled dialects.

`WithinLast` accepts an explicit anchor, a nonnegative whole count, and a
`SqlTimeUnit` of Seconds, Minutes, Hours, Days, Months, or Years. Where supported,
providers use native arithmetic for seconds, minutes, and hours. Days are 24 hours.
Months and years use the UTC calendar and clamp to the last valid day of the target
month. All providers bind both UTC endpoints for days, months, and years.
Timestamp columns must contain UTC instants or UTC-normalized civil timestamps.
For a zone-less timestamp, configure the provider's session and storage convention
for UTC. SQLite uses lexically ordered UTC TEXT with
`yyyy-MM-dd HH:mm:ss.fffffff` for both the stored values and bounds.
Access, CrateDB, Drill, Excel, Hive, Spark, and Teradata use client-computed UTC
bounds. Those routes require a timestamp type comparable to the connector's
bound datetime values. Delimited text and ADOMD do not enable this helper.

`LikeIgnoreCase` uses each supported dialect's native matching or lowercase
functions. PostgreSQL, TimescaleDB, CockroachDB, DuckDB, Snowflake, Spark, and
Databricks use ILIKE. Db2, Firebird, Oracle, Teradata, and Trino use LOWER and
LIKE. SQL Server uses `Latin1_General_100_CI_AS` and quotes bracket wildcards.
MySQL and MariaDB use Unicode lowercase with the `utf8mb4_bin` collation.
SingleStore translates the portable escape character to its backslash LIKE syntax.
SQLite uses the standard ASCII-insensitive LIKE configuration. Locale, Unicode
case-folding, collations, and the handling of empty strings follow the engine.
The other dialects currently report unsupported.
