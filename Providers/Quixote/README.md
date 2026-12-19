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
