<#
.SYNOPSIS
    Shared helpers for the AP demo lab scripts (dot-source this file). DEVELOPMENT ONLY.
.DESCRIPTION
    File: demo-lab-common.ps1. Paths, env-file handling, process start/stop by PID file, bounded waits, the IMAP check and
    the mail-server API helpers used by scripts/demo-lab-*.ps1. Nothing here prints secrets. PowerShell 5.1 compatible.
#>

Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'
$env:MSBUILDDISABLENODEREUSE = '1'

$script:RepoRoot   = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$script:LabRoot    = Join-Path $script:RepoRoot 'demo-lab'
$script:LocalDir   = Join-Path $script:LabRoot '.local'
$script:RunDir     = Join-Path $script:LocalDir 'run'
$script:PublishDir = Join-Path $script:LocalDir 'publish'
$script:EnvFile    = Join-Path $script:LocalDir 'demolab.env'
$script:Compose    = Join-Path $script:RepoRoot 'docker-compose.demo-lab.yml'
# Side-by-side labs: every port, the compose project and the database can be overridden by environment variables so a second
# lab (for example from a worktree, on 66xx side ports) runs next to the owner's. Defaults are the owner's lab.
function Get-LabSetting {
    param([string]$Name, [string]$Default)
    $v = [Environment]::GetEnvironmentVariable($Name)
    if ([string]::IsNullOrWhiteSpace($v)) { return $Default }
    return $v
}
$script:ErpPort     = [int](Get-LabSetting 'DEMOLAB_ERP_PORT' '6610')
$script:PortalPort  = [int](Get-LabSetting 'DEMOLAB_PORTAL_PORT' '6620')
$script:SmtpPort    = [int](Get-LabSetting 'DEMOLAB_SMTP_PORT' '6625')
$script:ImapPort    = [int](Get-LabSetting 'DEMOLAB_IMAP_PORT' '6626')
$script:MailUiPort  = [int](Get-LabSetting 'DEMOLAB_MAIL_UI_PORT' '6627')
# IMAP over TLS (the lab's imaps-proxy in front of the plaintext IMAP port); the certificate and pin live in demo-lab/.local/imaps.
$script:ImapsPort   = [int](Get-LabSetting 'DEMOLAB_IMAPS_PORT' '6628')
$script:ImapsDir    = Join-Path $script:LocalDir 'imaps'
$script:SqlPort     = [int](Get-LabSetting 'DEMOLAB_SQL_PORT' '6633')
$script:ComposeProject = Get-LabSetting 'DEMOLAB_COMPOSE_PROJECT' 'demolab'
# The compose file reads these (a shell value wins over the env file), so publish them to this process.
$env:DEMOLAB_SMTP_PORT = "$script:SmtpPort"; $env:DEMOLAB_IMAP_PORT = "$script:ImapPort"; $env:DEMOLAB_MAIL_UI_PORT = "$script:MailUiPort"
$env:DEMOLAB_SQL_PORT = "$script:SqlPort"; $env:DEMOLAB_COMPOSE_PROJECT = $script:ComposeProject
$script:MailApi    = "http://127.0.0.1:$script:MailUiPort"
$script:ErpUrl     = "http://127.0.0.1:$script:ErpPort"
$script:PortalUrl  = "http://127.0.0.1:$script:PortalPort"
$script:MailUser   = 'ap-invoices@demo.local'
$script:NotifyUser = 'ap-notifications@demo.local'
$script:DatabaseName = Get-LabSetting 'DEMOLAB_DATABASE' 'DemoLabErp'
# SQL logins are server-wide, so a test database gets its own test-suffixed logins and never alters the real ones.
$script:ReaderLogin = 'demolab_reader'
$script:WriterLogin = 'demolab_payments_writer'
if ($script:DatabaseName -ne 'DemoLabErp') {
    $suffix = ($script:DatabaseName -replace '^DemoLabErpTest_', '' -replace '[^A-Za-z0-9]', '').ToLowerInvariant()
    if ($suffix.Length -gt 12) { $suffix = $suffix.Substring(0, 12) }
    if ($suffix.Length -eq 0) { $suffix = 'x' }
    $script:ReaderLogin = "demolab_reader_test_$suffix"
    $script:WriterLogin = "demolab_payments_writer_test_$suffix"
}
$env:DEMOLAB_READER_LOGIN = $script:ReaderLogin
$env:DEMOLAB_PAYMENTS_WRITER_LOGIN = $script:WriterLogin
$script:ForbiddenDatabases = @('AgentPlatformDev', 'AgentPlatformOwnerTest', 'master', 'model', 'msdb', 'tempdb')

