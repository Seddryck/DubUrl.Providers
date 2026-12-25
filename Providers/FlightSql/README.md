# Apache Arrow Flight SQL

Install `DubUrl.Provider.FlightSql.Adbc` with its matching `DubUrl.Adbc` dependency.
The package uses Apache's Go ADBC driver 0.24.0 with native assets for Windows x64,
Linux x64 and macOS x64. Driver loading is deferred until a connection or
Arrow-native session opens.

```text
adbc+flightsql://host.example:31337
adbc+flightsql+apache-go://host.example:31337
adbc+flightsql+apache-go+tls://host.example:31337
```

The explicit identifier selects the same implementation as the default. The port
must be supplied because the Flight SQL protocol does not prescribe a default
server port. Catalog and schema selection use the server's SQL dialect.

## TLS and authentication

The default transport is TLS with certificate-chain and hostname verification.
Use `?ca=<percent-encoded PEM CA file path>` for custom trust, or
`ConnectionUrl.WithEncryption(ConnectionEncryption.Tls(caPath))` through the
shared configuration API. The `+tls` modifier also explicitly requires verified
TLS and rejects a conflicting plaintext transport.

For local development or isolated QA, `?transport=tcp` selects plaintext gRPC.
Credentials are supplied using URL user information, or the native
`adbc.flight.sql.authorization_header` query option when a server requires an
explicit authorization header. These two forms cannot be combined. TLS hostname
overrides and certificate verification bypasses are unsupported.

Set `adbc.flight.sql.rpc.timeout_seconds.connect` to a positive number of seconds
to customize connection establishment timeout.

## Qualified behavior

The GizmoSQL fixture exercises the Go driver using both transports, with the
standard Customer data, authentication, scalar and multi-row queries, Dapper
and its asynchronous repository contract, typed and nullable results, Arrow
record batches, repeated opens, and native/ADO.NET catalog and column inventory.

Use `?` placeholders and add ADO.NET parameters in order. The shared adapter
prepares the statement before binding. If you call `Prepare()` explicitly,
assign values to the parameters populated by the Apache client. Both paths
support changing the values and executing the command again.

`DatabaseUrl` can bind positional parameters through a template.

```csharp
using var database = new DatabaseUrl(url);
const string sql = """select FullName from Customer where CustomerId=$id; format="parameter"$""";
var name = database.ReadScalarNonNull<string>(sql, new Dictionary<string, object?> { ["id"] = 2 });
```

Named parameters, portable schema inspection, bulk ingestion, and interval scalar conversion are
not advertised. GizmoSQL does not return column nullability in the ADBC
`Columns` metadata collection, so complete portable schema mapping cannot be
qualified from the available metadata.

Shared ADBC discovery checks installed drivers before falling back to the
packaged native asset. It keeps the Go module loaded for the process lifetime.
Each connection or Arrow session owns a separate driver instance.

The managed Apache C# implementation is tracked in
[issue #162](https://github.com/Seddryck/DubUrl.Providers/issues/162).

## Live QA

The Docker fixture uses the immutable GizmoSQL v1.42.5 image digest and starts
separate plaintext and TLS endpoints. Its startup script generates temporary
credentials and a CA/server certificate, waits for authenticated query health
checks, runs the shared and driver-specific tests, and cleans up fixture state.

```powershell
pwsh -File Providers/FlightSql/DubUrl.Provider.FlightSql.QA/infrastructure/run-qa.ps1 -Framework net10.0
```

The GitHub workflow executes the fixture on Linux x64 for .NET 8, 9 and 10.
Windows x64 is also supported by the local Docker Desktop fixture.
