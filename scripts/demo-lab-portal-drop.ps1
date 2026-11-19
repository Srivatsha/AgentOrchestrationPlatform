<#
.SYNOPSIS
    Generates N invoice PDFs and drops them into the supplier portal's invoice folders. DEVELOPMENT ONLY.
.DESCRIPTION
    File: demo-lab-portal-drop.ps1. Steps: run the generator with a new batch token into demo-lab/.local/sent/<batch>/;
    copy each PDF into demo-lab/.local/portal/invoices/<VENDORCODE>/; merge the batch manifest into the portal's
    root manifest.json (entries keyed by file name, so earlier drops stay listed). The portal rescans on every request.
.PARAMETER Count
    Number of invoices (1 to 1000; default 20).
.PARAMETER Seed
    Generator seed (default: derived from the clock).
.PARAMETER PerMinute
    Paced drop: at most this many invoices per minute (positive). Default: unpaced. The PDFs are generated at once; only the
    copy into the portal folders is paced, so the portal list grows over time.
.PARAMETER UseContainerSql
    The lab uses the SQL container instead of .\SRI.
#>
[CmdletBinding()]
param([ValidateRange(1, 1000)][int]$Count = 20, [int]$Seed = 0, [ValidateRange(1, 1000000)][int]$PerMinute, [switch]$UseContainerSql)

. (Join-Path $PSScriptRoot 'demo-lab-common.ps1')

if ($Seed -eq 0) { $Seed = [int](Get-Date).ToString('HHmmss') }
$batch = New-BatchToken
$outDir = Join-Path $script:LocalDir "sent\$batch"
$invoiceDir = Join-Path $script:LocalDir 'portal\invoices'
New-Item -ItemType Directory -Force -Path $invoiceDir | Out-Null

New-InvoiceBatch -Count $Count -Seed $Seed -OutDir $outDir -UseContainerSql:$UseContainerSql -Batch $batch | Out-Null
$new = Read-Manifest (Join-Path $outDir 'manifest.json')

# Merge manifests first (so a paced drop is enriched as files arrive): keep earlier entries whose PDFs still exist,
# replace same-named files, add the new ones.
$rootManifest = Join-Path $invoiceDir 'manifest.json'
$merged = @{}
foreach ($old in (Read-Manifest $rootManifest)) {
    if (Test-Path (Join-Path (Join-Path $invoiceDir $old.vendorCode) $old.file)) { $merged[$old.file] = $old }
}
foreach ($e in $new) { $merged[$e.file] = $e }
ConvertTo-Json -InputObject @($merged.Values) -Depth 8 | Set-Content -Path $rootManifest -Encoding utf8

$paced = $PSBoundParameters.ContainsKey('PerMinute')
$clock = [System.Diagnostics.Stopwatch]::StartNew()
if ($paced) { Write-Step "paced drop: $PerMinute per minute (about $([math]::Ceiling($new.Count * 60.0 / $PerMinute)) s for $($new.Count))" }
$i = 0
foreach ($e in $new) {
    if ($paced) { Wait-ForPace -Clock $clock -Index $i -PerMinute $PerMinute }
    $dest = Join-Path $invoiceDir $e.vendorCode
    New-Item -ItemType Directory -Force -Path $dest | Out-Null
    Copy-Item -Path (Join-Path $outDir $e.file) -Destination (Join-Path $dest $e.file) -Force
    $i++
}

Write-Step "dropped $($new.Count) invoices into $invoiceDir"
Write-Host 'Per vendor (portal account):'
$new | Group-Object vendorCode | Sort-Object Name | ForEach-Object { Write-Host ("  {0,-8} {1}" -f $_.Name, $_.Count) }
Write-Host 'Invoices by case type:'
$new | Group-Object caseType | Sort-Object Name | ForEach-Object { Write-Host ("  {0,-20} {1}" -f $_.Name, $_.Count) }
Write-Host "Manifest (answer key): $(Join-Path $outDir 'manifest.json')"
Write-Host "Portal: $script:PortalUrl (supplier1..supplier4 map to V1001..V1004)"
