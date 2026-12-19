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
| Explicit read-only connections, bulk ingestion | Unverified |
| UUID type, generate_series and sin | Unsupported in the tested native version |
| Standalone SQL list literals | Unsupported in the tested native version |

Use the registered `SchemaDiscoveryCapability` with an open connection to
inspect an existing in-memory database. Its table identity includes the ADBC
catalog (`quixote`) and schema (for example `main`). Unsupported features
and native types that cannot be represented in the portable schema model
produce explicit discovery diagnostics. Native Arrow queries retain the
original nested types.
