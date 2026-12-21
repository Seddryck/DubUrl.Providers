param(
    [ValidateSet('net8.0', 'net9.0', 'net10.0')]
    [string]$Framework = 'net10.0',
    [string]$ResultsDirectory = (Join-Path $PWD '.test-results/flight-sql'),
    [string]$OpenSsl = 'openssl',
    [string]$Filter
)

$ErrorActionPreference = 'Stop'
if (-not (Get-Command $OpenSsl -ErrorAction SilentlyContinue) -and $IsWindows) {
    $OpenSsl = Join-Path $env:ProgramFiles 'Git/usr/bin/openssl.exe'
}
$fixtureName = 'duburl-flight-sql-' + [guid]::NewGuid().ToString('N').Substring(0, 8)
$certDir = Join-Path ([System.IO.Path]::GetTempPath()) $fixtureName
New-Item -ItemType Directory -Path $certDir | Out-Null
if (-not $IsWindows) { chmod 700 $certDir }
$env:FLIGHTSQL_QA_CERT_DIR = $certDir
$env:FLIGHTSQL_QA_PASSWORD = [guid]::NewGuid().ToString('N')
$env:DUBURL_FLIGHTSQL_QA = '1'
$compose = Join-Path $PSScriptRoot 'compose.yaml'
$qaProject = Join-Path $PSScriptRoot '..'

function Invoke-VerifiedCommand {
    param([string]$Command, [string[]]$Arguments)
    & $Command @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$Command failed (exit code $LASTEXITCODE)." }
}

try {
    Invoke-VerifiedCommand $OpenSsl @('req', '-x509', '-newkey', 'rsa:2048', '-nodes', '-days', '2',
        '-subj', '/CN=DubUrl Flight SQL QA CA', '-keyout', (Join-Path $certDir 'ca.key'), '-out', (Join-Path $certDir 'ca.pem'))
    Invoke-VerifiedCommand $OpenSsl @('req', '-new', '-newkey', 'rsa:2048', '-nodes',
        '-subj', '/CN=localhost', '-keyout', (Join-Path $certDir 'server.key'), '-out', (Join-Path $certDir 'server.csr'))
    Set-Content -LiteralPath (Join-Path $certDir 'extensions.cnf') -Value 'subjectAltName=DNS:localhost'
    Invoke-VerifiedCommand $OpenSsl @('x509', '-req', '-in', (Join-Path $certDir 'server.csr'),
        '-CA', (Join-Path $certDir 'ca.pem'), '-CAkey', (Join-Path $certDir 'ca.key'), '-CAcreateserial',
        '-days', '2', '-extfile', (Join-Path $certDir 'extensions.cnf'), '-out', (Join-Path $certDir 'server.pem'))
    # The server runs as a non-root container user. Only the ephemeral mounted test key
    # needs read permissions; the private host directory retains its restricted mode.
    if (-not $IsWindows) { chmod 644 (Join-Path $certDir 'server.key') }
    Invoke-VerifiedCommand docker @('compose', '-p', $fixtureName, '-f', $compose, 'up', '--detach', '--wait', '--wait-timeout', '90')
    $testArguments = @('test', $qaProject, '-c', 'Release', '-f', $Framework, "-p:TargetFrameworks=$Framework",
        '--logger', 'trx', '--blame', '--results-directory', $ResultsDirectory)
    if ($Filter) { $testArguments += @('--filter', $Filter) }
    Invoke-VerifiedCommand dotnet $testArguments
} finally {
    & docker compose -p $fixtureName -f $compose down --volumes
    Remove-Item Env:DUBURL_FLIGHTSQL_QA, Env:FLIGHTSQL_QA_PASSWORD, Env:FLIGHTSQL_QA_CERT_DIR -ErrorAction SilentlyContinue
    $resolved = (Resolve-Path -LiteralPath $certDir).Path
    if ($resolved -eq [System.IO.Path]::GetFullPath($certDir)) {
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
}
