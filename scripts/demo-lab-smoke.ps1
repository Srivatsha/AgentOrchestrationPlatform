<#
.SYNOPSIS
    Smoke test of the running AP demo lab. DEVELOPMENT ONLY.
.DESCRIPTION
    File: demo-lab-smoke.ps1. Checks: ERP API health, vendors call with the API key (200) and without it (401), the
    OpenAPI document, portal login and one PDF download (dropping 12 invoices, repeated up to 8 times, until one of supplier1..4 has a PDF, then logging in as that account), then
    sends N invoices by email and confirms N new messages through the mail server API and through an IMAP login
    (LOGIN, SELECT INBOX, EXISTS count). Exits non-zero on the first failed check. The lab must be up.
.PARAMETER Count
    Invoices to email (default 20).
.PARAMETER UseContainerSql
    The lab uses the SQL container instead of .\SRI.
#>
[CmdletBinding()]
param([ValidateRange(1, 200)][int]$Count = 20, [switch]$UseContainerSql)

. (Join-Path $PSScriptRoot 'demo-lab-common.ps1')

$script:Failures = 0

# Records one check result: prints PASS or FAIL with a detail line and counts failures.
function Test-Check {
    param([string]$Name, [bool]$Ok, [string]$Detail = '')
    if ($Ok) { Write-Host "PASS  $Name  $Detail" } else { Write-Host "FAIL  $Name  $Detail"; $script:Failures++ }
}

# Returns the HTTP status code of a GET (also for 4xx/5xx), with optional headers.
function Get-Status {
    param([string]$Url, [hashtable]$Headers = @{})
    try { return [int](Invoke-WebRequest -Uri $Url -Headers $Headers -UseBasicParsing -TimeoutSec 15).StatusCode }
    catch [System.Net.WebException] { if ($_.Exception.Response) { return [int]$_.Exception.Response.StatusCode } else { return 0 } }
}

$secrets = Read-LabEnv
$key = @{ 'X-Api-Key' = $secrets['DEMOLAB_ERP_API_KEY'] }

# ERP API
$h = Invoke-RestMethod "$script:ErpUrl/api/v1/health" -TimeoutSec 15
Test-Check 'ERP health' ($h.status -eq 'ok' -and $h.database -eq 'reachable') "status=$($h.status) database=$($h.database)"
Test-Check 'vendors with key' ((Get-Status "$script:ErpUrl/api/v1/vendors?pageSize=1" $key) -eq 200) 'HTTP 200 expected'
Test-Check 'vendors without key refused' ((Get-Status "$script:ErpUrl/api/v1/vendors?pageSize=1") -eq 401) 'HTTP 401 expected'
$oa = Invoke-RestMethod "$script:ErpUrl/openapi.json" -TimeoutSec 15
Test-Check 'OpenAPI document' ($null -ne $oa.openapi -and @($oa.paths.PSObject.Properties).Count -gt 0) "openapi=$($oa.openapi) paths=$(@($oa.paths.PSObject.Properties).Count)"
Test-Check 'payments list with key' ((Get-Status "$script:ErpUrl/api/v1/payments?pageSize=1" $key) -eq 200) 'HTTP 200 expected'
Test-Check 'payments list without key refused' ((Get-Status "$script:ErpUrl/api/v1/payments?pageSize=1") -eq 401) 'HTTP 401 expected'
Test-Check 'payment by unknown key is 404' ((Get-Status "$script:ErpUrl/api/v1/payments/smoke-no-such-key" $key) -eq 404) 'HTTP 404 expected'

