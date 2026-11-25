# dev-logins.ps1: DEVELOPMENT ONLY helper, dot-sourced by dev-services-up.ps1 (and by the Credential Broker window it opens).
# Owns the git-ignored dev-logins file scripts\.logs\dev-logins.json: the SQL logins (and API keys) the local Credential Broker hands out
# in Development, so one command (dev-services-up.ps1) starts a Broker that can serve a connection test and a run, with no manual steps.
#
# File shape (never committed; scripts\.logs\ is git-ignored; add rows by hand):
#   { "logins": [ { "tenantId": "<guid>", "kind": "relational", "scope": "db-read", "username": "...", "password": "..." },
#                 { "tenantId": "<guid>", "kind": "httpapi",    "scope": "invoke",  "apiKey": "..." } ] }
# Each row becomes the Broker setting Secrets__Development__credentials/<tenant>/<kind>/<scope> in the Broker's process environment only.
#
# Functions: New-DevLoginsFile (create on first run, never overwrite), Get-DevLoginRows (read and validate), Import-DevLogins (set the
# Broker environment). No function prints a password, an API key or the JSON text; warnings name a row index only.

Set-StrictMode -Version Latest

# Creates the dev-logins file when it is absent; never overwrites an existing one. Seeds the demo lab reader when demo-lab\.local\demolab.env exists.
#
# Steps:
#   1. Return 'exists' without touching the file when it is already there.
#   2. Read DEMOLAB_READER_PASSWORD from the lab env file when that file exists; build the seed row for the Dev tenant (scope db-read).
#   3. Write the file (an empty list when there is no lab file) and return 'seeded' or 'empty'.
function New-DevLoginsFile {
    param([Parameter(Mandatory)][string]$Path, [Parameter(Mandatory)][string]$LabEnvPath)
    if (Test-Path $Path) { return 'exists' }
    $rows = @()
    $result = 'empty'
    if (Test-Path $LabEnvPath) {
        $line = Select-String -Path $LabEnvPath -Pattern '^DEMOLAB_READER_PASSWORD=' | Select-Object -First 1
        if ($line) {
            $rows += [ordered]@{ tenantId = '11111111-1111-1111-1111-111111111111'; kind = 'relational'; scope = 'db-read'; username = 'demolab_reader'; password = ($line.Line -split '=', 2)[1] }
            $result = 'seeded'
        }
    }
    $dir = Split-Path -Parent $Path
    if (-not (Test-Path $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
    ([ordered]@{ logins = @($rows) } | ConvertTo-Json -Depth 4) | Set-Content -Path $Path -Encoding utf8
    return $result
}

# Reads the dev-logins file and returns the valid rows as objects with Name (the secret name) and Json (the credential JSON).
#
# Steps:
#   1. Return nothing when the file is missing or is not valid JSON (one warning, no content shown).
#   2. For each row validate tenantId (GUID), kind (^[a-z0-9][a-z0-9-]{0,38}$), scope (^[a-z0-9][a-z0-9.-]{0,39}$) and the fields
#      (username+password, or apiKey). A bad row is skipped with a warning naming its index only.
#   3. Return Name = credentials/<tenant lower>/<kind lower>/<scope lower> and Json = the compact credential JSON.
function Get-DevLoginRows {
    param([Parameter(Mandatory)][string]$Path)
    if (-not (Test-Path $Path)) { return @() }
    try { $doc = Get-Content $Path -Raw | ConvertFrom-Json } catch { Write-Warning "dev-logins.json is not valid JSON; no dev logins loaded."; return @() }
    if (-not $doc -or -not $doc.PSObject.Properties['logins']) { return @() }
    $out = @()
    $index = -1
    foreach ($row in @($doc.logins)) {
        $index++
        $props = @($row.PSObject.Properties.Name)
        $tenant = if ($props -contains 'tenantId') { [string]$row.tenantId } else { '' }
        $kind = if ($props -contains 'kind') { ([string]$row.kind).ToLowerInvariant() } else { '' }
        $scope = if ($props -contains 'scope') { ([string]$row.scope).ToLowerInvariant() } else { '' }
        $guid = [guid]::Empty
        if (-not [guid]::TryParse($tenant, [ref]$guid)) { Write-Warning "dev-logins.json row ${index}: tenantId is not a GUID; skipped."; continue }
        if ($kind -notmatch '^[a-z0-9][a-z0-9-]{0,38}$') { Write-Warning "dev-logins.json row ${index}: kind is not valid; skipped."; continue }
        if ($scope -notmatch '^[a-z0-9][a-z0-9.-]{0,39}$') { Write-Warning "dev-logins.json row ${index}: scope is not valid; skipped."; continue }
        if (($props -contains 'username') -and ($props -contains 'password') -and $row.username -and $row.password) {
            $json = @{ username = [string]$row.username; password = [string]$row.password } | ConvertTo-Json -Compress
        } elseif (($props -contains 'apiKey') -and $row.apiKey) {
            $json = @{ apiKey = [string]$row.apiKey } | ConvertTo-Json -Compress
        } else {
            Write-Warning "dev-logins.json row ${index}: needs username and password, or apiKey; skipped."; continue
        }
        $out += [pscustomobject]@{ Name = ('credentials/{0}/{1}/{2}' -f $guid.ToString('D').ToLowerInvariant(), $kind, $scope); Json = $json }
    }
    return $out
}

# Sets the Credential Broker's Development secret provider and one Secrets__Development__<name> variable per valid row, in THIS process only.
# Call it inside the Broker's own window so nothing is left in the parent shell. Returns the number of logins set.
#
# Steps:
#   1. Read the valid rows with Get-DevLoginRows.
#   2. When there is at least one, set Secrets__Provider=Development and one environment variable per row (the name contains '/', so Set-Item env: is used).
#   3. Return the count.
function Import-DevLogins {
    param([Parameter(Mandatory)][string]$Path)
    $rows = @(Get-DevLoginRows -Path $Path)
    if ($rows.Count -gt 0) {
        $env:Secrets__Provider = 'Development'
        foreach ($r in $rows) { Set-Item -Path ("env:Secrets__Development__{0}" -f $r.Name) -Value $r.Json }
    }
    return $rows.Count
}
