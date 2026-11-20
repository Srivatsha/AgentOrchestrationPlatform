# dev-allow-hosts.ps1: pre-approves the local and demo-lab hosts in the credential scopes' allowed-hosts lists of a DEVELOPMENT
# database, so connections to your local SQL Server and the demo lab work without a second Admin approving each host by hand.
# Added 2026-11-20 (owner: "hold all these allowed hosts in dev before validating the features", option 2: pre-approve with a
# seed script instead of switching enforcement off). The security check itself is unchanged: hosts that are not seeded still
# need an Admin to add them and a second Admin to approve them, exactly as in production.
#
# What it does, in order:
#   1. Refuses to run unless the database is AgentPlatformDev or AgentPlatformOwnerTest on a LOCAL instance (".", "(local)",
#      "localhost" or this machine's name, with an optional \instance). It never touches any other database or server.
#   2. Finds the tenant (default "Dev Tenant", the main dev tenant; pass -TenantName for another) and two of its users: the adder (a user holding the Admin
#      persona) and a different user as approver, because the table refuses an entry approved by the person who added it.
#   3. For each scope named in -Scopes (default invoke and db-read) that is in registry.AllowedCredentialScopes and whose target type has a default host list below, inserts
#      each missing (host, port) entry as Pending and then approves it, the same two-step path the table's trigger enforces.
#      The first approved entry binds the scope, as in the product. Existing entries are left alone; a Pending one is approved.
#   4. Prints what it added. Re-running is a no-op.
#
# Not written to the audit trail: audit records are hash-chained by the application, so a script must not insert them. Seeded
# rows are recognisable by their adder and approver (the two dev users this script picks) and their AddedAt time.
#
# Usage:
#   scripts\dev-allow-hosts.ps1                                  # AgentPlatformDev on .\SRI, tenant Dev Tenant
#   scripts\dev-allow-hosts.ps1 -Database AgentPlatformOwnerTest
#   scripts\dev-allow-hosts.ps1 -ExtraHosts 'Relational/db-read=sqlbox:1433','HttpApi/invoke=localhost:8080'
#   scripts\dev-allow-hosts.ps1 -Remove                          # removes the entries this script's default list would add
# dev-services-up.ps1 runs it after the migrations unless -SkipDevHosts.

[CmdletBinding()]
param(
    # SQL Server instance; must be local.
    [string]$SqlInstance = '.\SRI',

    # AgentPlatformDev or AgentPlatformOwnerTest only.
    [string]$Database = 'AgentPlatformDev',

    # The tenant whose lists are seeded.
    [string]$TenantName = 'Dev Tenant',

    # The scopes the default host list applies to (test runs leave random scope names in the catalog; those are never seeded).
    [string[]]$Scopes = @('invoke', 'db-read'),

    # More entries as 'TargetType/ScopeName=host:port'.
    [string[]]$ExtraHosts = @(),

    # Remove the default (and extra) entries instead of adding them; the scope stays bound (the product never unbinds a scope).
    [switch]$Remove
)

$ErrorActionPreference = 'Stop'

# Default hosts per target type: your local SQL Server, the optional lab SQL container, the lab ERP API and supplier portal.
$defaults = @{
    'Relational' = @('localhost:1433', 'localhost:6633')
    'HttpApi'    = @('localhost:6610', 'localhost:6620', '127.0.0.1:6610', '127.0.0.1:6620')
    'Browser'    = @('localhost:6620', '127.0.0.1:6620')
}

# Step 1: local instance and allowed database only.
$instanceHost = ($SqlInstance -split '\\')[0].Trim().ToLowerInvariant()
$localNames = @('.', '(local)', 'localhost', '127.0.0.1', $env:COMPUTERNAME.ToLowerInvariant())
if ($localNames -notcontains $instanceHost) {
    throw "Refused: $SqlInstance is not a local SQL Server instance. This script only seeds a development database on this machine."
}
if (@('AgentPlatformDev', 'AgentPlatformOwnerTest') -notcontains $Database) {
    throw "Refused: $Database is not AgentPlatformDev or AgentPlatformOwnerTest."
}
if ($TenantName -notmatch "^[A-Za-z0-9 ._-]{1,100}$") {
    throw "Refused: the tenant name has characters this script does not accept."
}

# Build the (TargetType, Scope or *, Host, Port) rows: defaults apply to every catalog scope of that target type.
$rows = New-Object System.Collections.Generic.List[string]
foreach ($type in $defaults.Keys) {
    foreach ($entry in $defaults[$type]) {
        $hostName, $port = $entry -split ':'
        $rows.Add("(N'$type', NULL, N'$hostName', $port)")
    }
}
foreach ($extra in $ExtraHosts) {
    if ($extra -notmatch '^(?<type>[A-Za-z]{1,50})/(?<scope>[a-z0-9][a-z0-9.-]{0,39})=(?<host>[a-z0-9][a-z0-9.-]{0,252}):(?<port>\d{1,5})$') {
        throw "Refused: '$extra' is not TargetType/scope=host:port (lower-case host, no wildcards)."
    }
    $p = [int]$Matches.port
    if ($p -lt 1 -or $p -gt 65535) { throw "Refused: port $p is out of range." }
    $rows.Add("(N'$($Matches.type)', N'$($Matches.scope)', N'$($Matches.host)', $p)")
}