# Portal: make sure at least one portal account (supplier1..supplier4 = V1001..V1004) has an invoice, then log in as
# that account and download one PDF. The drop picks vendors at random, so drop again (up to 8 attempts, pausing 2 s so
# each gets a new batch token and seed) until one of the four vendor folders holds a PDF; any account is a valid test.
$portalUser = ''
for ($attempt = 1; $attempt -le 8; $attempt++) {
    foreach ($n in 1..4) {
        $dir = Join-Path $script:LocalDir "portal\invoices\V100$n"
        if ((Test-Path $dir) -and @(Get-ChildItem $dir -Filter *.pdf).Count -gt 0) { $portalUser = "supplier$n"; break }
    }
    if ($portalUser) { break }
    Write-Step "no portal account (supplier1..4) has an invoice: dropping 12 invoices (attempt $attempt of 8)"
    & (Join-Path $PSScriptRoot 'demo-lab-portal-drop.ps1') -Count 12 -UseContainerSql:$UseContainerSql | Out-Null
    Start-Sleep -Seconds 2
}
if (-not $portalUser) { Write-Host 'FAIL  no portal account received an invoice after 8 drops'; exit 1 }
$login = Invoke-WebRequest "$script:PortalUrl/login" -SessionVariable web -UseBasicParsing -TimeoutSec 15
$csrf = [regex]::Match($login.Content, 'name="csrf" value="([^"]+)"').Groups[1].Value
$body = @{ csrf = $csrf; username = $portalUser; password = $secrets['DEMOLAB_PORTAL_PASSWORD'] }
$list = Invoke-WebRequest "$script:PortalUrl/login" -Method Post -Body $body -WebSession $web -UseBasicParsing -TimeoutSec 15
Test-Check 'portal login' ($list.BaseResponse.ResponseUri.AbsolutePath -eq '/invoices') "landed on $($list.BaseResponse.ResponseUri.AbsolutePath)"
$link = [regex]::Match($list.Content, 'href="(/download\?file=[^"]+)"').Groups[1].Value
Test-Check 'portal lists an invoice' ($link.Length -gt 0) $link
if ($link) {
    $pdf = Invoke-WebRequest "$script:PortalUrl$($link -replace '&amp;', '&')" -WebSession $web -UseBasicParsing -TimeoutSec 15
    $head = [System.Text.Encoding]::ASCII.GetString($pdf.Content, 0, 5)
    Test-Check 'portal PDF download' ($pdf.StatusCode -eq 200 -and $head -eq '%PDF-') "HTTP $($pdf.StatusCode), $($pdf.Content.Length) bytes, starts with $head"
}

# Mail: clear, send, then confirm through the API and through IMAP.
if (Clear-MailMessages) { Write-Step 'mail inbox cleared for a clean count' }
& (Join-Path $PSScriptRoot 'demo-lab-send-invoices.ps1') -Count $Count -UseContainerSql:$UseContainerSql | Out-Null
$api = Get-MailCount
Test-Check 'mail API count' ($api -eq $Count) "expected $Count, got $api"
$imap = -1
try { $imap = Get-ImapInboxCount -User $script:MailUser -Password $secrets['DEMOLAB_MAIL_PASSWORD'] } catch { Write-Host "IMAP error: $($_.Exception.Message)" }
Test-Check 'IMAP INBOX EXISTS' ($imap -eq $Count) "expected $Count, got $imap"

# Notifications mailbox: deliver one message to ap-notifications@demo.local, then read it back through the API and IMAP.
# It must land in its own mailbox and not in the AP inbox.
$null = Clear-MailMessages -Mailbox 'ap-notifications'
$note = New-Object System.Net.Mail.SmtpClient('127.0.0.1', $script:SmtpPort)
$note.Timeout = 30000
$nm = New-Object System.Net.Mail.MailMessage('workflow@demo.local', $script:NotifyUser, 'Smoke notification', 'Lab smoke test message.')
try { $note.Send($nm) } finally { $nm.Dispose(); $note.Dispose() }
$notifyApi = Get-MailCount -Mailbox 'ap-notifications'
Test-Check 'notifications mailbox API count' ($notifyApi -eq 1) "expected 1, got $notifyApi"
Test-Check 'AP inbox unchanged by the notification' ((Get-MailCount) -eq $Count) "expected $Count, got $(Get-MailCount)"
$notifyImap = -1
try { $notifyImap = Get-ImapInboxCount -User $script:NotifyUser -Password $secrets['DEMOLAB_NOTIFICATIONS_PASSWORD'] } catch { Write-Host "IMAP error: $($_.Exception.Message)" }
Test-Check 'notifications IMAP INBOX EXISTS' ($notifyImap -eq 1) "expected 1, got $notifyImap"

if ($script:Failures -gt 0) { Write-Host "SMOKE FAILED: $script:Failures check(s)"; exit 1 }
Write-Host 'SMOKE PASSED'
