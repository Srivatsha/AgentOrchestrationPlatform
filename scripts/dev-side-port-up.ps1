<#
.SYNOPSIS
    Starts (or restarts) the side-port copy of the platform: Platform API 8800, Credential Broker 8844, Console 5190, against
    AgentPlatformOwnerTest. DEVELOPMENT ONLY.
.DESCRIPTION
    File: scripts/dev-side-port-up.ps1. PowerShell 5.1 compatible.

    The side-port app runs from its own worktree (default C:\wt\m21) so the owner's main services (5000, 8443, 5173-5180,
    AgentPlatformDev) are never touched. It calls that worktree's scripts\dev-services-up.ps1, which closes its own earlier
    windows first, so running this again is a restart.

    Development-only settings it sets for this process tree only (never written to a repository file):
      - a Local artifact store, with a key-encryption key shared by the Runner and the Platform API. The key is generated once
        into the state folder and reused, so stored invoices stay readable across restarts. It is never printed.
      - the GreenMail SPKI pin for the Runner's email engine, read from the state folder when present.
      - a distinct Runner id, so the side Runner never claims as the owner's Runner.
    State folder: %LOCALAPPDATA%\Swyft\side-port (artifacts, artifact-kek.txt, greenmail-pin.txt), outside every repository.
.PARAMETER Worktree
    The worktree the side-port app runs from. Default: C:\wt\m21.
.PARAMETER UpdateToMaster
    Move the worktree to the current master (detached) before starting, so the app runs the latest merged code.
.PARAMETER ApiPort
    Platform API port. Default 8800.
.PARAMETER BrokerPort
    Credential Broker port. Default 8844 (8843 belongs to the AgentRunner test suite, 8443 to the owner).
.PARAMETER ConsolePort
    Console port. Default 5190.
.EXAMPLE
    powershell -NoProfile -File scripts\dev-side-port-up.ps1 -UpdateToMaster
#>

[CmdletBinding()]
param(
    [string]$Worktree = 'C:\wt\m21',
    [switch]$UpdateToMaster,
    [int]$ApiPort = 8800,
    [int]$BrokerPort = 8844,
    [int]$ConsolePort = 5190
)

$ErrorActionPreference = 'Stop'
$Database = 'AgentPlatformOwnerTest'

# Refuses the owner's ports so a typo can never collide with the main services.
# Steps: 1. collect the requested ports; 2. stop when any is 5000, 8443 or 5173-5180.
function Assert-SidePorts {
    foreach ($p in @($ApiPort, $BrokerPort, $ConsolePort)) {
        if ($p -eq 5000 -or $p -eq 8443 -or ($p -ge 5173 -and $p -le 5180)) {
            throw "Port $p belongs to the owner's main services. Pick a side port (defaults: 8800, 8844, 5190)."
        }
    }
}

# Returns the content of a state file, creating a random 32-byte base64 key in it first when it is missing.
# Steps: 1. create the file with a new key when absent; 2. return the trimmed content.
function Get-OrCreateKey {
    param([string]$Path)
    if (-not (Test-Path $Path)) {
        $bytes = New-Object byte[] 32
        [System.Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($bytes)
        Set-Content -Path $Path -Value ([Convert]::ToBase64String($bytes)) -Encoding ascii -NoNewline
    }
    return (Get-Content $Path -Raw).Trim()
}

Assert-SidePorts
if (-not (Test-Path (Join-Path $Worktree 'scripts\dev-services-up.ps1'))) {
    throw "No worktree at $Worktree. Create one with: git worktree add $Worktree master --detach"
}

if ($UpdateToMaster) {
    Write-Host "[side-port] Moving $Worktree to master"
    git -C $Worktree checkout --detach master
    if ($LASTEXITCODE -ne 0) { throw "Could not move $Worktree to master (local changes?)." }
}
Write-Host ("[side-port] Code: " + (git -C $Worktree log --oneline -1))

$state = Join-Path $env:LOCALAPPDATA 'Swyft\side-port'
New-Item -ItemType Directory -Force (Join-Path $state 'artifacts') | Out-Null

$env:MSBUILDDISABLENODEREUSE = '1'
$env:Artifacts__Backend = 'Local'
$env:Artifacts__Local__Root = (Join-Path $state 'artifacts')
$env:Artifacts__Encryption__KeyEncryptionKeys__sidedev1 = Get-OrCreateKey (Join-Path $state 'artifact-kek.txt')
$env:Artifacts__Encryption__ActiveKeyEncryptionKeyId = 'sidedev1'
$env:AgentRunner__RunnerId = 'side-runner-01'
$pin = Join-Path $state 'greenmail-pin.txt'
if (Test-Path $pin) {
    $env:EmailIntake__Development__PinnedSpkiSha256 = (Get-Content $pin -Raw).Trim()
} else {
    Write-Host "[side-port] No GreenMail pin at $pin; email steps to GreenMail will refuse its certificate."
}

$log = Join-Path $state 'side-port-up.log'
Write-Host "[side-port] Starting: API $ApiPort, Broker $BrokerPort, Console $ConsolePort, database $Database (log: $log)"
Push-Location $Worktree
try {
    & .\scripts\dev-services-up.ps1 -ApiPort $ApiPort -CredentialBrokerPort $BrokerPort -ConsolePort $ConsolePort -SkipMigrations `
        -ConnectionString "Server=.\SRI;Database=$Database;Trusted_Connection=True;TrustServerCertificate=True;" *> $log
} finally {
    Pop-Location
}
Get-Content $log -Tail 8
Write-Host "[side-port] Console: http://localhost:$ConsolePort"
