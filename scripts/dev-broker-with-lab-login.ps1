# dev-broker-with-lab-login.ps1: DEVELOPMENT ONLY. Starts the Credential Broker on 8443 in THIS window with everything a local SQL Server
# connection test needs: the Runner's public key (so the Broker accepts the Runner's signed requests) and the demo lab's read-only login
# (demolab_reader, password read from demo-lab\.local\demolab.env and never printed) as the Relational "db-read" credential of a tenant.
# Added 2026-11-20 after the manual steps (seed script plus hand-set variables) proved error-prone for the owner.
#
# Steps:
#   1. Refuse unless the key file and the lab env file exist.
#   2. Set the Development environment, the Development secret provider, the Runner public key (as a file path only; a store copy would
#      replace it with a key id the Runner's tokens do not carry), and the tenant-bound credential credentials/<tenant>/relational/db-read = {"username","password"}.
#   3. Start the Broker in this window. Close the Broker window that dev-services-up.ps1 opened first (port 8443 must be free).
#
# Usage (from the repository root, after closing dev-services-up's Broker window):
#   powershell -ExecutionPolicy Bypass -File scripts\dev-broker-with-lab-login.ps1
#   ... -TenantId <guid> to seed another tenant (default: Dev Tenant 11111111-1111-1111-1111-111111111111)

[CmdletBinding()]
param(
    [string]$TenantId = '11111111-1111-1111-1111-111111111111',
    [string]$ScopeName = 'db-read',
    [string]$LabUser = 'demolab_reader'
)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
$publicKeyPath = Join-Path $PSScriptRoot '.logs\service-keys\public.pem'
$labEnv = Join-Path $repoRoot 'demo-lab\.local\demolab.env'

# Step 1
if ($TenantId -notmatch '^[0-9a-fA-F-]{36}$') { throw "TenantId must be a GUID." }
if ($ScopeName -notmatch '^[a-z0-9][a-z0-9.-]{0,39}$') { throw "ScopeName is not a valid scope name." }
if (-not (Test-Path $publicKeyPath)) { throw "No service public key at $publicKeyPath. Run scripts\dev-services-up.ps1 once first (the Runner generates the key pair)." }
if (-not (Test-Path $labEnv)) { throw "No demo lab env file at $labEnv. Start the lab once with scripts\demo-lab-up.ps1." }
$passwordLine = Select-String -Path $labEnv -Pattern '^DEMOLAB_READER_PASSWORD=' | Select-Object -First 1
if (-not $passwordLine) { throw "DEMOLAB_READER_PASSWORD is not in $labEnv." }
$password = ($passwordLine.Line -split '=', 2)[1]

# Step 2
$env:ASPNETCORE_ENVIRONMENT = 'Development'
$env:DOTNET_ENVIRONMENT = 'Development'
$env:Secrets__Provider = 'Development'
$env:ServiceAuth__PublicKeyPath = $publicKeyPath
# The public key comes from the file only: a copy in the Development store would replace it with a key set whose key id does not match the Runner's tokens.
$credential = @{ username = $LabUser; password = $password } | ConvertTo-Json -Compress
Set-Item -Path ("env:Secrets__Development__credentials/{0}/relational/{1}" -f $TenantId.ToLowerInvariant(), $ScopeName) -Value $credential
$password = $null; $credential = $null

Write-Host "Credential Broker (Development) on http://localhost:8443 with the Runner public key and the lab login for tenant $TenantId, scope Relational/$ScopeName." -ForegroundColor Cyan

# Step 3
Set-Location $repoRoot
dotnet run --project src\CredentialBroker\AgentPlatform.CredentialBroker.Api\AgentPlatform.CredentialBroker.Api.csproj --no-build -- --Kestrel:Endpoints:Http:Url=http://localhost:8443
