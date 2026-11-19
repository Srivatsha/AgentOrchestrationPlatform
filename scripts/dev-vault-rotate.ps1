<#
    File: dev-vault-rotate.ps1. Development only: one step of the key-ring rotation procedure (docs/secrets.md, "Rotating a key")
    on a symmetric key ring in the HashiCorp dev vault, written so the hosts accept it (generation +1, add before activate,
    retire before drop). It never prints key material: only ids, generation and the step it took.

    Steps (run one at a time; the hosts pick each version up within Secrets:RefreshInterval, default 5 minutes, or on restart):
      -Step Show      print the ring's ids, active id, generation and retired list
      -Step Add       add a NEW random key under a new id; the active key is unchanged. A one-key ring becomes two keys.
      -Step Activate  make the non-active key active (it must already be in the ring)
      -Step Rewrap    llm/provider-kek-ring only: run the Platform API maintenance switch --rotate-provider-keys against the dev
                      vault, which re-encrypts every stored provider key onto the ACTIVE key and prints the counts per key id
      -Step Retire    replace the NON-active key with a new random key under a new id and list the old id in "retired".
                      For llm/provider-kek-ring it first checks the database: it refuses while any provider-key row is still
                      encrypted under the key it would drop (run the Platform API with --rotate-provider-keys first).

    Usage: powershell -ExecutionPolicy Bypass -File scripts\dev-vault-rotate.ps1 -Secret llm/provider-kek-ring -Step Show
#>
[CmdletBinding()]
param(
    [ValidateSet('llm/provider-kek-ring', 'artifacts/kek-ring', 'auth/user-token-signing-key')][string]$Secret = 'llm/provider-kek-ring',
    [Parameter(Mandatory = $true)][ValidateSet('Show', 'Add', 'Activate', 'Rewrap', 'Retire')][string]$Step,
    [string]$VaultAddr = $(if ($env:AGENTPLATFORM_VAULT_PORT) { "http://127.0.0.1:$($env:AGENTPLATFORM_VAULT_PORT)" } else { "http://127.0.0.1:6200" }),
    [string]$VaultToken = "devonly-seam-root-token",
    [string]$Mount = "secret",
    [string]$PathPrefix = "agentplatform",
    # Used only by Retire on the LLM ring, to check no row still needs the key being dropped.
    [string]$ConnectionString = "Server=.\SRI;Database=AgentPlatformDev;Trusted_Connection=True;TrustServerCertificate=True"
)
$ErrorActionPreference = 'Stop'
if ($VaultAddr -notmatch '^http://(127\.0\.0\.1|localhost)(:\d+)?$') { throw "This script is for the local dev vault only (got $VaultAddr)." }
$headers = @{ 'X-Vault-Token' = $VaultToken }
$url = "$VaultAddr/v1/$Mount/data/$PathPrefix/$Secret"

# Reads the ring as an ordered structure (keys and createdAt as ordered maps).
function Read-Ring {
    $v = (Invoke-RestMethod -Uri $url -Headers $headers).data.data.value | ConvertFrom-Json
    $keys = [ordered]@{}; foreach ($p in $v.keys.PSObject.Properties) { $keys[$p.Name] = $p.Value }
    $created = [ordered]@{}; if ($v.createdAt) { foreach ($p in $v.createdAt.PSObject.Properties) { $created[$p.Name] = $p.Value } }
    $retired = @(); if ($v.retired) { $retired = @($v.retired) }
    $gen = 0; if ($null -ne $v.generation) { $gen = [int]$v.generation }
    return [ordered]@{ active = [string]$v.active; generation = $gen; retired = $retired; createdAt = $created; keys = $keys }
}

# Writes the ring as a new vault version with rotatedAt set.
function Write-Ring($ring) {
    $out = [ordered]@{ active = $ring.active; generation = $ring.generation; rotatedAt = (Get-Date).ToUniversalTime().ToString('o') }
    if ($ring.retired.Count -gt 0) { $out.retired = @($ring.retired) }
    $out.createdAt = $ring.createdAt; $out.keys = $ring.keys
    $body = @{ data = @{ value = ($out | ConvertTo-Json -Compress -Depth 5) } } | ConvertTo-Json -Compress -Depth 5
    Invoke-RestMethod -Uri $url -Headers $headers -Method Post -ContentType 'application/json' -Body $body | Out-Null
}

