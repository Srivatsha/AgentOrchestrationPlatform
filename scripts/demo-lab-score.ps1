<#
.SYNOPSIS
    Scores the AP workflow's run outcomes against the invoice generator's manifest.json. DEVELOPMENT ONLY.
.DESCRIPTION
    File: demo-lab-score.ps1. Runs the lab scorer (demo-lab/scoring) and prints routing accuracy per case type, reason code accuracy,
    extraction field accuracy, touchless rate and approver override rate; writes the machine-readable summary JSON (default
    demo-lab/.local/score/summary.json). The outcome file format is described in demo-lab/scoring/OUTCOME-FORMAT.md; a sample is in
    demo-lab/scoring/sample-outcomes.json. Missing invoices count as wrong and are listed. With -FromPayments the outcomes come from
    the rows of ap.ApprovedPayments (read through the read-only demolab_reader login) instead of a file.
    Steps: resolve the manifest (newest demo-lab/.local/sent/<batch>/manifest.json when not given), build the scorer (Release) and run its dll, and pass the read-only connection only to the child process when -FromPayments is used.
.PARAMETER Manifest
    Path of the manifest.json to score against (default: the newest batch under demo-lab/.local/sent).
.PARAMETER Outcomes
    Path of the outcome file (JSON). Required unless -FromPayments is given.
.PARAMETER FromPayments
    Read the outcomes from ap.ApprovedPayments (only approved payments are recorded, so rejected or waiting invoices count as missing).
.PARAMETER Summary
    Where to write the summary JSON (default demo-lab/.local/score/summary.json).
.PARAMETER UseContainerSql
    The lab uses the SQL container instead of .\SRI (only matters with -FromPayments).
.EXAMPLE
    scripts\demo-lab-score.ps1 -Outcomes demo-lab\scoring\sample-outcomes.json -Manifest demo-lab\scoring\sample-manifest.json
#>
[CmdletBinding()]
param(
    [string]$Manifest = '',
    [string]$Outcomes = '',
    [switch]$FromPayments,
    [string]$Summary = '',
    [switch]$UseContainerSql
)

. (Join-Path $PSScriptRoot 'demo-lab-common.ps1')

if (-not $FromPayments -and -not $Outcomes) { throw 'Give -Outcomes <file> or -FromPayments.' }
if ($FromPayments -and $Outcomes) { throw 'Give either -Outcomes or -FromPayments, not both.' }

if (-not $Manifest) {
    $sent = Join-Path $script:LocalDir 'sent'
    $latest = $null
    if (Test-Path $sent) {
        $latest = Get-ChildItem -Path $sent -Directory | Where-Object { Test-Path (Join-Path $_.FullName 'manifest.json') } |
            Sort-Object LastWriteTime -Descending | Select-Object -First 1
    }
    if (-not $latest) { throw "No manifest found under $sent. Send invoices first or pass -Manifest." }
    $Manifest = Join-Path $latest.FullName 'manifest.json'
}
if (-not (Test-Path $Manifest)) { throw "Manifest not found: $Manifest" }
if (-not $Summary) { $Summary = Join-Path $script:LocalDir 'score\summary.json' }

$project = Join-Path $script:LabRoot 'scoring\AgentPlatform.DemoLab.Scoring.csproj'
$toolArgs = @('score', '--manifest', (Resolve-Path $Manifest).Path, '--summary', $Summary)
if ($FromPayments) { $toolArgs += '--from-payments' } else {
    if (-not (Test-Path $Outcomes)) { throw "Outcome file not found: $Outcomes" }
    $toolArgs += @('--outcomes', (Resolve-Path $Outcomes).Path)
}

Write-Step "scoring $Manifest"
$prev = $env:DEMOLAB_ERP_CONNECTION
if ($FromPayments) { $env:DEMOLAB_ERP_CONNECTION = Get-ReaderConnection -UseContainerSql:$UseContainerSql }
try {
    & dotnet build $project -c Release --nologo -v q | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'Building the scorer failed.' }
    $dll = Join-Path $script:LabRoot 'scoring\bin\Release\net8.0\AgentPlatform.DemoLab.Scoring.dll'
    & dotnet $dll @toolArgs
    if ($LASTEXITCODE -ne 0) { throw "The scorer failed with exit code $LASTEXITCODE." }
} finally { $env:DEMOLAB_ERP_CONNECTION = $prev }
