# DubUrl.Providers

Provider implementation packages, database-free unit tests, and real database QA for DubUrl.

[Connector packs](connectors/README.md) and their installation catalog are published on
[DubUrl.Providers Releases](https://github.com/Seddryck/DubUrl.Providers/releases).

The projects under Providers use released DubUrl Core and DubUrl.Schema packages. Use the following commands to build and test.

    dotnet build DubUrl.Providers.slnx
    dotnet test QA/DubUrl.Providers.Testing

The provider unit suite compiles the tests alongside their owning provider and runs without a database. Schema source-compatibility QA can opt into a local package with `./build/Initialize-SchemaQa.ps1 -SourceCommit <sha>` before building in the same PowerShell session.

For SQL Server, a table-level `Hierarchy` generates a unique `hierarchyid` column named `node_path` and keeps the declared primary key. With parent existence enforced, `parent_path` is a persisted computed column with a self-referencing foreign key. Insert the root using `hierarchyid::GetRoot()` before inserting its children. `SchemaScriptRenderer.PreflightHierarchies` reports `HierarchyId` and whether the foreign key will enforce parent existence.

The shared live fixtures are in QA/DubUrl.Provider.QA. Their four namespaces are Schema, Connection, BulkCopy, and Query under DubUrl.Providers.QA.Contracts. Concrete fixtures supply their real driver, SQL, and expected behavior. Engine regressions live in Specific subfolders.

[QueryModelContract](QA/DubUrl.Provider.QA/Query/QueryModelContract.cs) runs the same ten live tests for SQL Server, PostgreSQL, SQLite, DuckDB, MySQL, Databricks SQL and Oracle. Each fixture renders QueryModel expressions with the provider's dialect and executes them with its driver. Four rows in a statement-local CTE cover values below, at and above the threshold, plus NULL. The tests check projections, filters, negation, null-safe equality and parameter order.

Run the contract alone with the `QueryModel` category. For example, SQLite needs no server.

    dotnet test Providers/Sqlite/DubUrl.Provider.Sqlite.QA -c Release --filter "TestCategory=QueryModel"

Use the same filter with the other provider QA projects. SQL Server and MySQL accept `DUBURL_MSSQLSERVER_QA_URL` and `DUBURL_MYSQL_QA_URL` to override their local defaults for these tests. PostgreSQL and Oracle use their usual `DUBURL_POSTGRESQL_QA_URL` and `DUBURL_ORACLE_QA_URL` settings. Databricks uses the [warehouse fixture](Providers/Spark/DubUrl.Provider.Databricks.QA/infrastructure/README.md).

Run the embedded schema suites with:

    ./QA/Schema/run.ps1 -Database Sqlite
    ./QA/Schema/run.ps1 -Database DuckDb

The schema runner needs Python with defusedxml for TRX verification. PostgreSQL, SQL Server, Oracle, SingleStore, and MySQL also need Docker. Existing provider workflows under .github/workflows show the matching provisioning scripts and supported platforms.

Schema QA verifies each required shared scenario passed exactly once. See QA/Schema/README.md for capability expectations and runner details.

Every active provider QA job requires a passing live connection lifecycle, customer query, schema discovery capability check, and bulk-copy capability check. Native bulk-copy adapters also inherit the live row and null round trip. Schema providers continue to run the seven full schema suites with the mandatory scenario manifest.

ADOMD live QA is owned by DubUrl.Adomd. The named SSAS checks call its reusable workflows with the provider candidate, and Power BI Desktop remains manual. Dedicated BulkCopy tests are owned by DubUrl.BulkCopy and run against the provider candidate; database-specific engines and their live QA remain here.
The required Apache Drill QA check builds the provider and validates its manifest. Live ODBC QA requires an authenticated driver distribution and is excluded on public runners.

The on-demand [Databricks Free Edition](Providers/Spark/DubUrl.Provider.Databricks.QA/infrastructure/README.md) and [Apache Spark](Providers/Spark/DubUrl.Provider.Spark.QA/infrastructure/README.md) ODBC fixtures check connectivity, DDL, and table metadata using the [Spark SQL and Databricks SQL dialects](Providers/Spark/README.md).

The [Quixote ADBC provider](Providers/Quixote/README.md) supports embedded queries, catalog discovery and bounded Arrow and reader ingestion on an open native session. The live QA workflow pins Quixote 0.5.1.

The [Arrow Flight SQL ADBC provider](Providers/FlightSql/README.md) supports remote Flight SQL endpoints through Apache's Go driver. The live QA workflow uses a pinned GizmoSQL container with plaintext and verified TLS fixtures.

The published [DubUrl.ProviderTesting 0.60.0 package](https://www.nuget.org/packages/DubUrl.ProviderTesting/0.60.0) remains available for compatibility. The internal DubUrl.Provider.QA project is not published.

## DuckDB Arrow bulk copy

Install the `duckdb-adbc` connector with a compatible native DuckDB ADBC library (qualified against DuckDB.NET.Bindings.Full 1.5.6). The Arrow ingestion provider uses the connector's installed-driver discovery, including `ADBC_DRIVER_PATH`. Check support with `ConnectionUrl.TryGetCapability<ArrowBulkCopyCapability>` from `DubUrl.Adbc` (0.87.0 or later).

```csharp
using DubUrl;
using DubUrl.Adbc;

var destination = new ConnectionUrl("adbc+duckdb:///warehouse.duckdb");
if (destination.TryGetCapability<ArrowBulkCopyCapability>(out _))
    await destination.BulkCopyArrowAsync("orders", sourceStream, schemaName: "sales",
        columnMapping: new Dictionary<string, string> { ["source_id"] = "id" },
        cancellationToken: cancellationToken);
```

The native driver spike in `DuckdbAdbcTests.NativeDriver_BindsArrowStreamForBulkIngestion` exercises ADBC `BindStream` and `BulkIngest`. The adapter consumes batches sequentially using `Bind` and the Arrow C data interface. It projects Arrow arrays for explicit mappings and stages them natively in one DuckDB transaction before inserting into the existing destination table. No managed row objects are created. Cancellation is cooperative at connection acquisition, batch reads, and native statement boundaries. Any failure before commit rolls back the transaction. Dispose the source stream after the task completes.

The initial type coverage is matching Arrow signed and unsigned integers, float, double, boolean, string, and binary fields. Other mapped types, missing source or destination columns, ambiguous or duplicate column names, and mismatched types raise `NotSupportedException` before destination rows are written. A null mapping uses matching names. Explicit mappings may select a subset of source fields.

| Connector | Arrow ingestion |
| --- | --- |
| `duckdb-adbc` | Available with a compatible native ADBC driver. |
| `duckdb-native` | The DuckDB.NET 1.5.6 managed ingestion surface is the row appender. Use the existing `IDataReader` bulk-copy capability. |
| `duckdb-odbc` | The ODBC driver exposes no Arrow ingestion interface. |

The Core Arrow extension reports unsupported connector capabilities when invoked on an unavailable variant. The native row-based bulk-copy adapter is available independently.

## Databricks OAuth over ODBC

Supply a current OAuth access token from your application when opening a connection with the registered **Databricks ODBC Driver**.

```csharp
using DubUrl;
using DubUrl.Provider.Odbc.Authentication;

var warehouse = new ConnectionUrl(
    "odbc+databricks://workspace.example.com/warehouse/123/main/reporting")
    .WithAuthentication(DatabricksAuthentication.OAuthAccessToken(accessToken));
await using var connection = await warehouse.OpenAsync();
```

DubUrl configures HTTPS and OAuth token pass-through. Keep the token in the authentication strategy and treat the native ODBC connection string as sensitive. [Databricks OAuth token pass-through](https://docs.databricks.com/aws/en/integrations/odbc/authentication#oauth-20-tokens)

## Apache Hive over ODBC

Install the `hive-odbc` connector and register the **Cloudera ODBC Driver for Apache Hive** with your ODBC driver manager under that name. On Linux, unixODBC and `odbcinst` are required. The driver must match the application's architecture. NuGet applications can reference `DubUrl.Provider.Odbc` and `System.Data.Odbc`.

```text
odbc+hive://hive.example.com/analytics?AuthMech=2&ThriftTransport=1
```

The URL uses port `10000` by default and maps `analytics` to the driver's `Schema` setting. Match the authentication, Thrift transport, and TLS settings to your server. For a differently registered driver name, set `Driver` in the URL query. The route generates HiveQL identifiers with backticks. It targets HiveServer2. Use `odbc+spark://` with the Spark ODBC driver for Spark SQL Thrift Server. See the [Cloudera driver guide](https://docs.cloudera.com/application-resources/latest/connectors/hive-odbc/2-9-0.html) and the [Hive ODBC QA fixture](Providers/Hive/DubUrl.Provider.Hive.QA/infrastructure/README.md).

The explicit Hive transport schemes use the same URL layout as the Spark transport schemes.

| Scheme | Thrift transport | TLS | Default port |
| --- | --- | --- | --- |
| `odbc+hive+http` | HTTP | Off | 10001 |
| `odbc+hive+https` | HTTP | On | 10001 |
| `odbc+hive+tcp` | TCP | Off | 10000 |
| `odbc+hive+tcps` | TCP | On | 10000 |

HTTP and HTTPS default to `/cliservice`. Supply a custom endpoint as the URL path, optionally followed by `/schema/<name>` to select the Hive database. A final `/schema/<name>` is reserved for database selection. TCP and TCPS accept only the optional schema suffix. Use `sasl=0` for raw binary Thrift or `sasl=1` for SASL, or leave it unset to use a compatible `ThriftTransport` option or the driver default. The explicit schemes reject contradictory transport, TLS, and path settings.

```text
odbc+hive+https://hive.example.com/schema/analytics
odbc+hive+tcps://hive.example.com/schema/analytics?sasl=1
```

HiveServer2 4.0.1 is verified over all four transports with Cloudera Hive ODBC 2.10.1.1001. Match `AuthMech` to the endpoint and configure certificate trust for TLS. [Hive transport QA](Providers/Hive/DubUrl.Provider.Hive.QA/infrastructure/README.md#transport-coverage)

## Structured schema columns

Schema rendering uses the column's explicit `StructuredStorage`. The following table describes SQL representation, database enforcement, and catalog recovery independently.

| Provider and descriptor | Representation | Database enforcement | Catalog recovery |
| --- | --- | --- | --- |
| DuckDB `JsonType` with `Json` | `JSON` | JSON syntax | JSON storage and arbitrary JSON shape |
| PostgreSQL `JsonType` with `Json` | `JSONB` | JSON syntax | JSONB as arbitrary JSON. Existing `json` native hints are retained. |
| MySQL 8+ `JsonType` with `Json`, qualified with `WithInnoDbDefaults` | `JSON` | JSON syntax | JSON storage and arbitrary JSON shape |
| DuckDB `JsonType` with `JsonText` | `VARCHAR` | Text storage | Ordinary text column |
| SQL Server `JsonType` with `JsonText` | `NVARCHAR(MAX)` | Unicode text storage | Ordinary text column |
| SQL Server 2025+ `JsonType` with `Json`, qualified with `WithServerVersion` | `JSON` | JSON syntax with an object or array at the top level | Native JSON storage |
| SQL Server 2025+ native `VectorType`, qualified with `WithServerVersion` | `VECTOR(dimensions)` | Fixed dimensions and 32-bit floating-point components | Dimensions and component type from the catalog |
| Oracle 21c+ `JsonType` with `Json` and `COMPATIBLE` at least 20 | `JSON` | JSON syntax, including top-level scalars | Native JSON storage. JSON type modifiers produce an incomplete discovery diagnostic. |
| Oracle 23.4+ native `VectorType` with `COMPATIBLE` at least 23.4 | `VECTOR(dimensions, format)` | Fixed dimensions and non-null components in `INT8`, `FLOAT32`, or `FLOAT64` | Fixed dense vectors when the catalog exposes their declaration |
| Oracle native `ArrayType` and `StructType`, bound with `WithVarrayType` or `WithObjectType` | Named `VARRAY(capacity) OF ...` and `OBJECT (...)` types | Ordered arrays with a fixed maximum capacity and nullable elements, and ordered nullable object attributes | Named collection and object attributes from the Oracle dictionary |
| DuckDB native `ArrayType`, `MapType`, and `StructType` | `type[]`, `MAP(key, value)`, and `STRUCT(...)` | Element types, struct fields, and non-null, unique map keys. List items, map values, and struct fields can be NULL. | Supported recursive shapes and field names |
| DuckDB native `VectorType` | Fixed-size numeric `type[n]` with a `list_count` check | Fixed dimensions and non-null components, up to 100,000 dimensions | Numeric fixed arrays with the generated component check |
| PostgreSQL and TimescaleDB native `ArrayType` | `type[]` with an `array_ndims` check | One dimension for nonempty arrays. Elements can be NULL. | The catalog must expose a validated rank check for complete discovery |
| PostgreSQL native `StructType`, bound with `WithCompositeType` | Schema-qualified composite from `CREATE TYPE ... AS (...)` | Ordered, typed nullable fields | Standalone composite attributes in catalog order, including supported nested composites |
| SingleStore `JsonType` with `Json` | `JSON COLLATE utf8mb4_bin` | JSON syntax, including top-level scalars | Native JSON storage and arbitrary JSON shape |
| SingleStore 8.5+ native `VectorType`, qualified with `WithServerVersion` | `VECTOR(dimensions, element)` | Fixed dimensions and numeric components | Dimensions and component type from the catalog |
| MariaDB 10.5.10+ `JsonType` with `JsonText`, qualified with `WithMariaDbDefaults` | `JSON` alias for `LONGTEXT` | JSON syntax via the column's `JSON_VALID` check. Object shape is advisory. | Canonical column validation identifies JSON text |
| MariaDB 11.7.1+ native `VectorType`, qualified with `WithMariaDbDefaults` | `VECTOR(dimensions)` | Fixed dimensions and float32 components, up to 16,383 | Dimensions from the catalog |
| SQLite 3.38+ `JsonType` with `JsonText`, qualified with `WithServerVersion` | `TEXT` with a storage-class and `json_valid` check | RFC 8259 JSON text, with optional advisory shape | Renderer’s inline check in `sqlite_schema` |
| SQLite 3.45+ `JsonType` with `Binary`, qualified with `WithServerVersion` | `BLOB` with a storage-class and `json_valid(value, 8)` check | SQLite’s strictly validated JSONB representation | Renderer’s inline check in `sqlite_schema` |
| CockroachDB `JsonType` with `Json`, native `ArrayType`, and native `VectorType` | `JSONB`, `type[]`, `VECTOR(dimensions)` | JSON syntax, one-dimensional scalar arrays with nullable elements, and fixed float32 vectors | SQL declarations from `information_schema.columns` |
| CrateDB native `ArrayType`, `StructType`, and `VectorType` | `ARRAY(type)`, `OBJECT(STRICT) AS (...)`, `FLOAT_VECTOR(dimensions)` | Typed nested arrays, strict object fields, and fixed float32 vectors | Column types, object paths and policies, and vector dimensions |
| QuestDB 9.0+ native `ArrayType` | `DOUBLE[]` | One-dimensional nullable arrays and nullable double elements | Native declarations from `SHOW COLUMNS` |
| Snowflake standard tables with `JsonType` and `Json` | `VARIANT` | Semi-structured storage. The caller supplies the JSON codec and validates the object shape. | VARIANT as arbitrary JSON storage |
| Snowflake standard tables with native `ArrayType`, `MapType`, and `StructType` | Typed `ARRAY`, `MAP`, and `OBJECT` | Nested types, field order, and declared nested nullability. Map keys use text or supported integral types. | Full declarations from `DESCRIBE TABLE` where representable |
| Snowflake standard tables with native `VectorType` | `VECTOR(INT\|FLOAT, dimensions)` | Fixed dimensions and signed int32 or float32 components | Dimensions and component type from the catalog |

An optional JSON object shape describes the caller's data. Native JSON columns validate syntax within the engine's supported JSON values. The caller supplies any value codec. DuckDB native collections support reversible scalar leaves and unshaped nested JSON. Their DDL rejects required nested values and duplicate struct names under DuckDB's case-insensitive comparison. SingleStore qualifies signed integer and floating-point components up to 16,384 dimensions. SQL Server qualifies up to 1,998 single-precision vector dimensions.

DuckDB vectors support signed and unsigned 8-, 16-, 32-, and 64-bit integers and float32 or float64 components. The `ARRAY` type fixes the dimensions. The column check counts non-null components, so a nullable vector column can still store SQL NULL. Bare fixed arrays and nested vectors are outside the supported discovery shape.

PostgreSQL and TimescaleDB arrays support Boolean, signed 16-, 32-, and 64-bit integers, float32 and float64, text, binary, UUID, date, and unshaped JSONB elements. Bare rank-one declarations produce incomplete discovery because PostgreSQL accepts higher-rank values in those columns. Multidimensional declarations, non-default collations, domains, and unsupported element types or modifiers also produce incomplete discovery. TimescaleDB discovery reads the hypertable's column definitions and excludes the extension's default internal schemas. Hypertable partitioning is outside schema rendering.

For the opt-in PostgreSQL and TimescaleDB live tests in `PostgreSqlArrayLiveTests`, set `DUBURL_POSTGRES_ARRAY_QA_URL` or `DUBURL_TIMESCALE_ARRAY_QA_URL` to the corresponding disposable database and select the individual test by its fully qualified name.

Bind each PostgreSQL struct shape to a schema-qualified name with `PgsqlDialect.WithCompositeType(name, shape)`. Register nested composites first. Use `RenderCompositeTypeDefinitions()` to provision new types before executing the table plan. An existing matching type needs only the binding. The table planner reuses that name across columns. Discovery recovers the portable shape, and the raw metadata exposes the qualified name on `MetadataColumn.NativeType` for rebinding. Supported attributes use the same scalar leaves as PostgreSQL arrays, unshaped JSONB, or another bound composite. Required fields, domains, table row types, and unsupported type modifiers are outside this mapping. The opt-in tests in `PostgreSqlCompositeLiveTests` use `DUBURL_POSTGRES_COMPOSITE_QA_CONNECTION_STRING`.

For Oracle, use `WithServerVersion(serverVersion, compatibilityVersion)` when the database's `COMPATIBLE` setting differs from the server release. The one-argument overload assumes they match. Oracle qualifies fixed dense vectors up to 65,535 dimensions. Flexible dimensions or formats, sparse storage, and binary vectors produce incomplete discovery diagnostics.

Bind each Oracle shape to one schema-qualified type name. Use `WithVarrayType(name, shape, capacity)` for ordered arrays and `WithObjectType(name, shape)` for structs. Register dependencies first and execute `RenderNamedTypeDefinitions()` before the table plan when provisioning new types. Existing matching types need only the binding. Supported members include signed 16-, 32-, and 64-bit integers using scale-zero `NUMBER`, float32, float64, `VARCHAR2(4000 BYTE)` text, Oracle `DATE` as `DbType.DateTime`, and other bound named types. Raw column metadata carries the qualified name and a top-level VARRAY's capacity in `Length` for rebinding. Nested tables are unordered, and PL/SQL associative arrays are outside SQL column mapping. The discovery reader reports unsupported named types and attributes as incomplete, including VARRAY declarations with required elements.

SingleStore discovers native JSON from the catalog's column type. SingleStore's procedural `ARRAY` and `RECORD` types are unavailable as table column types. JSON can carry arrays and objects with application-defined structure.

MariaDB discovery treats `LONGTEXT COLLATE utf8mb4_bin` as JSON text when the catalog also shows the matching column-level `JSON_VALID` check. The `JSON` alias recreates that check during rendering. MariaDB has no native array, map, or struct column mapping. Set `DUBURL_MARIADB_STRUCTURED_QA_CONNECTION_STRING` to a disposable MariaDB 11.7.1+ database to run the focused round-trip test:

    dotnet test QA/DubUrl.Providers.Testing -f net10.0 --filter "FullyQualifiedName=DubUrl.Provider.MySql.Tests.Schema.MariaDbStructuredTypeLiveTests.JsonTextAndVectorRoundTrip"

Use each engine’s `WithServerVersion` to qualify CockroachDB vectors (24.2+, up to 16,000 dimensions), CrateDB vectors (5.5+, up to 2,048 dimensions), and QuestDB arrays (9.0+). Catalog discovery covers tables and columns on these routes. CrateDB supports nullable object fields and nullable array elements. CrateDB text arrays are outside discovery because the catalog also reports bounded character arrays as `text_array`. QuestDB higher-rank arrays produce incomplete discovery because the column model has no rectangular tensor type.

Use a SQLite build with JSON functions enabled. Callers can write JSONB using `jsonb(?1)` and read it as JSON text using `json(column)`. Discovery distinguishes the renderer’s validated forms from ordinary `TEXT` and `BLOB`, and reports bare `JSON` and `JSONB` declarations as incomplete. Native array, map, struct, and vector column shapes are outside SQLite’s structured mappings.

For the three opt-in round-trip tests, set `DUBURL_COCKROACH_STRUCTURED_QA_CONNECTION_STRING`, `DUBURL_CRATE_STRUCTURED_QA_CONNECTION_STRING`, or `DUBURL_QUEST_STRUCTURED_QA_CONNECTION_STRING` for the corresponding disposable engine. Use QuestDB’s Npgsql `Server Compatibility Mode=NoTypeLoading`. Select the individual test by its fully qualified name in `PgCompatibleStructuredLiveTests`.

Snowflake collection leaves support Boolean, text, date, double, and signed 16-, 32-, and 64-bit integers. Integral leaves use scale-zero `NUMBER` with declared precision. Vectors are supported as top-level columns up to 4,096 dimensions. Snowflake discovery covers standard tables, columns, and comments in the current database or the databases selected by the caller. Bare semi-structured arrays and objects, unsupported leaf declarations, and unavailable type details produce incomplete discovery diagnostics.

Set `DUBURL_SNOWFLAKE_QA_CONNECTION_STRING` to a disposable Snowflake schema to run the opt-in round-trip test:

    dotnet test QA/DubUrl.Providers.Testing -f net10.0 --filter "FullyQualifiedName=DubUrl.Provider.Snowflake.Tests.Schema.SnowflakeStructuredTypeLiveTests.AllFiveShapesRoundTrip"

Use `SchemaInspector` with the registered provider reader to recover structured descriptors. Recognized types outside the model, such as DuckDB fixed arrays without a recognized component check or SingleStore vectors with unrepresentable component types, produce an incomplete discovery diagnostic. Legacy scalar columns and native type hints retain their rendering path.

### Snowflake table annotations

Snowflake table annotations preserve directly assigned user-defined tags with a single string value. Use the fully qualified tag name as the annotation key, for example `GOVERNANCE.TAGS.DATA_OWNER` or `GOVERNANCE."Sales.Tags"."Data Owner"`. Discovery requires a role that can see the table in Information Schema. Tags with multiple values produce an incomplete discovery diagnostic.

Generated scripts apply tags after creating the table. Provision the referenced tag definitions in the target account before deployment. The deployment role needs the relevant database and schema privileges plus either account-level `APPLY TAG` or `APPLY` on each tag and `OWNERSHIP` on the table. If Snowflake rejects an assignment, for example because a tag is missing or a value is disallowed, schema deployment stops at the tag command and reports the provider error and failing command.

To verify the live round trip, set `DUBURL_SNOWFLAKE_QA_CONNECTION_STRING` to a disposable schema and use a role that can also create and drop the test tags.

    dotnet test QA/DubUrl.Providers.Testing -f net10.0 --filter "FullyQualifiedName=DubUrl.Provider.Snowflake.Tests.Schema.SnowflakeAnnotationTests.RoundTripsDirectTagsAndExcludesColumnTags"
