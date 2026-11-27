<#
.SYNOPSIS
  DEVELOPMENT ONLY: adds (or replaces) one login in the Development "vault" file that the local Credential Broker reads.

.DESCRIPTION
  build-project-connections revision 3 (owner, 2026-11-26): logins come only from the vault. The Console and the Platform API never take a username or password; they show the vault entry name and the
  field names, and a person with vault access stores the login there. In Development the "vault" is the git-ignored file scripts\.logs\dev-logins.json (the format dev-logins.ps1 and the Broker's
  DevelopmentSecretStore already use). This script is how a developer plays the vault team: you give it the entry name the Console showed, it asks for the username and the password, and it writes or
  replaces that row.

  Safety rules (SE-R08):
    * NO parameter carries a value. The username and password come only from the prompts (the password is read with no echo: Read-Host -AsSecureString; when input is piped, one line each from stdin).
    * It refuses to run unless the environment is Development: when ASPNETCORE_ENVIRONMENT or DOTNET_ENVIRONMENT is set to anything but Development it stops, and it only ever writes under scripts\.logs
      (the full target path is resolved and must be inside scripts\.logs; a link, symlink or junction anywhere on the way is refused).
    * The tenant id must be a GUID and the target type and scope each ONE name segment (ASCII letters, digits and inner hyphens, at most 40 characters: the Broker's rule); both are lower-cased as the
      Broker does.
    * It never prints a value, and never prints the entry name together with a value. The write is atomic (a temporary file swapped in under the same <file>.lock convention the Broker's reader and
      the old writer used), and an existing file that is not valid JSON is NEVER overwritten.
    * The row it writes is { tenantId, kind, scope, username, password }. A Microsoft 365 app or an API key row is not written by this script (use Secrets:Development configuration for those).

.PARAMETER EntryName
  The logical vault entry name the Console showed: credentials/<tenant id>/<target type>/<scope name>.

.PARAMETER TenantId
  With -TargetType and -Scope, instead of -EntryName: the tenant id (a GUID).

.PARAMETER TargetType
  Browser, Relational or Mailbox.

.PARAMETER Scope
  The scope name.

.PARAMETER File
  The login file; default scripts\.logs\dev-logins.json. It must resolve inside scripts\.logs.

.EXAMPLE
  .\scripts\dev-add-vault-login.ps1 -EntryName credentials/6f1c2d3e-0000-4000-8000-000000000001/relational/finance-erp-db
#>
[CmdletBinding(DefaultParameterSetName = 'Entry')]
param(
    [Parameter(ParameterSetName = 'Entry', Mandatory = $true)][string]$EntryName,
    [Parameter(ParameterSetName = 'Parts', Mandatory = $true)][string]$TenantId,
    [Parameter(ParameterSetName = 'Parts', Mandatory = $true)][string]$TargetType,
    [Parameter(ParameterSetName = 'Parts', Mandatory = $true)][string]$Scope,
    [string]$File
)

$ErrorActionPreference = 'Stop'

# Prints a plain refusal (never a value) and stops the script with a failure code.
function Stop-WithMessage([string]$Message) {
    [Console]::Error.WriteLine("dev-add-vault-login: $Message")
    exit 1
}

# 1. Development only.
foreach ($name in 'ASPNETCORE_ENVIRONMENT', 'DOTNET_ENVIRONMENT') {
    $value = [Environment]::GetEnvironmentVariable($name)
    if (-not [string]::IsNullOrEmpty($value) -and $value -ne 'Development') {
        Stop-WithMessage "refused: $name is set to something other than Development. This script writes a plain text login file and runs in Development only."
    }
}

# 2. The pair: a GUID tenant and two single name segments (the Broker's rule, checked on the raw text before lower-casing).
$segmentPattern = '^(?=.{1,40}$)[A-Za-z0-9](?:[A-Za-z0-9-]*[A-Za-z0-9])?$'
if ($PSCmdlet.ParameterSetName -eq 'Entry') {
    if ($EntryName -cmatch '^credentials/([0-9A-Fa-f]{8}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{12})/([^/]+)/([^/]+)$') {
        $TenantId = $Matches[1]
        $TargetType = $Matches[2]
        $Scope = $Matches[3]
    }
    else {
        Stop-WithMessage 'the entry name must look like credentials/<tenant id>/<target type>/<scope name>.'
    }
}

$tenantGuid = [Guid]::Empty
if ($TenantId.Length -ne 36 -or -not [Guid]::TryParse($TenantId, [ref]$tenantGuid)) { Stop-WithMessage 'the tenant id must be a GUID.' }
if ($TargetType -cnotmatch $segmentPattern) { Stop-WithMessage 'the target type must be one name segment of letters, digits and inner hyphens (at most 40 characters).' }
if ($Scope -cnotmatch $segmentPattern) { Stop-WithMessage 'the scope name must be one name segment of letters, digits and inner hyphens (at most 40 characters).' }
$kind = $TargetType.ToLowerInvariant()
$scopeName = $Scope.ToLowerInvariant()
$tenant = $tenantGuid.ToString('D')

# 3. The target file: inside scripts\.logs, no links on the way.
$logsRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '.logs'))
if ([string]::IsNullOrWhiteSpace($File)) { $File = Join-Path $logsRoot 'dev-logins.json' }
$path = [IO.Path]::GetFullPath($File)
if (-not $path.StartsWith($logsRoot + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
    Stop-WithMessage 'refused: the login file must be inside scripts\.logs.'
}

$folder = Split-Path -Parent $path
$probe = $folder
$scriptsRoot = [IO.Path]::GetFullPath($PSScriptRoot)
while ($probe.Length -ge $scriptsRoot.Length) {
    if ((Test-Path -LiteralPath $probe) -and ((Get-Item -LiteralPath $probe -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        Stop-WithMessage 'refused: a link, symlink or junction on the way to the login file is not allowed.'
    }

    $parent = Split-Path -Parent $probe
    if ([string]::IsNullOrEmpty($parent) -or $parent -eq $probe) { break }
    $probe = $parent
}

if ((Test-Path -LiteralPath $path) -and ((Get-Item -LiteralPath $path -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
    Stop-WithMessage 'refused: the login file is a link.'
}

# 4. The values: from the prompts only (piped input supplies one line each, for automation).
function Read-LoginValue([string]$Prompt, [bool]$Hidden) {
    if ([Console]::IsInputRedirected) {
        return [Console]::In.ReadLine()
    }

    if (-not $Hidden) { return Read-Host -Prompt $Prompt }
    $secure = Read-Host -Prompt $Prompt -AsSecureString
    $pointer = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($secure)
    try { return [Runtime.InteropServices.Marshal]::PtrToStringBSTR($pointer) } finally { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($pointer) }
}

$username = Read-LoginValue 'Username' $false
$password = Read-LoginValue 'Password (not shown)' $true
if ([string]::IsNullOrEmpty($username) -or $username.Length -gt 256 -or $username.Contains([string][char]0)) { Stop-WithMessage 'the username is missing or not acceptable.' }
if ([string]::IsNullOrEmpty($password) -or $password.Length -gt 1024 -or $password.Contains([string][char]0)) { Stop-WithMessage 'the password is missing or not acceptable.' }

# 5. Write atomically under the lock file convention (<file>.lock opened with FileShare.None and DeleteOnClose, retried for about ten seconds).
New-Item -ItemType Directory -Force -Path $folder | Out-Null
$lock = $null
for ($attempt = 0; $attempt -lt 200 -and $null -eq $lock; $attempt++) {
    try { $lock = New-Object IO.FileStream(($path + '.lock'), [IO.FileMode]::OpenOrCreate, [IO.FileAccess]::ReadWrite, [IO.FileShare]::None, 1, [IO.FileOptions]::DeleteOnClose) }
    catch { Start-Sleep -Milliseconds 50 }
}

if ($null -eq $lock) { Stop-WithMessage 'the login file is busy; try again.' }
$temp = Join-Path $folder ([IO.Path]::GetFileName($path) + '.' + [Guid]::NewGuid().ToString('N') + '.tmp')
try {
    $rows = @()
    if (Test-Path -LiteralPath $path) {
        try { $document = [IO.File]::ReadAllText($path, [Text.Encoding]::UTF8).TrimStart([char]0xFEFF) | ConvertFrom-Json }
        catch { Stop-WithMessage 'the existing login file is not valid JSON; it was NOT changed.' }
        if ($null -eq $document -or $null -eq $document.logins) { Stop-WithMessage 'the existing login file has no "logins" list; it was NOT changed.' }
        foreach ($row in @($document.logins)) {
            $same = $row.tenantId -and ([string]$row.tenantId).ToLowerInvariant() -eq $tenant -and ([string]$row.kind) -ieq $kind -and ([string]$row.scope) -ieq $scopeName
            if (-not $same) { $rows += $row }
        }
    }

    $rows += [pscustomobject]@{ tenantId = $tenant; kind = $kind; scope = $scopeName; username = $username; password = $password }
    $json = ConvertTo-Json -InputObject ([ordered]@{ logins = @($rows) }) -Depth 6
    [IO.File]::WriteAllText($temp, $json, (New-Object Text.UTF8Encoding $false))
    if (Test-Path -LiteralPath $path) { [IO.File]::Replace($temp, $path, [NullString]::Value) } else { [IO.File]::Move($temp, $path) }
}
finally {
    if (Test-Path -LiteralPath $temp) { Remove-Item -LiteralPath $temp -Force -ErrorAction SilentlyContinue }
    $lock.Dispose()
    $username = $null
    $password = $null
}

Write-Host "Saved the Development login for credentials/$tenant/$kind/$scopeName (the local Credential Broker reads it by name; no restart is needed)."
