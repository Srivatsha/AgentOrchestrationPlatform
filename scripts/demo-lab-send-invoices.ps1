<#
.SYNOPSIS
    Generates N invoice PDFs and emails them to the AP inbox of the lab mail server. DEVELOPMENT ONLY.
.DESCRIPTION
    File: demo-lab-send-invoices.ps1. Steps: run the generator with a new batch token into demo-lab/.local/sent/<batch>/;
    send each PDF by SMTP (127.0.0.1:6625) to ap-invoices@demo.local from a per-vendor address; print counts per case type
    and the manifest path (the expected-outcome answer key); verify delivery through the mail server API.
.PARAMETER Count
    Number of invoices (1 to 1000; default 20).
.PARAMETER Seed
    Generator seed (default: derived from the clock so each send differs).
.PARAMETER PerMinute
    Paced delivery: at most this many emails per minute (positive; sends are scheduled evenly). Default: unpaced.
.PARAMETER UseContainerSql
    The lab uses the SQL container instead of .\SRI.
.EXAMPLE
    scripts\demo-lab-send-invoices.ps1 -Count 500 -PerMinute 60
#>
[CmdletBinding()]
param([ValidateRange(1, 1000)][int]$Count = 20, [int]$Seed = 0, [ValidateRange(1, 1000000)][int]$PerMinute, [switch]$UseContainerSql)

. (Join-Path $PSScriptRoot 'demo-lab-common.ps1')

# Converts a vendor name into a mail-safe domain label such as "acme-supplies".
function ConvertTo-MailSlug {
    param([string]$Name)
    $s = ($Name.ToLowerInvariant() -replace '[^a-z0-9]+', '-').Trim('-')
    if ($s.Length -eq 0) { return 'vendor' }
    return $s
}

if ($Seed -eq 0) { $Seed = [int](Get-Date).ToString('HHmmss') }
$paced = $PSBoundParameters.ContainsKey('PerMinute')
if (-not (Wait-Port -Port $script:SmtpPort -TimeoutSec 5)) { throw "Mail server SMTP ($script:SmtpPort) is not reachable. Run scripts/demo-lab-up.ps1 first." }

$batch = New-BatchToken
$outDir = Join-Path $script:LocalDir "sent\$batch"
New-InvoiceBatch -Count $Count -Seed $Seed -OutDir $outDir -UseContainerSql:$UseContainerSql -Batch $batch | Out-Null
$manifestPath = Join-Path $outDir 'manifest.json'
$entries = Read-Manifest $manifestPath

$before = Get-MailCount
$smtp = New-Object System.Net.Mail.SmtpClient('127.0.0.1', $script:SmtpPort)
$smtp.Timeout = 30000
$sent = 0
$clock = [System.Diagnostics.Stopwatch]::StartNew()
if ($paced) { Write-Step "paced delivery: $PerMinute per minute (about $([math]::Ceiling($entries.Count * 60.0 / $PerMinute)) s for $($entries.Count))" }
foreach ($e in $entries) {
    if ($paced) { Wait-ForPace -Clock $clock -Index $sent -PerMinute $PerMinute }
    $pdf = Join-Path $outDir $e.file
    $from = New-Object System.Net.Mail.MailAddress("billing@$(ConvertTo-MailSlug $e.vendorName).example", $e.vendorName)
    $msg = New-Object System.Net.Mail.MailMessage
    $msg.From = $from
    $msg.To.Add($script:MailUser)
    $msg.Subject = "Invoice $($e.invoiceNumber) from $($e.vendorName)"
    $msg.Body = "Hello,`r`n`r`nPlease find attached invoice $($e.invoiceNumber) dated $($e.invoiceDate) for $($e.total) $($e.currency).`r`n`r`nKind regards,`r`nAccounts Receivable, $($e.vendorName)"
    $att = New-Object System.Net.Mail.Attachment($pdf, 'application/pdf')
    $msg.Attachments.Add($att)
    try { $smtp.Send($msg); $sent++ } finally { $msg.Dispose() }
}
Write-Step ("sent $sent of $($entries.Count) emails to $script:MailUser in {0:N1} s ({1:N0} per minute)" -f $clock.Elapsed.TotalSeconds, ($sent * 60.0 / [math]::Max($clock.Elapsed.TotalSeconds, 0.001)))
Write-Host 'Invoices by case type:'
$entries | Group-Object caseType | Sort-Object Name | ForEach-Object { Write-Host ("  {0,-20} {1}" -f $_.Name, $_.Count) }
Write-Host "Manifest (answer key): $manifestPath"

$after = Get-MailCount
if ($after -lt 0) { Write-Step 'could not read the mail server API to verify delivery' }
else { Write-Step "mail server inbox: $before before, $after after (expected +$sent); web UI $script:MailApi" }
if ($sent -ne $entries.Count) { throw "Only $sent of $($entries.Count) emails were sent." }
if ($after -ge 0 -and ($after - $before) -ne $sent) { throw "Delivery mismatch: expected +$sent messages, saw +$($after - $before)." }
