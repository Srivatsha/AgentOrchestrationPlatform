<#
    File: dev-vault-import-user-secrets.ps1. Development only: moves the LLM provider-key key-encryption key from .NET user
    secrets into the HashiCorp dev vault (docker compose --profile vault up -d vault-seam), so the hosts can run with
    dev-services-up.ps1 -Vault and still decrypt the provider keys already stored in the database.

    What it writes: llm/provider-kek-ring as a ONE-key ring that keeps the existing key under its existing id (the single-key
    setting's id, default "kek-1", which is the KekId stored on the provider-key rows). Same key material, so every stored row
    still decrypts. A one-key ring is reported "Rotation needed / SingleKeyOnly" by secret health, which is the honest state
    until the rotation procedure in docs/secrets.md adds a second key.

    It reads the key from the Platform API's user secrets and checks that the Runner's and the Gateway's copies (when present)
    are identical, so all hosts keep agreeing. Nothing secret is printed: only ids, lengths and a short hash prefix. The dev vault
    keeps everything in memory, so re-run this (and dev-vault-seed.ps1) after the vault container restarts.

    Usage: powershell -ExecutionPolicy Bypass -File scripts\dev-vault-import-user-secrets.ps1 [-KekId kek-1]
#>
[CmdletBinding()]
param(
    [string]$VaultAddr = $(if ($env:AGENTPLATFORM_VAULT_PORT) { "http://127.0.0.1:$($env:AGENTPLATFORM_VAULT_PORT)" } else { "http://127.0.0.1:6200" }),
    [string]$VaultToken = "devonly-seam-root-token",
    [string]$Mount = "secret",
    [string]$PathPrefix = "agentplatform",
    # The id the existing key is stored under on the provider-key rows (LlmGateway:ProviderKeys:KeyEncryptionKeyId, default kek-1).
    [string]$KekId = "kek-1"
)
$ErrorActionPreference = 'Stop'
if ($VaultAddr -notmatch '^http://(127\.0\.0\.1|localhost)(:\d+)?$') { throw "This script is for the local dev vault only (got $VaultAddr)." }
if ($KekId -notmatch '^[A-Za-z0-9._-]{1,64}$') { throw "KekId must be 1 to 64 letters, digits, dot, dash or underscore." }

# Reads one user-secrets value by UserSecretsId; returns $null when the file or key is absent.
function Get-UserSecret([string]$Id, [string]$Key) {
    $f = Join-Path $env:APPDATA "Microsoft\UserSecrets\$Id\secrets.json"
    if (-not (Test-Path $f)) { return $null }
    $v = (Get-Content $f -Raw | ConvertFrom-Json).$Key
    if ([string]::IsNullOrWhiteSpace($v)) { return $null } else { return $v }
}

# A short, non-reversible fingerprint for comparing copies without printing them.
function Get-Fingerprint([string]$Value) {
    $sha = [System.Security.Cryptography.SHA256]::Create()
    return [BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($Value))).Replace('-', '').Substring(0, 12)
}

$setting = 'LlmGateway:ProviderKeys:KeyEncryptionKey'
$apiId = 'agentplatform-platform-api'
$others = @('dotnet-AgentPlatform.AgentRunner.Worker-9c5c9f8e-2b8b-4c5d-9a2e-2f6a3b7c9d1e', 'agentplatform-web-api-gateway')

$kek = Get-UserSecret $apiId $setting
if (-not $kek) { throw "No $setting in the Platform API's user secrets ($apiId); nothing to import." }
$bytes = [Convert]::FromBase64String($kek)
if ($bytes.Length -ne 32) { throw "$setting is not a base64 32-byte key (got $($bytes.Length) bytes)." }
$fp = Get-Fingerprint $kek
Write-Host "==> Key found in $apiId user secrets (32 bytes, fingerprint $fp)"
foreach ($id in $others) {
    $v = Get-UserSecret $id $setting
    if ($v -and (Get-Fingerprint $v) -ne $fp) { throw "The copy in $id differs from the Platform API's; fix user secrets so all hosts agree before importing." }
    if ($v) { Write-Host "    $id holds the same key" }
}

$headers = @{ 'X-Vault-Token' = $VaultToken }
$ready = $false
for ($i = 0; $i -lt 30 -and -not $ready; $i++) {
    try { Invoke-RestMethod -Uri "$VaultAddr/v1/sys/health?standbyok=true" -Headers $headers -TimeoutSec 3 | Out-Null; $ready = $true } catch { Start-Sleep -Seconds 1 }
}
if (-not $ready) { throw "Cannot reach the dev vault at $VaultAddr. Start it: docker compose --profile vault up -d vault-seam" }

$now = (Get-Date).ToUniversalTime().ToString('o')
$ring = [ordered]@{
    active     = $KekId
    generation = 0
    createdAt  = [ordered]@{ $KekId = $now }
    keys       = [ordered]@{ $KekId = $kek }
} | ConvertTo-Json -Compress -Depth 4
$body = @{ data = @{ value = $ring } } | ConvertTo-Json -Compress -Depth 4
Invoke-RestMethod -Uri "$VaultAddr/v1/$Mount/data/$PathPrefix/llm/provider-kek-ring" -Headers $headers -Method Post -ContentType 'application/json' -Body $body | Out-Null
Write-Host "==> Wrote llm/provider-kek-ring: one key, id '$KekId' (active), generation 0." -ForegroundColor Green
Write-Host "    Stored provider keys encrypted under '$KekId' keep decrypting. Secret health will report it as Rotation needed (single key)"
Write-Host "    until you rotate (docs/secrets.md). Next: restart the hosts with scripts\dev-services-up.ps1 -Vault"