# Prints a progress line with a common prefix.
function Write-Step {
    param([string]$Message)
    Write-Host "[demo-lab] $Message"
}

# Reads demo-lab/.local/demolab.env into a hashtable (empty when absent). Values are never printed.
# Steps: read lines, skip blanks and comments, split on the first '='.
function Read-LabEnv {
    $result = @{}
    if (Test-Path $script:EnvFile) {
        foreach ($line in Get-Content $script:EnvFile) {
            $t = $line.Trim()
            if ($t.Length -eq 0 -or $t.StartsWith('#')) { continue }
            $i = $t.IndexOf('=')
            if ($i -gt 0) { $result[$t.Substring(0, $i)] = $t.Substring($i + 1) }
        }
    }
    return $result
}

# Appends KEY=VALUE to demolab.env when the key is missing (used for the mail password, which the Backend tool does not know).
# Steps: read the file, return when the key exists, otherwise append a random 24-character alphanumeric value.
function Ensure-LabSecret {
    param([string]$Name)
    $vals = Read-LabEnv
    if ($vals.ContainsKey($Name)) { return }
    $chars = 'ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789'.ToCharArray()
    $bytes = New-Object byte[] 24
    $rng = [System.Security.Cryptography.RandomNumberGenerator]::Create()
    $rng.GetBytes($bytes)
    $value = -join ($bytes | ForEach-Object { $chars[$_ % $chars.Length] })
    Add-Content -Path $script:EnvFile -Value "$Name=$value" -Encoding ascii
}

# Returns one secret value from demolab.env or throws a clear message.
function Get-LabSecret {
    param([string]$Name)
    $vals = Read-LabEnv
    if (-not $vals.ContainsKey($Name)) { throw "Secret $Name not found in $script:EnvFile. Run scripts/demo-lab-up.ps1 first." }
    return $vals[$Name]
}

# Throws when the database name is not the lab database (guards against touching anything else). Only DemoLabErp and
# throwaway DemoLabErpTest_<letters, digits, underscores> names pass (the DEMOLAB_DATABASE override cannot name any other database).
function Assert-LabDatabase {
    param([string]$Name)
    $allowed = ($Name -ceq 'DemoLabErp') -or ($Name -cmatch '^DemoLabErpTest_[A-Za-z0-9_]{1,40}$')
    if (-not $allowed -or $Name -ne $script:DatabaseName -or $script:ForbiddenDatabases -contains $Name) {
        throw "Refusing to touch database '$Name': the lab only uses DemoLabErp (or DemoLabErpTest_*), and this run is configured for $script:DatabaseName."
    }
}

# Builds the admin connection string for the chosen SQL server (local Windows auth, or the sa container on 6633).
function Get-AdminConnection {
    param([switch]$UseContainerSql, [string]$Database = 'master')
    if ($UseContainerSql) {
        $pw = Get-LabSecret 'MSSQL_SA_PASSWORD'
        return "Server=127.0.0.1,$script:SqlPort;Database=$Database;User Id=sa;Password=$pw;TrustServerCertificate=True;Encrypt=True;Connect Timeout=15"
    }
    return "Server=.\SRI;Database=$Database;Integrated Security=True;TrustServerCertificate=True;Encrypt=True;Connect Timeout=15"
}

# Builds the read-only connection string (demolab_reader) used by the ERP API and the generator.
function Get-ReaderConnection {
    param([switch]$UseContainerSql)
    $pw = Get-LabSecret 'DEMOLAB_READER_PASSWORD'
    $server = if ($UseContainerSql) { "127.0.0.1,$script:SqlPort" } else { '.\SRI' }
    return "Server=$server;Database=$script:DatabaseName;User Id=$script:ReaderLogin;Password=$pw;TrustServerCertificate=True;Encrypt=True;Connect Timeout=15"
}

