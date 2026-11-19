<#
.SYNOPSIS
    Resets the AP demo lab to its freshly seeded state and leaves it running. DEVELOPMENT ONLY.
.DESCRIPTION
    File: demo-lab-reset.ps1. Steps: delete all mail through the mail server API (restarting the container if that
    fails), for both mailboxes (ap-invoices and ap-notifications); delete the portal invoice folders and the sent folder;
    reseed DemoLabErp with --reset (empties ap.ApprovedPayments too), then re-apply the read-only and payments-writer logins
    (the ERP API reads live data so it needs no restart).
.PARAMETER UseContainerSql
    The lab uses the SQL container instead of .\SRI.
#>
[CmdletBinding()]
param([switch]$UseContainerSql)

. (Join-Path $PSScriptRoot 'demo-lab-common.ps1')

# Deletes the contents of a folder under demo-lab/.local (refuses any other location) and recreates it empty.
# Steps: resolve the full path, require it to be inside .local, remove its children.
function Clear-LabFolder {
    param([string]$Path)
    $full = [System.IO.Path]::GetFullPath($Path)
    if (-not $full.StartsWith([System.IO.Path]::GetFullPath($script:LocalDir) + '\')) { throw "Refusing to clear $full (outside demo-lab/.local)." }
    if (Test-Path $full) { Get-ChildItem $full -Force | Remove-Item -Recurse -Force }
    else { New-Item -ItemType Directory -Force -Path $full | Out-Null }
    Write-Step "cleared $full"
}

Write-Step "repo root: $script:RepoRoot"
if (Wait-Port -Port $script:MailUiPort -TimeoutSec 5) {
    $okInbox = Clear-MailMessages
    $okNotify = Clear-MailMessages -Mailbox 'ap-notifications'
    if ($okInbox -and $okNotify) { Write-Step "mail cleared (inbox now $(Get-MailCount), notifications now $(Get-MailCount -Mailbox 'ap-notifications'))" }
    else {
        Write-Step 'mail delete-all failed, restarting the mail container'
        Invoke-LabCompose -Profiles @('demo-lab') -ComposeArgs @('restart', 'demolab-mail')
        if (-not (Wait-Http -Url "$script:MailApi/api/version" -TimeoutSec 60)) { throw 'Mail server did not come back within 60 seconds.' }
    }
} else { Write-Step 'mail server not running: mail not cleared' }

Clear-LabFolder (Join-Path $script:LocalDir 'portal\invoices')
Clear-LabFolder (Join-Path $script:LocalDir 'sent')

Assert-LabDatabase $script:DatabaseName
$admin = Get-AdminConnection -UseContainerSql:$UseContainerSql -Database $script:DatabaseName
Write-Step 'reseeding the ERP database (--reset)'
# The admin connection goes to the tool through the environment, not the command line (which other processes can read).
$secrets = Read-LabEnv
$prevAdmin = $env:DEMOLAB_ERP_ADMIN_CONNECTION
$prevReader = $env:DEMOLAB_READER_PASSWORD
$prevWriter = $env:DEMOLAB_PAYMENTS_WRITER_PASSWORD
$env:DEMOLAB_ERP_ADMIN_CONNECTION = $admin
try {
    Invoke-LabTool 'erp-db' @('seed', '--reset')
    # Re-apply both logins: idempotent, and it recreates ap.ApprovedPayments' grants if the schema was reset.
    $env:DEMOLAB_READER_PASSWORD = $secrets['DEMOLAB_READER_PASSWORD']
    Invoke-LabTool 'erp-db' @('readonly-login')
    $env:DEMOLAB_PAYMENTS_WRITER_PASSWORD = $secrets['DEMOLAB_PAYMENTS_WRITER_PASSWORD']
    Invoke-LabTool 'erp-db' @('payments-login')
} finally { $env:DEMOLAB_ERP_ADMIN_CONNECTION = $prevAdmin; $env:DEMOLAB_READER_PASSWORD = $prevReader; $env:DEMOLAB_PAYMENTS_WRITER_PASSWORD = $prevWriter }
Write-Step 'reset complete; the lab is still running'
