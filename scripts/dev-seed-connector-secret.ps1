# dev-seed-connector-secret.ps1: places a DEV-ONLY connector credential at the TENANT-BOUND path the Credential Broker reads, in the Development secret
# provider, and prints how to start the Broker so it serves it (build-connector-credentials). Nothing is written to disk or git: the secret goes to the
# environment of the Broker process you start from the same PowerShell session.
#
# Why this exists: before build-connector-credentials a static credential was named credentials/<target>/<scope>. Every static vault name now carries the
# tenant: credentials/<tenant id, lower-case GUID>/<target, lower case>/<scope, lower case>. A dev credential seeded at the old path is no longer found
# (the Broker fails closed and the step reports credential_unavailable). Run this script once per tenant, target and scope you use in dev.
#
# What the Broker needs to serve it:
#   Secrets__Provider = Development       (explicit; without it the Development Broker uses the in-memory backend and hands out random synthetic values)
#   Secrets__Development__credentials/<tenant>/<target>/<scope> = <the credential as JSON, e.g. {"apiKey":"..."}>
# The JSON member names are the contract of docs: apiKey (or value) for an apiKey placement, token for bearer, username and password for basic and for
# database-login. A plain, non-JSON text arrives as {"value": text}.
#
# Database login (build-connection-wizard part B, the SQL Server wizard type): give -DatabaseLoginFromEnv with the names of two environment variables, one holding the
# user name and one the password. The Broker serves them as the exactly-two-member secret { "username", "password" } for target type Relational (the Runner refuses any other shape):
#   $env:LAB_SQL_USER = 'demolab_reader'; $env:LAB_SQL_PASSWORD = '<the lab reader password>'
#   .\scripts\dev-seed-connector-secret.ps1 -TenantId <your tenant id> -TargetType Relational -ScopeName db-read -UserFromEnv LAB_SQL_USER -PasswordFromEnv LAB_SQL_PASSWORD
# The scope (Relational, db-read) is in registry.AllowedCredentialScopes (migration 0055). No host list exists any more: the login is delivered only to the server of the connection a second person approved (a submitted Draft can be tested before approval).
#
# Example (the AP demo lab's ERP API, header X-Api-Key; the key is in demo-lab\.local\demolab.env as DEMOLAB_ERP_API_KEY):
#   $env:DEMOLAB_ERP_API_KEY = '<the key>'
#   .\scripts\dev-seed-connector-secret.ps1 -TenantId <your tenant id> -ApiKeyFromEnv DEMOLAB_ERP_API_KEY
#   (then start the Broker in THIS session with the printed lines, instead of dev-services-up.ps1's Broker)

[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][guid]$TenantId,
    [string]$TargetType = "HttpApi",
    [string]$ScopeName = "invoke",
    [string]$FieldsJson,
    [string]$ApiKeyFromEnv,
    [string]$UserFromEnv,
    [string]$PasswordFromEnv
)

$ErrorActionPreference = "Stop"

if (-not $FieldsJson -and $UserFromEnv -and $PasswordFromEnv) {
    $dbUser = [Environment]::GetEnvironmentVariable($UserFromEnv)
    $dbPassword = [Environment]::GetEnvironmentVariable($PasswordFromEnv)
    if ([string]::IsNullOrWhiteSpace($dbUser) -or [string]::IsNullOrWhiteSpace($dbPassword)) { throw "The environment variables $UserFromEnv and $PasswordFromEnv must both be set." }
    $FieldsJson = (@{ username = $dbUser; password = $dbPassword } | ConvertTo-Json -Compress)
}
if (-not $FieldsJson) {
    if (-not $ApiKeyFromEnv) { throw "Give -FieldsJson '{`"apiKey`":`"...`"}' or -ApiKeyFromEnv <name of an environment variable that holds the key>." }
    $key = [Environment]::GetEnvironmentVariable($ApiKeyFromEnv)
    if ([string]::IsNullOrWhiteSpace($key)) { throw "The environment variable $ApiKeyFromEnv is not set." }
    $FieldsJson = (@{ apiKey = $key } | ConvertTo-Json -Compress)
}
$null = $FieldsJson | ConvertFrom-Json   # must be valid JSON

# One name segment: lower case letters, digits and inner hyphens (the Broker refuses anything else).
function Test-Segment([string]$Value) { return $Value.ToLowerInvariant() -match '^[a-z0-9]([a-z0-9-]{0,38}[a-z0-9])?$' }
if (-not (Test-Segment $TargetType) -or -not (Test-Segment $ScopeName)) { throw "TargetType and ScopeName must each be one segment of letters, digits and hyphens (at most 40 characters)." }

$name = "credentials/{0}/{1}/{2}" -f $TenantId.ToString("D").ToLowerInvariant(), $TargetType.ToLowerInvariant(), $ScopeName.ToLowerInvariant()
$env:Secrets__Provider = "Development"
[Environment]::SetEnvironmentVariable("Secrets__Development__$name", $FieldsJson, "Process")

Write-Host "Credential placed at the tenant-bound logical name (this session's environment only):"
Write-Host "    $name"
Write-Host ""
Write-Host "Start the Credential Broker from THIS session so it inherits the settings, for example:"
Write-Host "    `$env:ASPNETCORE_ENVIRONMENT = 'Development'"
Write-Host "    `$env:ServiceAuth__PublicKeyPath = '$(Join-Path $PSScriptRoot '.logs\service-keys\public.pem')'"
Write-Host "    dotnet run --project src\CredentialBroker\AgentPlatform.CredentialBroker.Api\AgentPlatform.CredentialBroker.Api.csproj --no-build -- --Kestrel:Endpoints:Http:Url=http://localhost:8443"
Write-Host "(The public key line lets the Broker accept the Runner's signed requests; without it every probe and lease is refused with 401.)"
Write-Host ""
Write-Host "Remember: the workflow version a run executes must declare the scope (promotion does this), the scope must be in registry.AllowedCredentialScopes"
Write-Host "(HttpApi/invoke ships in migration 0029), and the Runner's service account needs svc.credentials.lease and svc.credentials.revoke (migration 0049)."