# Runs one SQL statement against a connection string and returns the scalar result.
function Invoke-SqlScalar {
    param([string]$ConnectionString, [string]$Sql)
    $conn = New-Object System.Data.SqlClient.SqlConnection $ConnectionString
    try {
        $conn.Open()
        $cmd = $conn.CreateCommand()
        $cmd.CommandText = $Sql
        $cmd.CommandTimeout = 120
        return $cmd.ExecuteScalar()
    } finally { $conn.Dispose() }
}

# Waits until a TCP port accepts connections or the timeout passes. Returns $true when it did.
# Steps: loop with a 1 second TcpClient attempt (the connect timeout is the pause), stop at the deadline.
function Wait-Port {
    param([string]$HostName = '127.0.0.1', [int]$Port, [int]$TimeoutSec = 60)
    $deadline = (Get-Date).AddSeconds($TimeoutSec)
    while ((Get-Date) -lt $deadline) {
        $client = New-Object System.Net.Sockets.TcpClient
        try {
            $iar = $client.BeginConnect($HostName, $Port, $null, $null)
            if ($iar.AsyncWaitHandle.WaitOne(1000) -and $client.Connected) { $client.EndConnect($iar); return $true }
        } catch { } finally { $client.Close() }
        [void][System.Threading.Thread]::CurrentThread.Join(500)
    }
    return $false
}

# Waits until an HTTP GET returns 200 or the timeout passes. Returns $true when it did.
function Wait-Http {
    param([string]$Url, [int]$TimeoutSec = 60)
    $deadline = (Get-Date).AddSeconds($TimeoutSec)
    while ((Get-Date) -lt $deadline) {
        try {
            $r = Invoke-WebRequest -Uri $Url -UseBasicParsing -TimeoutSec 3
            if ($r.StatusCode -eq 200) { return $true }
        } catch { }
        [void][System.Threading.Thread]::CurrentThread.Join(700)
    }
    return $false
}

# Starts a published lab app as a hidden background process with its environment set, a log file and a PID file.
# Steps: skip when the PID file names a live process; set env vars for the child only (restored afterwards);
# ShellExecute a hidden "cmd /c dotnet app >> log 2>&1" (ShellExecute does not hand the caller's pipes to the child, so
# a piped or captured caller does not wait for the server to exit); write the cmd PID, whose process tree is the app.
function Start-LabProcess {
    param([string]$Name, [string]$Dll, [hashtable]$EnvVars)
    New-Item -ItemType Directory -Force -Path $script:RunDir | Out-Null
    $pidFile = Join-Path $script:RunDir "$Name.pid"
    if (Test-Path $pidFile) {
        $existing = Get-Process -Id ([int](Get-Content $pidFile)) -ErrorAction SilentlyContinue
        if ($existing) { Write-Step "$Name already running (pid $($existing.Id))"; return }
    }
    $saved = @{}
    foreach ($k in $EnvVars.Keys) { $saved[$k] = [Environment]::GetEnvironmentVariable($k); [Environment]::SetEnvironmentVariable($k, $EnvVars[$k]) }
    try {
        $log = Join-Path $script:RunDir "$Name.log"
        $psi = New-Object System.Diagnostics.ProcessStartInfo
        $psi.FileName = 'cmd.exe'
        $psi.Arguments = "/c `"dotnet `"$Dll`" >> `"$log`" 2>&1`""
        $psi.WorkingDirectory = Split-Path $Dll
        $psi.UseShellExecute = $true
        $psi.WindowStyle = [System.Diagnostics.ProcessWindowStyle]::Hidden
        $p = [System.Diagnostics.Process]::Start($psi)
        Set-Content -Path $pidFile -Value $p.Id -Encoding ascii
        Write-Step "started $Name (pid $($p.Id)), log $log"
    } finally {
        foreach ($k in $saved.Keys) { [Environment]::SetEnvironmentVariable($k, $saved[$k]) }
    }
}