foreach ($s in $Scopes) { if ($s -notmatch '^[a-z0-9][a-z0-9.-]{0,39}$') { throw "Refused: scope '$s' is not a valid scope name." } }
$defaultScopeList = ($Scopes | ForEach-Object { "N'$_'" }) -join ', '
$values = $rows -join ",`n        "
$action = if ($Remove) { 'REMOVE' } else { 'ADD' }

# Steps 2 to 4 in one transaction.
$sql = @"
SET NOCOUNT ON; SET XACT_ABORT ON;
DECLARE @Tenant UNIQUEIDENTIFIER = (SELECT TenantId FROM tenancy.Tenants WHERE Name = N'$TenantName');
IF @Tenant IS NULL THROW 50900, 'Tenant not found.', 1;
DECLARE @Adder UNIQUEIDENTIFIER = (SELECT TOP 1 tur.UserId FROM tenancy.TenantUserRoles tur JOIN tenancy.Roles r ON r.RoleId = tur.RoleId
                                   WHERE tur.TenantId = @Tenant AND r.Name = N'Admin' ORDER BY tur.UserId);
IF @Adder IS NULL THROW 50901, 'The tenant has no user holding the Admin persona.', 1;
DECLARE @Approver UNIQUEIDENTIFIER = (SELECT TOP 1 tu.UserId FROM tenancy.TenantUsers tu WHERE tu.TenantId = @Tenant AND tu.UserId <> @Adder
                                      ORDER BY CASE WHEN EXISTS (SELECT 1 FROM tenancy.TenantUserRoles x JOIN tenancy.Roles xr ON xr.RoleId = x.RoleId
                                                                 WHERE x.TenantId = @Tenant AND x.UserId = tu.UserId AND xr.Name = N'Admin') THEN 0 ELSE 1 END, tu.UserId);
IF @Approver IS NULL THROW 50902, 'The tenant needs a second user to approve the entries.', 1;

DECLARE @Wanted TABLE (TargetType NVARCHAR(50), ScopeName NVARCHAR(100), HostPattern NVARCHAR(253), Port INT);
INSERT INTO @Wanted (TargetType, ScopeName, HostPattern, Port)
SELECT v.TargetType, s.ScopeName, v.HostName, v.Port
FROM (VALUES
        $values
     ) AS v (TargetType, Scope, HostName, Port)
JOIN registry.AllowedCredentialScopes s ON s.TargetType = v.TargetType AND ((v.Scope IS NULL AND s.ScopeName IN ($defaultScopeList)) OR s.ScopeName = v.Scope);

BEGIN TRANSACTION;
IF N'$action' = N'REMOVE'
BEGIN
    DELETE h FROM security.CredentialScopeAllowedHosts h
    JOIN @Wanted w ON h.TenantId = @Tenant AND h.TargetType = w.TargetType AND h.ScopeName = w.ScopeName AND h.HostPattern = w.HostPattern AND h.Port = w.Port;
    SELECT CONCAT('removed ', @@ROWCOUNT, ' entries') AS Result;
END
ELSE
BEGIN
    DECLARE @Now DATETIME2 = SYSUTCDATETIME();
    INSERT INTO security.CredentialScopeAllowedHosts (TenantId, TargetType, ScopeName, HostPattern, Port, IsWildcard, Status, AddedBy, AddedAt)
    SELECT @Tenant, w.TargetType, w.ScopeName, w.HostPattern, w.Port, 0, N'Pending', @Adder, @Now
    FROM @Wanted w
    WHERE NOT EXISTS (SELECT 1 FROM security.CredentialScopeAllowedHosts h
                      WHERE h.TenantId = @Tenant AND h.TargetType = w.TargetType AND h.ScopeName = w.ScopeName AND h.HostPattern = w.HostPattern AND h.Port = w.Port);

    UPDATE h SET Status = N'Active', ApprovedBy = CASE WHEN h.AddedBy = @Approver THEN @Adder ELSE @Approver END, ApprovedAt = @Now
    FROM security.CredentialScopeAllowedHosts h
    JOIN @Wanted w ON h.TenantId = @Tenant AND h.TargetType = w.TargetType AND h.ScopeName = w.ScopeName AND h.HostPattern = w.HostPattern AND h.Port = w.Port
    WHERE h.Status = N'Pending';

    SELECT CONCAT(h.TargetType, '/', h.ScopeName, '  ', h.HostPattern, ':', h.Port, '  ', h.Status) AS Entry
    FROM security.CredentialScopeAllowedHosts h
    JOIN @Wanted w ON h.TenantId = @Tenant AND h.TargetType = w.TargetType AND h.ScopeName = w.ScopeName AND h.HostPattern = w.HostPattern AND h.Port = w.Port
    ORDER BY h.TargetType, h.ScopeName, h.HostPattern, h.Port;
END
COMMIT;
"@

$sqlFile = Join-Path ([System.IO.Path]::GetTempPath()) ("dev-allow-hosts-" + [guid]::NewGuid().ToString('N') + '.sql')
try {
    Set-Content -Path $sqlFile -Value $sql -Encoding UTF8
    $output = & sqlcmd -S $SqlInstance -E -d $Database -b -I -h -1 -W -i $sqlFile 2>&1
    if ($LASTEXITCODE -ne 0) { throw "Seeding allowed hosts failed: $($output -join ' ')" }
    Write-Host "Allowed hosts in $Database for tenant '$TenantName' ($action):" -ForegroundColor Cyan
    $output | Where-Object { $_ -and $_.ToString().Trim() } | ForEach-Object { Write-Host "    $_" }
} finally {
    Remove-Item $sqlFile -ErrorAction SilentlyContinue
}
