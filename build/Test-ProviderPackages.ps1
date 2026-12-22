[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string] $Version,

    [Parameter(Mandatory)]
    [string] $NuGetDirectory,

    [switch] $ForPublish
)

$ErrorActionPreference = 'Stop'

$packages = @(
    @{ Id = 'DubUrl.Authentication.Snowflake'; Assembly = 'DubUrl.Authentication.Snowflake' },
    @{ Id = 'DubUrl.Authentication.SqlServer'; Assembly = 'DubUrl.Authentication.SqlServer' },
    @{ Id = 'DubUrl.Provider.Access'; Assembly = 'DubUrl.Provider.Access' },
    @{ Id = 'DubUrl.Provider.Db2'; Assembly = 'DubUrl.Provider.Db2' },
    @{ Id = 'DubUrl.Provider.Drill'; Assembly = 'DubUrl.Provider.Drill' },
    @{ Id = 'DubUrl.Provider.DuckDb'; Assembly = 'DubUrl.Provider.DuckDb' },
    @{ Id = 'DubUrl.Provider.Excel'; Assembly = 'DubUrl.Provider.Excel' },
    @{ Id = 'DubUrl.Provider.FirebirdSql'; Assembly = 'DubUrl.Provider.FirebirdSql' },
    @{ Id = 'DubUrl.Provider.FlightSql'; Assembly = 'DubUrl.Provider.FlightSql' },
    @{
        Id = 'DubUrl.Provider.FlightSql.Adbc'
        Assembly = 'DubUrl.Provider.FlightSql.Adbc'
        Dependencies = @{ 'DubUrl.Adbc' = ''; 'DubUrl.Provider.FlightSql' = "[$Version,1.0.0)"; 'Apache.Arrow.Adbc.Drivers.Interop.FlightSql' = '[0.24.0]' }
    },
    @{ Id = 'DubUrl.Provider.MySql'; Assembly = 'DubUrl.Provider.MySql' },
    @{ Id = 'DubUrl.Provider.Odbc'; Assembly = 'DubUrl.Provider.Odbc' },
    @{ Id = 'DubUrl.Provider.Oracle'; Assembly = 'DubUrl.Provider.Oracle' },
    @{ Id = 'DubUrl.Provider.PostgreSql'; Assembly = 'DubUrl.Provider.PostgreSql' },
    @{ Id = 'DubUrl.Provider.Quixote'; Assembly = 'DubUrl.Provider.Quixote' },
    @{
        Id = 'DubUrl.Provider.Quixote.Adbc'
        Assembly = 'DubUrl.Provider.Quixote.Adbc'
        Dependencies = @{ 'DubUrl.Adbc' = ''; 'DubUrl.BulkCopy' = ''; 'DubUrl.Provider.Quixote' = "[$Version,1.0.0)" }
    },
    @{ Id = 'DubUrl.Provider.Snowflake'; Assembly = 'DubUrl.Provider.Snowflake' },
    @{ Id = 'DubUrl.Provider.Spark'; Assembly = 'DubUrl.Provider.Spark' },
    @{ Id = 'DubUrl.Provider.Hive'; Assembly = 'DubUrl.Provider.Hive' },
    @{ Id = 'DubUrl.Provider.Sqlite'; Assembly = 'DubUrl.Provider.Sqlite' },
    @{
        Id = 'DubUrl.Provider.SqlServer'
        Assembly = 'DubUrl.Provider.SqlServer'
        Dependencies = @{ 'DubUrl.BulkCopy' = ''; 'DubUrl.Provider.SqlServer.BulkCopy' = "[$Version,1.0.0)" }
    },
    @{
        Id = 'DubUrl.Provider.SqlServer.BulkCopy'
        Assembly = 'DubUrl.Provider.SqlServer.SqlClient.BulkCopy'
        Dependencies = @{ 'Microsoft.Data.SqlClient' = '' }
    },
    @{ Id = 'DubUrl.Provider.Teradata'; Assembly = 'DubUrl.Provider.Teradata' },
    @{ Id = 'DubUrl.Provider.Text'; Assembly = 'DubUrl.Provider.Text' },
    @{ Id = 'DubUrl.Provider.Trino'; Assembly = 'DubUrl.Provider.Trino' },
    @{ Id = 'DubUrl.Provider.DuckDb.Adbc'; Assembly = 'DubUrl.Provider.DuckDb.Adbc' },
    @{ Id = 'DubUrl.Provider.DuckDb.Native'; Assembly = 'DubUrl.Provider.DuckDb.Native' }
)
$frameworks = @('net8.0', 'net9.0', 'net10.0')