# Stops a lab process tree by the PID in its PID file only (never by name) and removes the file.
# Steps: read the PID, confirm the process is the cmd wrapper this script started, taskkill /T /F that PID, delete the file.
function Stop-LabProcess {
    param([string]$Name)
    $pidFile = Join-Path $script:RunDir "$Name.pid"
    if (-not (Test-Path $pidFile)) { Write-Step "${Name}: no PID file, nothing to stop"; return }
    $id = [int](Get-Content $pidFile)
    $p = Get-Process -Id $id -ErrorAction SilentlyContinue
    if ($p -and ($p.ProcessName -eq 'cmd' -or $p.ProcessName -eq 'dotnet')) {
        & taskkill /T /F /PID $id | Out-Null
        Write-Step "stopped $Name (pid $id and its children)"
    } else { Write-Step "${Name}: pid $id not running" }
    Remove-Item $pidFile -Force
}

# Runs a lab tool from the publish folder (erp-db or invoice-generator) and fails on a non-zero exit code.
# Steps: run `dotnet <dll> args`, print its output, throw when the exit code is not 0.
function Invoke-LabTool {
    param([string]$Tool, [string[]]$ToolArgs)
    $dll = Join-Path $script:PublishDir "$Tool\AgentPlatform.DemoLab.$(Get-ToolAssembly $Tool).dll"
    if (-not (Test-Path $dll)) { throw "Tool $Tool is not published. Run scripts/demo-lab-up.ps1 first." }
    $out = & dotnet $dll @ToolArgs 2>&1
    $code = $LASTEXITCODE
    $out | ForEach-Object { Write-Host "  $_" }
    if ($code -ne 0) { throw "$Tool failed with exit code $code." }
}

# Maps a project folder name to its assembly name suffix.
function Get-ToolAssembly {
    param([string]$Tool)
    switch ($Tool) {
        'erp-db'            { 'ErpDb' }
        'erp-api'           { 'ErpApi' }
        'supplier-portal'   { 'SupplierPortal' }
        'invoice-generator' { 'InvoiceGenerator' }
        'imaps-proxy'       { 'ImapsProxy' }
        default { throw "Unknown tool $Tool" }
    }
}

# Returns a new batch token (letters and digits, at most 12 characters) so every send has fresh invoice numbers.
function New-BatchToken {
    return 'B' + (Get-Date).ToString('MMddHHmmss')
}

# Gets the number of messages in a mailbox (default ap-invoices) through the mail server's REST API; returns -1 when unreachable.
function Get-MailCount {
    param([string]$Mailbox = 'ap-invoices')
    try {
        $r = Invoke-RestMethod -Uri "$script:MailApi/api/messages?mailboxName=$Mailbox&pageSize=1" -TimeoutSec 10
        return [int]$r.rowCount
    } catch { return -1 }
}

# Deletes every message in a mailbox (default ap-invoices; smtp4dev "delete all" endpoint). Returns $true on success.
function Clear-MailMessages {
    param([string]$Mailbox = 'ap-invoices')
    try {
        Invoke-RestMethod -Method Delete -Uri "$script:MailApi/api/messages/*?mailboxName=$Mailbox" -TimeoutSec 20 | Out-Null
        return ((Get-MailCount -Mailbox $Mailbox) -eq 0)
    } catch { return $false }
}

