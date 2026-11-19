# dev-vault-seed.ps1: writes DEV-ONLY secrets into the optional HashiCorp Vault dev container
# (docker compose --profile vault up -d vault-seam) so the platform secrets seam (Secrets:Provider=HashiCorp) has something to read.
# PowerShell twin of dev-vault-seed.sh.
#
# Writes, under secret/data/agentplatform/ (KV v2, key "value"; names are docs/secrets.md "Logical names"). Every rotatable secret gets TWO keys
# (VS-15: primary "dev-a" active, secondary "dev-b"), generation 0, with createdAt, in the wire format of docs/secrets.md:
#   artifacts/kek-ring, llm/provider-kek-ring, auth/user-token-signing-key   key rings {"active","generation","createdAt","keys":{"<id>":"<base64 of 32 bytes>"}}
#   service-auth/runner-private-key, runner-public-key   two freshly generated RSA 2048 pairs (PEM): a private key set and its public key set
# Every value is random, generated at run time, and written ONLY to the vault: nothing is written to disk or git. An existing secret is
# kept (so data encrypted earlier still decrypts) unless -Force. The dev vault is in memory, so re-run this after a container restart.
# Needs openssl for the RSA pair (on PATH, or Git for Windows' usr\bin\openssl.exe, which is found automatically).

[CmdletBinding()]
param(
    [string]$VaultAddr = $(if ($env:VAULT_ADDR) { $env:VAULT_ADDR } else { "http://127.0.0.1:$(if ($env:AGENTPLATFORM_VAULT_PORT) { $env:AGENTPLATFORM_VAULT_PORT } else { '6200' })" }),
    [string]$VaultToken = $(if ($env:VAULT_TOKEN) { $env:VAULT_TOKEN } else { "devonly-seam-root-token" }),
    [string]$Mount = "secret",
    [string]$PathPrefix = "agentplatform",
    [switch]$Force
)

$ErrorActionPreference = "Stop"
$headers = @{ "X-Vault-Token" = $VaultToken }

# Finds openssl on PATH or in a standard Git for Windows location.
function Get-OpenSsl {
    $cmd = Get-Command openssl -ErrorAction SilentlyContinue
    if ($cmd) { return $cmd.Source }
    foreach ($p in @("C:\Program Files\Git\usr\bin\openssl.exe", "C:\Program Files (x86)\Git\usr\bin\openssl.exe")) {
        if (Test-Path $p) { return $p }
    }
    throw "openssl was not found (needed to generate the Runner RSA key pair). Install Git for Windows or OpenSSL."
}

# True when the logical name already holds a value.
function Test-Secret {
    param([string]$Name)
    try {
        Invoke-RestMethod -Uri "$VaultAddr/v1/$Mount/data/$PathPrefix/$Name" -Headers $headers -Method Get | Out-Null
        return $true
    } catch {
        return $false
    }
}

# Writes one KV v2 secret under the key "value".
function Set-Secret {
    param([string]$Name, [string]$Value)
    $body = @{ data = @{ value = $Value } } | ConvertTo-Json -Compress
    Invoke-RestMethod -Uri "$VaultAddr/v1/$Mount/data/$PathPrefix/$Name" -Headers $headers -Method Post -ContentType "application/json" -Body $body | Out-Null
    Write-Host "    wrote $Name"
}

# One random 32 byte key as base64.
function New-KeyText {
    $bytes = New-Object byte[] 32
    $rng = [System.Security.Cryptography.RandomNumberGenerator]::Create()
    $rng.GetBytes($bytes)
    $rng.Dispose()
    return [Convert]::ToBase64String($bytes)
}

# The wire format of a two-key set (VS-15: primary "dev-a" active, secondary "dev-b"), generation 0, both keys created now.
function New-KeySetJson {
    param([hashtable]$Material)
    $now = (Get-Date).ToUniversalTime().ToString("o")
    $set = [ordered]@{
        active     = "dev-a"
        generation = 0
        rotatedAt  = $now
        createdAt  = [ordered]@{ "dev-a" = $now; "dev-b" = $now }
        keys       = [ordered]@{ "dev-a" = $Material["dev-a"]; "dev-b" = $Material["dev-b"] }
    }
    return ($set | ConvertTo-Json -Compress -Depth 5)
}

# A key ring with two random 32 byte keys (primary and secondary), in the wire format.
function New-Ring {
    return New-KeySetJson @{ "dev-a" = (New-KeyText); "dev-b" = (New-KeyText) }
}

# Generates one RSA 2048 pair; returns @{ Private = ...; Public = ... } (PEM).
function New-RsaPair {
    param([string]$OpenSsl)
    # openssl prints key generation progress on stderr; in Windows PowerShell 5.1 that would stop the script under "Stop", so relax it here.
    $previous = $ErrorActionPreference
    $ErrorActionPreference = "Continue"
    $privatePem = (& $OpenSsl genpkey -algorithm RSA -pkeyopt rsa_keygen_bits:2048 2>$null) -join "`n"
    $publicPem = ($privatePem | & $OpenSsl rsa -pubout 2>$null) -join "`n"
    $ErrorActionPreference = $previous
    if (-not $privatePem -or -not $publicPem) { throw "openssl did not produce a key pair." }
    return @{ Private = ($privatePem + "`n"); Public = ($publicPem + "`n") }
}

Write-Host "==> Seeding dev secrets into $VaultAddr (mount $Mount, prefix $PathPrefix)" -ForegroundColor Cyan
# Wait up to 30 seconds for the vault to answer: a container started a moment ago is not ready yet.
$ready = $false
for ($i = 0; $i -lt 30 -and -not $ready; $i++) {
    try { Invoke-RestMethod -Uri "$VaultAddr/v1/sys/health?standbyok=true" -Headers $headers -Method Get -TimeoutSec 3 | Out-Null; $ready = $true }
    catch { Start-Sleep -Seconds 1 }
}
if (-not $ready) { throw "Cannot reach the dev vault at $VaultAddr after 30 seconds. Start it: docker compose --profile vault up -d vault-seam" }

foreach ($name in @("artifacts/kek-ring", "llm/provider-kek-ring")) {
    if (-not $Force -and (Test-Secret $name)) {
        Write-Host "    kept  $name (already present; -Force replaces it)"
    } else {
        Set-Secret $name (New-Ring)
    }
}

# The user-token signing key: a two-key ring (the Platform API signs with the active key and accepts both).
if (-not $Force -and (Test-Secret "auth/user-token-signing-key")) {
    Write-Host "    kept  auth/user-token-signing-key (already present; -Force replaces it)"
} else {
    Set-Secret "auth/user-token-signing-key" (New-Ring)
}

# The Runner's private key set and the Platform API's public key set are one pair of sets: write both or neither. Two key pairs
# (primary "dev-a" signs, secondary "dev-b" is accepted), so the rotation procedure in docs/secrets.md can be practised.
if ($Force -or -not (Test-Secret "service-auth/runner-private-key") -or -not (Test-Secret "service-auth/runner-public-key")) {
    $openssl = Get-OpenSsl
    $pairA = New-RsaPair $openssl
    $pairB = New-RsaPair $openssl
    Set-Secret "service-auth/runner-private-key" (New-KeySetJson @{ "dev-a" = $pairA.Private; "dev-b" = $pairB.Private })
    Set-Secret "service-auth/runner-public-key" (New-KeySetJson @{ "dev-a" = $pairA.Public; "dev-b" = $pairB.Public })
    $pairA = $null
    $pairB = $null
} else {
    Write-Host "    kept  service-auth/runner-private-key and runner-public-key (already present)"
}
Write-Host "Done." -ForegroundColor Green
