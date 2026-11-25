<#
.SYNOPSIS
    Stops the AP demo lab. DEVELOPMENT ONLY.
.DESCRIPTION
    File: demo-lab-down.ps1. Stops the ERP API, portal and IMAPS proxy by their PID files (never by name), stops and removes the
    lab containers (both profiles), and keeps the DemoLabErp database unless -DropDatabase is given.
.PARAMETER RemoveData
    Also remove the container volumes (docker compose down -v).
.PARAMETER DropDatabase
    Drop the lab database (DemoLabErp, or the DEMOLAB_DATABASE test database) and its demolab_reader and payments writer logins on the local instance (or the container, if running).
.PARAMETER UseContainerSql
    With -DropDatabase: drop from the SQL container instead of .\SRI.
#>
[CmdletBinding()]
param([switch]$RemoveData, [switch]$DropDatabase, [switch]$UseContainerSql)

. (Join-Path $PSScriptRoot 'demo-lab-common.ps1')

Write-Step "repo root: $script:RepoRoot"
Stop-LabProcess 'erp-api'
Stop-LabProcess 'supplier-portal'
Stop-LabProcess 'imaps-proxy'

if (Get-Command docker -ErrorAction SilentlyContinue) {
    $null = & docker info --format '{{.ServerVersion}}' 2>$null
    if ($LASTEXITCODE -eq 0) {
        Write-Step 'stopping containers'
        $down = @('down', '--remove-orphans')
        if ($RemoveData) { $down += '-v' }
        Invoke-LabCompose -Profiles @('demo-lab', 'demo-lab-mssql') -ComposeArgs $down
    } else { Write-Step 'docker engine not running: containers not touched' }
}

if ($DropDatabase) {
    Assert-LabDatabase $script:DatabaseName
    $admin = Get-AdminConnection -UseContainerSql:$UseContainerSql
    Write-Step "dropping database $($script:DatabaseName)"
    Invoke-SqlScalar $admin "IF DB_ID(N'$($script:DatabaseName)') IS NOT NULL BEGIN ALTER DATABASE [$($script:DatabaseName)] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [$($script:DatabaseName)]; END" | Out-Null
    # The login names are constants from demo-lab-common.ps1 (fixed names, or test-suffixed ones for DemoLabErpTest_* labs).
    foreach ($login in @($script:ReaderLogin, $script:WriterLogin)) {
        Invoke-SqlScalar $admin "IF SUSER_ID(N'$login') IS NOT NULL DROP LOGIN [$login]" | Out-Null
    }
} else {
    Write-Step "database $($script:DatabaseName) kept (use -DropDatabase to remove it)"
}
Write-Step 'lab is down'