# Logs in over IMAP and returns the EXISTS count of INBOX (or throws). The password is sent but never printed.
# Steps: open a TcpClient to 127.0.0.1:6626, read the greeting, send LOGIN, SELECT INBOX, parse "* N EXISTS", LOGOUT.
function Get-ImapInboxCount {
    param([string]$User, [string]$Password, [int]$Port = $script:ImapPort)
    $client = New-Object System.Net.Sockets.TcpClient
    $client.ReceiveTimeout = 10000
    $client.SendTimeout = 10000
    try {
        $client.Connect('127.0.0.1', $Port)
        $stream = $client.GetStream()
        $reader = New-Object System.IO.StreamReader($stream)
        $writer = New-Object System.IO.StreamWriter($stream)
        $writer.NewLine = "`r`n"
        $writer.AutoFlush = $true
        [void]$reader.ReadLine()
        $exists = -1
        $tag = 0
        foreach ($cmd in @("LOGIN `"$User`" `"$Password`"", 'SELECT INBOX', 'LOGOUT')) {
            $tag++
            $t = "a$tag"
            $writer.WriteLine("$t $cmd")
            while ($true) {
                $line = $reader.ReadLine()
                if ($null -eq $line) { throw "IMAP connection closed during '$($cmd.Split(' ')[0])'." }
                if ($line -match '^\* (\d+) EXISTS') { $exists = [int]$Matches[1] }
                if ($line.StartsWith("$t ")) {
                    if ($line -notmatch "^$t OK") { throw "IMAP $($cmd.Split(' ')[0]) failed: $($line -replace [regex]::Escape($Password), '***')" }
                    break
                }
            }
        }
        return $exists
    } finally { $client.Close() }
}

# Reads a manifest.json into a flat array of entries (Windows PowerShell 5.1 returns a JSON array as one object, so it is
# assigned first and then unrolled through the pipeline). Returns an empty array when the file is missing or empty.
function Read-Manifest {
    param([string]$Path)
    if (-not (Test-Path $Path)) { return @() }
    $raw = Get-Content $Path -Raw
    if ([string]::IsNullOrWhiteSpace($raw)) { return @() }
    $parsed = ConvertFrom-Json $raw
    return @($parsed | ForEach-Object { $_ })
}

# Runs the invoice generator with a fresh batch token into the given folder and returns the batch token.
# Steps: choose a token (unless given), set DEMOLAB_ERP_CONNECTION for the child only, run `generate`, restore the env.
function New-InvoiceBatch {
    param([int]$Count, [int]$Seed, [string]$OutDir, [switch]$UseContainerSql, [string]$Batch = '')
    if (-not $Batch) { $Batch = New-BatchToken }
    New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
    $prev = $env:DEMOLAB_ERP_CONNECTION
    $env:DEMOLAB_ERP_CONNECTION = Get-ReaderConnection -UseContainerSql:$UseContainerSql
    try {
        Write-Step "generating $Count invoices (batch $Batch, seed $Seed) into $OutDir"
        Invoke-LabTool 'invoice-generator' @('generate', '--count', "$Count", '--out', $OutDir, '--seed', "$Seed", '--batch', $Batch)
    } finally { $env:DEMOLAB_ERP_CONNECTION = $prev }
    return $Batch
}

# Pauses so item number $Index (0-based) is released no earlier than Index * 60 / PerMinute seconds after the stopwatch started.
# Steps: compute the due time in milliseconds, sleep the shortfall (never negative). Pacing by schedule (not a fixed sleep per
# item) keeps the average rate right even when sending itself takes time.
function Wait-ForPace {
    param([System.Diagnostics.Stopwatch]$Clock, [int]$Index, [int]$PerMinute)
    $due = [long]([math]::Floor($Index * 60000.0 / $PerMinute))
    $wait = $due - $Clock.ElapsedMilliseconds
    if ($wait -gt 0) { Start-Sleep -Milliseconds ([int]$wait) }
}

# Checks docker is installed and its engine answers; throws with advice otherwise.
function Assert-Docker {
    if (-not (Get-Command docker -ErrorAction SilentlyContinue)) { throw 'docker is not installed or not on PATH.' }
    $null = & docker info --format '{{.ServerVersion}}' 2>$null
    if ($LASTEXITCODE -ne 0) { throw 'Docker is installed but the engine is not running. Start Docker Desktop and retry.' }
}

# Runs docker compose for the lab with the env file (when present) and the given profiles and arguments.
# Steps: build the argument list; run docker with stderr merged into the output and printed as plain text, because
# docker compose writes its normal progress ("Network ... Creating") to stderr and Windows PowerShell 5.1 under
# ErrorActionPreference 'Stop' would turn that into a terminating NativeCommandError; then judge success by the exit code only.
function Invoke-LabCompose {
    param([string[]]$Profiles, [string[]]$ComposeArgs)
    $a = @('compose', '-p', $script:ComposeProject, '-f', $script:Compose)
    if (Test-Path $script:EnvFile) { $a += @('--env-file', $script:EnvFile) }
    foreach ($p in $Profiles) { $a += @('--profile', $p) }
    $a += $ComposeArgs
    $prevPref = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        & docker @a 2>&1 | ForEach-Object { Write-Host "$_" }
        $code = $LASTEXITCODE
    } finally { $ErrorActionPreference = $prevPref }
    if ($code -ne 0) { throw "docker compose failed with exit code $code." }
}
