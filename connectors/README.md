# Connector packs

The [connector matrix](connector-matrix.json) selects provider and driver combinations. The
[catalog exporter](Catalog/Program.cs) discovers the matching provider attributes, groups equivalent
payloads, and preserves their installation aliases. [ProviderBinding.Build](../Providers/Build/ProviderBinding.Build.csproj)
collects the provider, driver, native assets, and optional adapters. See the [redistribution notices](THIRD-PARTY-NOTICES.md).

The [Provider packages workflow](../.github/workflows/provider-packages.yml) resolves the latest listed
stable `DubUrl` package from NuGet.org once per build. The release uses the provider package version
for its archive names and the resolved DubUrl version for the minimum API in each manifest. The build
reads the shared dependency inventory embedded in that Core assembly to omit host-supplied assemblies.
Validation uses the same Core package to install, load, and remove the resulting packs.

The workflow publishes the validated ZIPs and `connector-catalog.json` to
[DubUrl.Providers Releases](https://github.com/Seddryck/DubUrl.Providers/releases) at
`connectors-v<provider-version>`. Stable connector releases are marked as latest. Older installations
can continue to use their existing catalogs and download URLs. The `connection-url-catalog` release
contains the separate metadata bundle used by the URL builder.

The workflow also publishes each release ZIP to GHCR as an OCI artifact tagged
`ghcr.io/seddryck/duburl-connectors/<connector-id>:<provider-version>`. The workflow verifies each
manifest and its ZIP layer before adding its digest to the same release catalog. The resulting
catalog defaults to HTTPS and includes an OCI source for clients that can pull from a registry.
The workflow summary lists the digest-pinned references. To obtain a local archive separately,
pull a ZIP by digest with ORAS, set
`DUBURL_ProviderPacks__CatalogPath` to the matching `connector-catalog.json` from the GitHub Release,
and run `duburl connector install <connector-id> --archive <zip>`.

The workflow's `GITHUB_TOKEN` creates new packages. For an existing package linked to
another repository, grant `Seddryck/DubUrl.Providers` **Write** under **Manage Actions access**
in the package settings. This applies to the PostgreSQL pilot package linked to DubUrl Core.

## SQL Server authentication

The `sqlserver-sqlclient` ZIP includes Microsoft.Data.SqlClient and its Azure extension at
the same version. The pack targets .NET 8 and can also run in DubUrl hosts on .NET 9 and
.NET 10. The ZIP includes managed driver assets for Windows and Unix and native SNI
libraries for Windows x86, x64, and Arm64.

For an Entra-enabled SQL endpoint, set the SqlClient `Authentication` connection-string
option. In a DubUrl URL, also override the Windows integrated default for URLs without
credentials:

```text
mssql://myserver.database.windows.net/mydb?Integrated%20Security=false&Authentication=Active%20Directory%20Default
```

| SqlClient authentication mode | Host requirements |
| --- | --- |
| `Active Directory Default` | An available credential in the Azure Identity chain, such as a signed-in Azure CLI session. |
| `Active Directory Interactive` | An interactive user session with a browser. Platform broker support depends on the OS and architecture. |
| `Active Directory Managed Identity` | An Azure host that exposes a managed identity. Supply its client ID for a user-assigned identity. |
| `Active Directory Service Principal` | An application client ID and secret supplied as the SQL connection's user ID and password. |
| `Active Directory Workload Identity` | A federated host with `AZURE_TENANT_ID`, `AZURE_CLIENT_ID`, and `AZURE_FEDERATED_TOKEN_FILE` configured. |

Grant the selected identity access to the target database. Windows integrated SQL authentication
uses the host's Windows identity on supported systems. Unix hosts require a configured Kerberos
environment for integrated SQL authentication. SQL logins and application-provided access tokens
remain available on endpoints that accept them.

See [Microsoft's SqlClient Entra authentication documentation](https://learn.microsoft.com/sql/connect/ado-net/sql/azure-active-directory-authentication)
for connection-string options and platform requirements.

## Local build and validation

To build and validate locally, use the same Core version for both commands and an empty output directory.

```powershell
$coreVersion = ./build/Get-LatestDubUrlVersion.ps1
./connectors/Build-ConnectorArtifacts.ps1 -Version 0.70.0 -CoreVersion $coreVersion
./connectors/Test-ConnectorArtifacts.ps1 -Version 0.70.0 -CoreVersion $coreVersion -ArtifactDirectory artifacts/connectors
```

To also check live SQL Server authentication through the installed connector, provide a
connection string through the process environment variable
`DUBURL_SQLCLIENT_VERIFIER_CONNECTION_STRING` before running `Test-ConnectorArtifacts.ps1`.
The verifier opens the connection and runs `SELECT 1` without printing the connection string.