# A new 32-byte random key, base64.
function New-Key { $b = New-Object byte[] 32; [System.Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($b); return [Convert]::ToBase64String($b) }

# A new id never used before in this ring (not held, not retired): <prefix>-<n>, continuing the highest number seen.
function New-KeyId($ring) {
    $all = @($ring.keys.Keys) + @($ring.retired)
    $nums = $all | ForEach-Object { if ($_ -match '-(\d+)$') { [int]$Matches[1] } } | Measure-Object -Maximum
    $prefix = if ($ring.active -match '^(.*)-\d+$') { $Matches[1] } else { 'key' }
    return "$prefix-$([int]$nums.Maximum + 1)"
}

# Prints the ring without key material.
function Show-Ring($ring, [string]$title) {
    Write-Host "==> $title" -ForegroundColor Cyan
    Write-Host ("    keys: {0}   active: {1}   generation: {2}   retired: {3}" -f (($ring.keys.Keys) -join ', '), $ring.active, $ring.generation, $(if ($ring.retired.Count) { $ring.retired -join ', ' } else { '(none)' }))
}

$ring = Read-Ring
Show-Ring $ring "$Secret now"
$now = (Get-Date).ToUniversalTime().ToString('o')
switch ($Step) {
    'Show' { return }
    'Add' {
        if ($ring.keys.Count -ge 2) { throw "The ring already holds two keys; use -Step Activate or -Step Retire." }
        $id = New-KeyId $ring
        $ring.keys[$id] = New-Key; $ring.createdAt[$id] = $now; $ring.generation++
        Write-Ring $ring; Show-Ring $ring "Added '$id' (not active yet)"
    }
    'Activate' {
        $other = @($ring.keys.Keys | Where-Object { $_ -ne $ring.active })
        if ($other.Count -ne 1) { throw "Activate needs exactly one non-active key in the ring (found $($other.Count)); run -Step Add first." }
        $ring.active = $other[0]; $ring.generation++
        Write-Ring $ring; Show-Ring $ring "Activated '$($ring.active)'"
    }
    'Rewrap' {
        if ($Secret -ne 'llm/provider-kek-ring') { throw "Rewrap applies to llm/provider-kek-ring (artifacts use the Runner's --rewrap-artifact-keys)." }
        # The maintenance process reads the ring from the vault at start, so it uses the active key just written; it does not listen.
        $repo = Split-Path $PSScriptRoot -Parent
        $envNames = 'Secrets__Provider', 'Secrets__HashiCorp__Address', 'Secrets__HashiCorp__AuthMethod', 'Secrets__HashiCorp__Token', 'ASPNETCORE_ENVIRONMENT', 'DOTNET_ENVIRONMENT'
        $saved = @{}; foreach ($n in $envNames) { $saved[$n] = [Environment]::GetEnvironmentVariable($n) }
        try {
            $env:Secrets__Provider = 'HashiCorp'; $env:Secrets__HashiCorp__Address = $VaultAddr; $env:Secrets__HashiCorp__AuthMethod = 'Token'
            $env:Secrets__HashiCorp__Token = $VaultToken; $env:ASPNETCORE_ENVIRONMENT = 'Development'; $env:DOTNET_ENVIRONMENT = 'Development'
            Write-Host "==> Re-encrypting stored provider keys onto '$($ring.active)' (Platform API --rotate-provider-keys)" -ForegroundColor Cyan
            & dotnet run --project (Join-Path $repo 'src\PlatformApi\AgentPlatform.PlatformApi') --no-build --no-launch-profile -- --rotate-provider-keys 2>&1 |
                ForEach-Object { "$_" } | Where-Object { $_ -match 'ProviderKeyMaintenance' } | ForEach-Object { '    ' + ($_ -replace '^.*\|ProviderKeyMaintenance\|trace=\|span=\|', '') }
            if ($LASTEXITCODE -ne 0) { throw "--rotate-provider-keys exited with $LASTEXITCODE (1: rows remain on another key or could not be decrypted)." }
        } finally { foreach ($n in $envNames) { [Environment]::SetEnvironmentVariable($n, $saved[$n]) } }
        return
    }
    'Retire' {
        $old = @($ring.keys.Keys | Where-Object { $_ -ne $ring.active })
        if ($old.Count -ne 1) { throw "Retire needs exactly one non-active key in the ring (found $($old.Count))." }
        $old = $old[0]
        if ($Secret -eq 'llm/provider-kek-ring') {
            $sql = "SET NOCOUNT ON; SELECT (SELECT COUNT(*) FROM llm.TenantProviderKeys WHERE KekId = N'$old') + (SELECT COUNT(*) FROM llm.ProjectProviderKeys WHERE KekId = N'$old');"
            $left = [int]((sqlcmd -S ($ConnectionString -replace '^Server=([^;]+);.*$', '$1') -E -d ($ConnectionString -replace '^.*Database=([^;]+);.*$', '$1') -h -1 -W -Q $sql) | Select-Object -First 1)
            if ($left -gt 0) { throw "$left provider-key row(s) are still encrypted under '$old'. Re-encrypt them first (Platform API --rotate-provider-keys), then retire." }
            Write-Host "    No provider-key rows remain under '$old'."
        }
        $id = New-KeyId $ring
        $ring.keys.Remove($old); $ring.createdAt.Remove($old)
        $ring.keys[$id] = New-Key; $ring.createdAt[$id] = $now
        if ($ring.retired -notcontains $old) { $ring.retired = @($ring.retired) + $old }
        $ring.generation++
        Write-Ring $ring; Show-Ring $ring "Retired '$old'; new secondary '$id'"
    }
}
Write-Host "    Hosts pick this up within Secrets:RefreshInterval (default 5 minutes) or on restart."
