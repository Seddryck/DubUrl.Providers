# Quixote ADBC

Install the `quixote-adbc` connector or reference `DubUrl.Provider.Quixote.Adbc`.
A compatible native driver must be installed separately, matching the process architecture.
Quixote 0.5.1 exports `AdbcDriverInit`. The provider uses the shared
`AdbcDriverDiscovery` API to find `quixote.toml`, the native driver in
`ADBC_DRIVER_PATH`, or the standard operating-system driver registration and
library search locations. See the [Quixote project](https://github.com/kenn-io/quixote)
and its [ADBC installer](https://github.com/kenn-io/quixote/blob/v0.5.1/python/quixote/adbc.py).

The pinned [0.5.1 release](https://pypi.org/project/quixote-engine/0.5.1/#files)
provides native driver wheels for the following platforms.

| Platform | Architecture | Driver library |
| --- | --- | --- |
| Windows | x64 | `quixote_adbc.dll` |
| Linux (glibc 2.27+) | x64 | `libquixote_adbc.so` |
| macOS 15+ | arm64 | `libquixote_adbc.dylib` |

With Python 3.11–3.14, install and register the published driver:

```sh
python -m pip install quixote-engine==0.5.1
python -m quixote.adbc install
```

The Windows x64 native query tests were run using this release.

```csharp
using DubUrl;
using DubUrl.Adbc;

var url = "adbc+quixote://";
long result = new DatabaseUrl(url).ReadScalar<long>("SELECT CAST(42 AS BIGINT)");
using var connection = new ConnectionUrl(url).Open();
using var session = new AdbcConnectionUrl(url).Open();
```

The reversed `quixote+adbc://` scheme is equivalent. The database is embedded
in memory. A new connection or session owns its database instance. Host, port,
credentials, file paths and catalog selection are unsupported.

Optional query parameters map directly to native initialization options:

| Option | Value |
| --- | --- |
| `quixote.cpu_threads` | Positive integer thread count |
| `quixote.io_threads` | Positive integer thread count |
| `quixote.memory_limit` | Positive integer bytes |
| `quixote.query_memory_limit` | Positive integer bytes |

For example, `adbc+quixote://?quixote.cpu_threads=2&quixote.memory_limit=67108864`.
Unknown options are rejected. The mapper supplies the native `uri=quixote://`
initialization option.

To override discovery explicitly, register an ADBC factory before resolving
the provider:

```csharp
using System.Data.Common;
using DubUrl.Adbc;

DbProviderFactories.RegisterFactory("DubUrl.Provider.Quixote.Adbc",
    AdbcProviderFactory.FromNative(libraryPath, "AdbcDriverInit"));
```

The dialect uses double-quoted SQL identifiers, positional `?` parameters,
`LIMIT`/`OFFSET`, PostgreSQL-style common scalar types and ANSI functions.
Quixote 0.5.1 does not implement the PostgreSQL UUID type or every PostgreSQL
function. The driver uses autocommit.

## Query and discovery capabilities

The QA suite pins version 0.5.1 and runs on Windows x64, Linux x64 and macOS
arm64 in CI. To run it locally, register the driver using the installer
above (or set `ADBC_DRIVER_PATH`) and set `DUBURL_QUIXOTE_QA=1`.

```sh
dotnet test Providers/Quixote/DubUrl.Provider.Quixote.QA
```

| Operation | Status in 0.5.1 |
| --- | --- |
| Scalar, ADO.NET, Arrow-native stream and query representations | Tested |
| BIGINT, decimal, floating-point, timestamp with time zone, binary, text, nulls | Tested |
| Parquet list, struct, ordered map entries, null/empty nested values | Tested |
| Positional parameters, quoted identifiers, LIMIT/OFFSET | Tested |
| Empty result schema, multiple Arrow batches, canceled reads, early disposal | Tested |
| CREATE TABLE, INSERT, CREATE VIEW, querying views | Tested |
| COPY to Parquet, read_parquet | Tested |
| GetObjects, GetTableSchema, GetInfo, GetTableTypes | Tested |
| Catalog, schema, table and column inventory | Tested |
| Portable discovery of scalar column types and decimal precision/scale | Tested |
| View definitions | Unavailable from ADBC metadata; inventory retained with a diagnostic |
| Primary/foreign keys, unique constraints, indexes, defaults, generation, checks, comments, annotations | Unsupported by the provider's metadata reader |
| Transactions | Unsupported by the native driver; raises an ADBC exception |
| Arrow ingestion on an open ADBC session, create/append/replace/create-or-append | Tested |
| Scalar reader bulk copy on an open session | Tested |
| URL-based bulk ingestion, transaction modes and table locks | Unsupported |
| Explicit read-only connections | Unverified |
| UUID type, generate_series and sin | Unsupported in the tested native version |
| Standalone SQL list literals | Unsupported in the tested native version |

Use the registered `SchemaDiscoveryCapability` with an open connection to
inspect an existing in-memory database. Its table identity includes the ADBC
catalog (`quixote`) and schema (for example `main`). Unsupported features
and native types that cannot be represented in the portable schema model
produce explicit discovery diagnostics. Native Arrow queries retain the
original nested types.

## Arrow ingestion

Reference `DubUrl.Adbc` 0.92.0 or a compatible later release. The connector
registers `ArrowBulkCopyCapability` with open-session support and all four
ingestion modes. Quixote owns a separate database for every open session, so
URL-based ingestion is rejected before the source is read.

```csharp
using DubUrl.Adbc;
using var session = new AdbcConnectionUrl("adbc+quixote://").Open();
// source is a caller-owned IArrowArrayStream whose schema contains the id field.
await session.BulkCopyArrowAsync(source, new ArrowBulkCopyDestination("orders"),
    new ArrowBulkCopyOptions(ArrowBulkCopyMode.Create), cancellationToken);

using var statement = session.Connection.CreateStatement();
statement.SqlQuery = "SELECT COUNT(*) FROM orders";
using var result = statement.ExecuteQuery().Stream!;
using var batch = await result.ReadNextRecordBatchAsync(cancellationToken);
Console.WriteLine(((Int64Array)batch!.Column(0)).GetValue(0));
```

Ingestion accepts the default catalog or explicit `quixote`, and the default
schema or explicit `main` or `temp`. The table name is a single identifier,
even when it contains a dot or quote. Other catalog and schema names fail
before reading the stream.

Create and replace can select or rename fields. Append to an existing table
requires every destination field because Quixote demands a complete matching
schema. A mapping may select from a larger source and reorder or rename
columns into the existing destination's native order. Destination column
names are matched case-insensitively and the provider binds the exact table
schema. Decimal precision and scale, timestamp units and time zones, and
nested field schemas must match. Duplicate names, missing fields and
incompatible types are rejected before reading. Nulls in non-nullable
destination fields are rejected before binding the affected batch.

The qualified Arrow types include Boolean, signed and unsigned integers,
single and double precision, UTF-8 strings, binary, Decimal128, timestamps,
Date32/Date64, Time32/Time64, and nested list, struct and map fields composed
of these types. Other Arrow types fail explicitly. Empty create and replace
still create or replace the table's schema. Empty append leaves existing rows
unchanged.

The provider binds and executes each batch separately. Create, replace and
create-or-append are applied on the first batch, followed by append. It does
not use native BindStream, which buffers its supplied batches. Projection
retains Arrow buffers for the bound batch without taking ownership of the
source batch's buffers. Native Quixote still copies data into its own table
storage.

Quixote 0.5.1 uses autocommit. Earlier successful batches remain committed if
a later source read, native write or cancellation fails. Cancellation before
or between batches prevents further consumption. In-flight native statement
cancellation is cooperative and a write may already have committed. The
provider releases each batch and statement, leaves the input stream and
session open, and never retries consumed input. The caller must dispose the
stream and session.

## Open-session row bulk copy

Reference `DubUrl.Adbc` 0.93.0 and `DubUrl.BulkCopy` 0.92.0 or compatible
later releases. The independently registered row capability has type
`OpenBulkCopyCapability<AdbcSession>`. It binds the engine to the session's
existing database and supports the shared asynchronous row-copy API:

```csharp
using DubUrl.Adbc;
using DubUrl.BulkCopy;

using var session = new AdbcConnectionUrl("adbc+quixote://").Open();
using (var statement = session.Connection.CreateStatement())
{
    statement.SqlQuery = "CREATE TABLE orders (id BIGINT, label VARCHAR)";
    statement.ExecuteUpdate();
}

if (session.TryGetCapability<OpenBulkCopyCapability<AdbcSession>>(out _))
{
    // reader is a caller-owned IDataReader with compatible id and label fields.
    await session.BulkCopyAsync("orders", reader);
}
```

Use `BulkCopyDestination` for an explicit table, schema or catalog, and
`BulkCopyOpen` for synchronous dispatch. The existing
`Func<AdbcSession, IBulkCopyEngine>` capability remains available to
applications using the earlier API.

For applications directly referencing the provider package,
`QuixoteSessionBulkCopyEngine(session, batchSize: 4096)` also exposes
`WriteAsync(ArrowBulkCopyDestination, IDataReader, BulkCopyOptions, CancellationToken)`.
The engine looks up the existing table's schema, matches reader fields by
name and converts bounded batches using `ArrowDataReaderStream`. The reader
must cover every destination column. Only scalar types supported by that
adapter are accepted. Nested reader values and Date64 reader conversion are
unsupported even though native Arrow ingestion accepts these types.

The engine borrows the session and reader. It rejects transaction mode and
table-lock options before reading. The URL-based `BulkCopyCapability` is
absent because its existing shared contract cannot identify an open native
session.

## Benchmark methodology

Compare all three paths with the same deterministic scalar dataset, native
driver, CPU/thread and memory settings, destination schema and row count.
Use a fresh session and empty destination for each measurement, repeat after
warm-up, and verify row counts and a checksum of the inserted values.

1. Prepare Arrow batches once, then ingest into the open session with
   `BulkCopyArrowAsync`. Record batch size.
2. Read the identical values through an `IDataReader` and the session row
   engine. Record the reader batch size. Include conversion in the timed
   section.
3. Prepare the same dataset as Parquet and use Quixote's `read_parquet`
   with SQL to populate the equivalent table. Record file creation and
   ingestion separately so preparation costs remain visible.

Measure elapsed ingestion time, rows per second, managed allocations and
peak process working set. Record runtime, operating system, driver version,
data size, batch sizes and file compression. Report both preparation and
ingestion costs and note that Arrow binding and native storage can still
copy buffers.

### Sample measurement

The following local measurement used Quixote 0.5.1 on Windows x64, .NET
10, two CPU and two I/O threads, and 100,000 rows with two `BIGINT`
columns (`id` and `amount = 3 * id`). Each path used a fresh session and
an existing empty table. Arrow and reader batches contained up to 4,096
rows; the Parquet file was written using Quixote's default settings.
Each path ran in three independent processes after a 1,000-row warm-up.
All nine runs passed the row-count and checksum checks.

| Path | Preparation (ms) | Ingestion (ms) | Rows/s | Managed allocated bytes | Peak working set (bytes) |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Arrow | 10.53 | 0.76 | 132,327,643 | 48,736 | 50,651,136 |
| IDataReader | 62.84 | 45.22 | 2,211,416 | 8,170,344 | 80,990,208 |
| Parquet | 14.10 | 1.41 | 71,068,154 | 2,416 | 51,744,768 |

Values are medians. Preparation includes building the Arrow batches or
DataTable, or generating the Parquet file from the same Arrow values.
The allocation measurement covers ingestion; the peak working set covers
the entire process, including warm-up and preparation. The Parquet file
was read immediately after creation and could benefit from OS caching.
These measurements describe this small, local workload.