function Assert-Condition {
    param(
        [Parameter(Mandatory)]
        [bool] $Condition,

        [Parameter(Mandatory)]
        [string] $Message
    )

    if (-not $Condition) {
        throw $Message
    }
}

$packageFiles = @(Get-ChildItem -LiteralPath $NuGetDirectory -Filter '*.nupkg' -File)
$symbolPackageFiles = @(Get-ChildItem -LiteralPath $NuGetDirectory -Filter '*.snupkg' -File)

Assert-Condition ($packageFiles.Count -eq $packages.Count) "Expected $($packages.Count) NuGet packages, found $($packageFiles.Count)."
Assert-Condition ($symbolPackageFiles.Count -eq $packages.Count) "Expected $($packages.Count) symbol packages, found $($symbolPackageFiles.Count)."

foreach ($package in $packages) {
    $packagePath = Join-Path $NuGetDirectory "$($package.Id).$Version.nupkg"
    $symbolPath = Join-Path $NuGetDirectory "$($package.Id).$Version.snupkg"

    Assert-Condition (Test-Path -LiteralPath $packagePath -PathType Leaf) "Missing package '$packagePath'."
    if ($package.Assembly) {
        Assert-Condition (Test-Path -LiteralPath $symbolPath -PathType Leaf) "Missing symbol package '$symbolPath'."
    }

    $archive = [System.IO.Compression.ZipFile]::OpenRead((Resolve-Path -LiteralPath $packagePath))
    try {
        $entries = @($archive.Entries.FullName)
        Assert-Condition ($entries -contains "$($package.Id).nuspec") "Package '$($package.Id)' has no matching nuspec."

        foreach ($framework in $frameworks) {
            $assemblyPath = "lib/$framework/$($package.Assembly).dll"
            Assert-Condition ($entries -contains $assemblyPath) "Package '$($package.Id)' has no assembly at '$assemblyPath'."
        }
        $reader = [IO.StreamReader]::new($archive.GetEntry("$($package.Id).nuspec").Open())
        try { [xml] $specification = $reader.ReadToEnd() } finally { $reader.Dispose() }
        $dependencyNodes = @($specification.SelectNodes("//*[local-name()='dependency']"))
        $dependencies = @($dependencyNodes | ForEach-Object { $_.id })
        if ($package.Dependencies) {
            foreach ($framework in $frameworks) {
                $group = $specification.SelectSingleNode("//*[local-name()='group' and @targetFramework='$framework']")
                Assert-Condition ($null -ne $group) "Package '$($package.Id)' has no dependency group for '$framework'."
                foreach ($id in $package.Dependencies.Keys) {
                    $dependency = $group.SelectSingleNode("*[local-name()='dependency' and @id='$id']")
                    Assert-Condition ($null -ne $dependency) "Package '$($package.Id)' has no dependency on '$id' for '$framework'."
                    $expectedVersion = $package.Dependencies[$id]
                    if ($expectedVersion) {
                        Assert-Condition (($dependency.version -replace '\s', '') -eq $expectedVersion) "Package '$($package.Id)' must depend on '$id' $expectedVersion for '$framework'."
                    }
                }
            }
        }
        if ($ForPublish) {
            Assert-Condition (@($dependencyNodes | Where-Object {
                $_.id -eq 'DubUrl.Schema' -and $_.version -match 'schema-qa\.build'
            }).Count -eq 0) "Package '$($package.Id)' requires a published DubUrl.Schema dependency."
        }
        Assert-Condition ('DubUrl.Core' -notin $dependencies) "Package '$($package.Id)' depends on the retired DubUrl.Core package."
        if ($package.Id -eq 'DubUrl') {
            Assert-Condition (@($dependencies | Where-Object { $_ -like 'DubUrl.Provider.*' }).Count -eq 0) 'DubUrl must not bring provider implementations.'
        }
        if ($package.Id -eq 'DubUrl') {
            Assert-Condition ($entries -contains 'buildTransitive/DubUrl.targets') "DubUrl package is missing its single-file dependency discovery target."
        }

    }
    finally {
        $archive.Dispose()
    }
}

Write-Host "Validated $($packageFiles.Count) packages and $($symbolPackageFiles.Count) symbol packages for version $Version."
