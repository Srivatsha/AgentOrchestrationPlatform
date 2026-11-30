<#
.SYNOPSIS
    Removes test-generated data and leftover private test schemas from AgentPlatformOwnerTest. DEVELOPMENT ONLY. Dry run unless -Apply is given.
.DESCRIPTION
    File: dev-cleanup-test-data.ps1. Integration tests on the shared AgentPlatformOwnerTest database create a tenant per test and never remove it, and some
    create private schemas (cf<10 hex>, rs<10 hex>, dtt<12 hex>) that they cannot always drop. This script cleans both up.

    Safety (all checked before anything is read or written):
      - The database must be exactly AgentPlatformOwnerTest and the server must be local ('.', 'localhost', '(local)', 127.0.0.1, or the machine name,
        with or without an instance name). Any other database or server is refused. AgentPlatformDev is never touched. Windows authentication only.
      - The two dev seed tenants (ids 11111111-1111-1111-1111-...) and the three fixed test tenants (ids 33333333-3333-3333-3333-..., tests/Shared/FixedTestData.sql) and everything in them are kept, except "tst-" named published test versions older than an hour (the tst- versions pass below); fixed test users (ids 44444444-4444-4444-4444-...) are kept too.
      - Tenants younger than -MinAgeMinutes (default 60) are kept, so a test run in progress on the same database is not cut under.
        Do not run -Apply while another suite is running against OwnerTest.
      - It never creates or drops a database, and never alters a constraint or turns one off.
      - Guard triggers (immutability and delete guards on agents, tools, connections, connectors, artifacts and so on) are found from sys.triggers. A guard on
        the table being changed is paused ONLY inside one transaction per batch that touches only doomed tenants' rows: SET XACT_ABORT ON; BEGIN TRAN;
        DISABLE TRIGGER; DELETE/UPDATE TOP (n) ... WHERE doomed; ENABLE TRIGGER; COMMIT. Any error rolls back, which restores the trigger. At the end a check
        lists every disabled trigger in the database (there should be none).

    What it removes, in dependency order, in batches (-BatchSize rows per statement, default 2000):
      1. Rows of every table that carries a TenantId column, and of every table that reaches such a table through foreign keys (children such as approval
         tasks, queue items, run inputs, workflow versions, mailbox messages), for each doomed tenant. The order comes from the live foreign-key graph, children
         first. Foreign keys that form a cycle (connections, connection revisions, connector definitions; run parent; comment parent) are broken by setting their
         nullable columns to NULL on the doomed rows first.
      2. The doomed tenants themselves (tenancy.Tenants), after their memberships (tenancy.TenantUsers, role grants).
      3. Users who were members only of doomed tenants and are no longer referenced by any foreign key (tenancy.Users). A user still referenced by kept data stays.
      3b. Orphan users: users with no tenancy.TenantUsers row at all, created before the age limit, not a seed user (ids 22222222-2222-2222-2222-...), and not
         referenced by any foreign key from a row that survives (same test as 3, so a service account or kept tenant data holding a user keeps it).
      4. Leftover private test schemas (cf<10 hex>, rs<10 hex>, dtt<12 hex>) with their tables, views, procedures, functions, types and constraints.
         The fixed-name test schemas (dtapprapitests, dtgwtests, dtpapitests) and the shared dt schema are tests' working schemas and are left alone.

    What it leaves alone, on purpose: audit.AuditEvents and audit.AuditPurgeAnchors. The audit trail is append-only and hash-chained, the application roles are denied
    UPDATE and DELETE on it, and removing rows would break the chain; its TenantId column has no foreign key, so rows of deleted tenants simply stay. Also left: reference
    and catalogue tables (ref.*, tenancy.Roles/Permissions, service accounts), and registry.AllowedCredentialScopes (no tenant column and no foreign key to one).

    Audit purge (optional, off unless -PurgeAuditOlderThanHours is given): calls ONLY the sanctioned procedure audit.PurgeOldEvents (chain 1) inside one transaction.
    The procedure deletes from the old end of the chain, records an audit.AuditPurgeAnchors row, and refuses any cutoff younger than 30 days (720 hours), so a
    smaller value is refused here too. After the purge the script checks that the surviving rows still link (each PrevHash equals the previous row's Hash, and the
    first row's PrevHash equals the new anchor hash). It never DELETEs from an audit table and never touches an audit trigger. Note the application's own purge also
    appends an AuditPurged event in the same transaction; this script cannot seal a hash-chained row, so it does not, and the anchor row is the record of the purge.

    Dry run (default) prints, per table, how many rows would be deleted, and which schemas would be dropped. -Apply performs the deletes.

    Published test versions (owner decision 2026-11-29; on unless -SkipTstVersions): the three fixed test tenants (33333333-3333-3333-3333-000000000001, ...02, ...03) are
    otherwise kept, but tests that run in them create agents, tools, connections, connector definitions and workflows named "tst-..." and publish versions that guard
    triggers then protect. This pass removes every such row whose NAME starts with "tst-" (case-sensitive) and is older than -TstMinAgeMinutes (default and minimum 60),
    and the rows that hang off it by foreign key (agent, tool, workflow and connector versions and revisions, links, jobs, details, promotions, chat sessions and so on),
    children before parents. Rows without a name are reached only through their parent. A root that a row outside the set still refers to is left in place and
    reported with the reason. Dev Tenant, Acme Corp and every other tenant are never touched; the tenant ids are constants here and asserted again in the SQL.
    The SQL is fixed text in scripts/dev-cleanup-tst-versions.sql, run with bound parameters (no SQL is built from data), ONE transaction per tenant: the immutability and
    delete guards named in that file are disabled and enabled again inside the same transaction, so any error rolls the tenant back with every trigger enabled. A dry run
    only reads (read uncommitted, rolled back) and prints per tenant, per table, the row counts and up to three names.
.PARAMETER Server
    SQL Server instance. Default '.\SRI'. Must be local.
.PARAMETER Database
    Must be AgentPlatformOwnerTest (the default). Any other value is refused.
.PARAMETER Apply
    Actually delete. Without it nothing is changed.
.PARAMETER BatchSize
    Rows per DELETE statement (default 2000).
.PARAMETER MinAgeMinutes
    Keep tenants (and schemas) created less than this many minutes ago (default 60).
.PARAMETER SkipTstVersions
    Skip the "tst-" published-versions pass described above.
.PARAMETER TstMinAgeMinutes
    Keep "tst-" rows created less than this many minutes ago (default 60; values under 60 are refused).
.PARAMETER PurgeAuditOlderThanHours
    Optional. Purge audit events older than this many hours through audit.PurgeOldEvents. Must be at least 720 (the procedure's 30-day floor). Not given = no audit purge.
.EXAMPLE
    scripts\dev-cleanup-test-data.ps1
.EXAMPLE
    scripts\dev-cleanup-test-data.ps1 -Apply
#>
[CmdletBinding()]
param(
    [string]$Server = '.\SRI',
    [string]$Database = 'AgentPlatformOwnerTest',
    [switch]$Apply,
    [ValidateRange(100, 20000)][int]$BatchSize = 2000,
    [ValidateRange(0, 100000)][int]$MinAgeMinutes = 60,
    [Nullable[int]]$PurgeAuditOlderThanHours = $null,
    [switch]$SkipTstVersions,
    [ValidateRange(60, 100000)][int]$TstMinAgeMinutes = 60
)

Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'

# Refuses any database but AgentPlatformOwnerTest and any non-local server.
# Steps: exact name match on the database; take the host part of the server (before a backslash or comma); compare it with the local names.
function Assert-Target {
    param([string]$Server, [string]$Database)
    if ($Database -cne 'AgentPlatformOwnerTest') { throw "Refused: this script only cleans AgentPlatformOwnerTest (asked for '$Database')." }
    $hostPart = ($Server -split '[\\,]')[0].Trim().ToLowerInvariant()
    $local = @('.', 'localhost', '(local)', '127.0.0.1', [Environment]::MachineName.ToLowerInvariant())
    if ($local -notcontains $hostPart) { throw "Refused: server '$Server' is not the local machine." }
}

# Runs a statement that returns no rows and returns the number of rows affected.
function Invoke-Sql {
    param([System.Data.SqlClient.SqlConnection]$Conn, [string]$Sql)
    # A deadlock with a concurrent test run (error 1205) is retried up to 5 times; anything else is thrown.
    for ($try = 1; $true; $try++) {
        try {
            $cmd = $Conn.CreateCommand(); $cmd.CommandText = $Sql; $cmd.CommandTimeout = 900
            return $cmd.ExecuteNonQuery()
        } catch {
            $inner = $_.Exception; while ($null -ne $inner.InnerException) { $inner = $inner.InnerException }
            if ($try -ge 5 -or -not ($inner -is [System.Data.SqlClient.SqlException]) -or $inner.Number -ne 1205) { throw }
        }
    }
}

# Runs a query and returns its rows as an array of hashtables.
function Get-Rows {
    param([System.Data.SqlClient.SqlConnection]$Conn, [string]$Sql)
    $cmd = $Conn.CreateCommand(); $cmd.CommandText = $Sql; $cmd.CommandTimeout = 900
    $r = $cmd.ExecuteReader(); $rows = @()
    try {
        while ($r.Read()) {
            $h = @{}
            for ($i = 0; $i -lt $r.FieldCount; $i++) { $h[$r.GetName($i)] = $(if ($r.IsDBNull($i)) { $null } else { $r.GetValue($i) }) }
            $rows += , $h
        }
    } finally { $r.Dispose() }
    return , $rows
}

# Returns one scalar.
function Get-Scalar {
    param([System.Data.SqlClient.SqlConnection]$Conn, [string]$Sql)
    $cmd = $Conn.CreateCommand(); $cmd.CommandText = $Sql; $cmd.CommandTimeout = 900
    return $cmd.ExecuteScalar()
}

# Deletes (or NULLs) in batches until no row is left to change; returns the total.
# Steps: run the batch statement repeatedly; stop when it affects 0 rows.
function Invoke-Batched {
    param([System.Data.SqlClient.SqlConnection]$Conn, [string]$Sql)
    $total = 0
    while ($true) {
        $n = Invoke-Sql $Conn $Sql
        if ($n -le 0) { break }
        $total += $n
    }
    return $total
}

# Guard triggers found at start: table name -> event type (2 = UPDATE, 3 = DELETE) -> trigger names that were ENABLED and fire on that event.
$script:guards = @{}

# Runs a batch statement (DELETE TOP or UPDATE TOP) repeatedly until it affects no rows, pausing the table's guard triggers only inside each batch transaction.
# Steps: look up the enabled triggers of the table for the event; with none, plain batching. With some, each batch is one transaction:
# SET XACT_ABORT ON; BEGIN TRAN; DISABLE TRIGGER ...; the batch (its WHERE names only doomed tenants' rows); ENABLE TRIGGER ...; COMMIT.
# XACT_ABORT makes any error roll the whole transaction back, which restores the trigger state. Other sessions wait on the schema lock meanwhile, so none writes
# while a guard is off. Returns the total rows changed.
function Invoke-Guarded {
    param([System.Data.SqlClient.SqlConnection]$Conn, [string]$Table, [int]$EventType, [string]$Sql)
    $names = @()
    if ($script:guards.ContainsKey($Table) -and $script:guards[$Table].ContainsKey($EventType)) { $names = @($script:guards[$Table][$EventType]) }
    if ($names.Count -eq 0) { return (Invoke-Batched $Conn $Sql) }
    $sch = $Table.Split('.')[0]; $tbl = "[$sch].[$($Table.Split('.')[1])]"
    $list = ($names | ForEach-Object { "[$sch].[$_]" }) -join ', '
    $wrapped = "SET XACT_ABORT ON; BEGIN TRAN; DISABLE TRIGGER $list ON $tbl; $Sql ENABLE TRIGGER $list ON $tbl; COMMIT;"
    return (Invoke-Batched $Conn $wrapped)
}

# Prints (and returns the count of) triggers that are disabled anywhere in the database, so a leftover disabled guard is never missed.
# Steps: roll back any transaction still open on this connection (which restores a paused trigger), then list sys.triggers rows with is_disabled = 1.
function Test-AllTriggersEnabled {
    param([System.Data.SqlClient.SqlConnection]$Conn)
    try { Invoke-Sql $Conn 'IF @@TRANCOUNT > 0 ROLLBACK;' | Out-Null } catch { }
    $bad = (Get-Rows $Conn "SELECT COALESCE(OBJECT_SCHEMA_NAME(t.parent_id) + '.' + OBJECT_NAME(t.parent_id), '(database)') AS Tbl, t.name AS Trg FROM sys.triggers t WHERE t.is_disabled = 1")
    if ($bad.Count -eq 0) { Write-Host 'trigger check: every trigger in the database is enabled.' }
    else { foreach ($b in $bad) { Write-Warning "trigger check: DISABLED trigger $($b.Trg) on $($b.Tbl)" } }
    return $bad.Count
}

# The three fixed test tenants (tests/Shared/FixedTestData.sql). The only tenants the "tst-" published-versions pass may touch; the SQL core asserts them again.
$script:TestTenants = @('33333333-3333-3333-3333-000000000001', '33333333-3333-3333-3333-000000000002', '33333333-3333-3333-3333-000000000003')

# Removes "tst-" named test rows (and published versions, approved revisions and everything hanging off them) older than the age limit from the three test tenants.
# Steps:
# 1. Load scripts/dev-cleanup-tst-versions.sql (the single SQL core, also run by the Gateway test inside a rolled-back transaction).
# 2. For each of the three hardcoded tenant ids (anything else is refused here), open ONE transaction: read uncommitted for a dry run, read committed for apply.
# 3. Run the core with bound parameters @TenantId, @Apply and @MinAgeMinutes (no SQL text is built from data). The core pauses its guard triggers and re-enables them
#    inside that transaction when applying.
# 4. Dry run: roll back (only temp tables were written). Apply: commit. Any error rolls the tenant back (triggers enabled again) and is counted as a failure.
# 5. Print, per tenant, each table with its row count (and up to three names for root tables), then the roots left in place with the reason. Returns the failure count.
function Invoke-TstVersionsPass {
    param([System.Data.SqlClient.SqlConnection]$Conn, [bool]$ApplyMode, [int]$MinAge)
    $sqlPath = Join-Path $PSScriptRoot 'dev-cleanup-tst-versions.sql'
    $core = Get-Content -LiteralPath $sqlPath -Raw
    $failures = 0
    Write-Host ''
    Write-Host "tst- versions pass ($(if ($ApplyMode) { 'APPLY' } else { 'dry run' })): published and approved test rows named tst-*, older than $MinAge minutes, in the three test tenants only"
    foreach ($tenant in $script:TestTenants) {
        if ($script:TestTenants -notcontains $tenant) { throw "Refused: tenant $tenant is not one of the three test tenants." }
        $level = if ($ApplyMode) { [System.Data.IsolationLevel]::ReadCommitted } else { [System.Data.IsolationLevel]::ReadUncommitted }
        $tx = $Conn.BeginTransaction($level)
        try {
            $cmd = $Conn.CreateCommand(); $cmd.Transaction = $tx; $cmd.CommandTimeout = 900; $cmd.CommandText = $core
            [void]$cmd.Parameters.Add('@TenantId', [System.Data.SqlDbType]::UniqueIdentifier); $cmd.Parameters['@TenantId'].Value = [Guid]$tenant
            [void]$cmd.Parameters.Add('@Apply', [System.Data.SqlDbType]::Bit); $cmd.Parameters['@Apply'].Value = $ApplyMode
            [void]$cmd.Parameters.Add('@MinAgeMinutes', [System.Data.SqlDbType]::Int); $cmd.Parameters['@MinAgeMinutes'].Value = $MinAge
            $lines = @(); $left = @(); $total = 0L
            $r = $cmd.ExecuteReader()
            try {
                while ($r.Read()) {
                    $rows = [long]$r.GetValue(2)
                    if ($rows -gt 0) {
                        $total += $rows
                        $sample = if ($r.IsDBNull(3)) { '' } else { "  e.g. $($r.GetString(3))" }
                        $lines += "  table $($r.GetString(1))  rows $rows$sample"
                    }
                }
                if ($r.NextResult()) {
                    while ($r.Read()) { $left += "  left: $($r.GetString(0)) '$(if ($r.IsDBNull(2)) { '' } else { $r.GetString(2) })' - $($r.GetString(3))" }
                }
            } finally { $r.Dispose() }
            if ($ApplyMode) { $tx.Commit() } else { $tx.Rollback() }
            Write-Host "tst-versions tenant $tenant : $total row(s) $(if ($ApplyMode) { 'deleted' } else { 'would be deleted' })"
            foreach ($l in $lines) { Write-Host $l }
            foreach ($l in $left) { Write-Host $l }
        } catch {
            try { $tx.Rollback() } catch { }
            $failures++
            Write-Warning "tst-versions tenant $tenant : rolled back, nothing changed (triggers are enabled again): $($_.Exception.Message)"
        }
    }
    return $failures
}

Assert-Target $Server $Database
$connString = "Server=$Server;Database=$Database;Integrated Security=True;TrustServerCertificate=True;Connect Timeout=60;Application Name=dev-cleanup-test-data"
$conn = New-Object System.Data.SqlClient.SqlConnection($connString)
$conn.Open()
try {
    $actualDb = [string](Get-Scalar $conn 'SELECT DB_NAME()')
    if ($actualDb -cne 'AgentPlatformOwnerTest') { throw "Refused: connected database is '$actualDb'." }
    $mode = if ($Apply) { 'APPLY (deleting)' } else { 'DRY RUN (nothing is changed; use -Apply to delete)' }
    Write-Host "dev-cleanup-test-data: $Server / $actualDb : $mode"
    # A dry run only reads, and must neither block nor deadlock with a test run on the same database.
    if (-not $Apply) { Invoke-Sql $conn 'SET TRANSACTION ISOLATION LEVEL READ UNCOMMITTED' | Out-Null }

    # --- 1. Doomed tenants and users ------------------------------------------------------------------------------------------------
    # Steps: every tenant except the seed ones and the recent ones; users whose every membership is in a doomed tenant (taken now, before memberships go);
    # plus orphan users (no membership at all, old enough, not a seed user). Orphans enter the same set, so the same "still referenced by a surviving row" test applies.
    Invoke-Sql $conn "CREATE TABLE #DoomedTenants (TenantId uniqueidentifier NOT NULL PRIMARY KEY);
        INSERT #DoomedTenants SELECT TenantId FROM tenancy.Tenants
          WHERE TenantId NOT LIKE '11111111-1111-1111-1111-%' AND TenantId NOT LIKE '33333333-3333-3333-3333-%' AND CreatedAt < DATEADD(MINUTE, -$MinAgeMinutes, SYSUTCDATETIME());
        CREATE TABLE #DoomedUsers (UserId uniqueidentifier NOT NULL PRIMARY KEY);
        INSERT #DoomedUsers SELECT DISTINCT tu.UserId FROM tenancy.TenantUsers tu JOIN #DoomedTenants d ON d.TenantId = tu.TenantId
          WHERE tu.UserId NOT LIKE '22222222-2222-2222-2222-%' AND tu.UserId NOT LIKE '44444444-4444-4444-4444-%'
            AND NOT EXISTS (SELECT 1 FROM tenancy.TenantUsers k WHERE k.UserId = tu.UserId AND k.TenantId NOT IN (SELECT TenantId FROM #DoomedTenants));
        CREATE TABLE #OrphanUsers (UserId uniqueidentifier NOT NULL PRIMARY KEY);
        INSERT #OrphanUsers SELECT u.UserId FROM tenancy.Users u
          WHERE u.UserId NOT LIKE '22222222-2222-2222-2222-%' AND u.UserId NOT LIKE '44444444-4444-4444-4444-%' AND u.CreatedAt < DATEADD(MINUTE, -$MinAgeMinutes, SYSUTCDATETIME())
            AND NOT EXISTS (SELECT 1 FROM tenancy.TenantUsers k WHERE k.UserId = u.UserId);
        INSERT #DoomedUsers SELECT UserId FROM #OrphanUsers WHERE UserId NOT IN (SELECT UserId FROM #DoomedUsers);" | Out-Null
    $orphanCount = [int](Get-Scalar $conn 'SELECT COUNT(*) FROM #OrphanUsers')
    $tenantCount = [int](Get-Scalar $conn 'SELECT COUNT(*) FROM #DoomedTenants')
    $userCount = [int](Get-Scalar $conn 'SELECT COUNT(*) FROM #DoomedUsers')
    $keptTenants = [int](Get-Scalar $conn 'SELECT COUNT(*) FROM tenancy.Tenants') - $tenantCount
    Write-Host "tenants to delete: $tenantCount (keeping ${keptTenants}: the seed tenants and tenants younger than $MinAgeMinutes minutes); users in the set (only in those tenants, or with no membership): $userCount, of which orphans with no membership: $orphanCount"

    # --- 2. Foreign-key graph -------------------------------------------------------------------------------------------------------
    $tables = @{}
    foreach ($r in (Get-Rows $conn "SELECT s.name + '.' + t.name AS Name, s.name AS Sch, t.name AS Tbl, CASE WHEN EXISTS (SELECT 1 FROM sys.columns c WHERE c.object_id = t.object_id AND c.name = 'TenantId') THEN 1 ELSE 0 END AS HasTenant FROM sys.tables t JOIN sys.schemas s ON s.schema_id = t.schema_id")) {
        $tables[$r.Name] = @{ Name = $r.Name; Sch = $r.Sch; Tbl = $r.Tbl; HasTenant = ($r.HasTenant -eq 1) }
    }
    # Enabled DML triggers that fire on UPDATE (2) or DELETE (3), per table. Found from the live catalogue, so a guard added by a later migration is covered.
    foreach ($r in (Get-Rows $conn "SELECT OBJECT_SCHEMA_NAME(t.parent_id) + '.' + OBJECT_NAME(t.parent_id) AS Tbl, t.name AS Trg, e.type AS Ev FROM sys.triggers t JOIN sys.trigger_events e ON e.object_id = t.object_id WHERE t.parent_class = 1 AND t.is_disabled = 0 AND e.type IN (2, 3) ORDER BY 1, 2")) {
        if (-not $script:guards.ContainsKey($r.Tbl)) { $script:guards[$r.Tbl] = @{} }
        $ev = [int]$r.Ev
        if (-not $script:guards[$r.Tbl].ContainsKey($ev)) { $script:guards[$r.Tbl][$ev] = @() }
        $script:guards[$r.Tbl][$ev] += $r.Trg
    }
    $fks = @{}
    foreach ($r in (Get-Rows $conn "SELECT fk.object_id AS FkId, OBJECT_SCHEMA_NAME(fk.parent_object_id) + '.' + OBJECT_NAME(fk.parent_object_id) AS Child, OBJECT_SCHEMA_NAME(fk.referenced_object_id) + '.' + OBJECT_NAME(fk.referenced_object_id) AS Parent, pc.name AS ChildCol, rc.name AS ParentCol, pc.is_nullable AS Nullable FROM sys.foreign_keys fk JOIN sys.foreign_key_columns fkc ON fkc.constraint_object_id = fk.object_id JOIN sys.columns pc ON pc.object_id = fkc.parent_object_id AND pc.column_id = fkc.parent_column_id JOIN sys.columns rc ON rc.object_id = fkc.referenced_object_id AND rc.column_id = fkc.referenced_column_id ORDER BY fk.object_id, fkc.constraint_column_id")) {
        $k = [string]$r.FkId
        if (-not $fks.ContainsKey($k)) { $fks[$k] = @{ Child = $r.Child; Parent = $r.Parent; Cols = @() } }
        $fks[$k].Cols += , @($r.ChildCol, $r.ParentCol, [bool]$r.Nullable)
    }

    # Scope: tables with TenantId (audit excluded), plus tables that reach a scope table through a foreign key (children first found, repeated to a fixed point).
    $excluded = @('audit.AuditEvents', 'audit.AuditPurgeAnchors', 'tenancy.Tenants')
    $scope = @{}
    foreach ($t in $tables.Values) { if ($t.HasTenant -and ($excluded -notcontains $t.Name)) { $scope[$t.Name] = $true } }
    do {
        $added = $false
        foreach ($f in $fks.Values) {
            if ($scope.ContainsKey($f.Parent) -and -not $scope.ContainsKey($f.Child) -and ($excluded -notcontains $f.Child)) { $scope[$f.Child] = $true; $added = $true }
        }
    } while ($added)

    # Reachability (for cycle detection) over scope tables: child -> parent.
    $reach = @{}
    foreach ($n in $scope.Keys) { $reach[$n] = @{} }
    foreach ($f in $fks.Values) { if ($scope.ContainsKey($f.Child) -and $scope.ContainsKey($f.Parent)) { $reach[$f.Child][$f.Parent] = $true } }
    $names = @($scope.Keys)
    foreach ($m in $names) { foreach ($a in $names) { if ($reach[$a].ContainsKey($m)) { foreach ($b in $names) { if ($reach[$m].ContainsKey($b)) { $reach[$a][$b] = $true } } } } }

    # Cyclic edges are those whose parent can reach the child again (or a self reference). Their nullable columns are NULLed first.
    $nullSteps = @(); $liveEdges = @()
    foreach ($f in $fks.Values) {
        if (-not ($scope.ContainsKey($f.Child) -and $scope.ContainsKey($f.Parent))) { continue }
        $cyclic = ($f.Child -eq $f.Parent) -or ($reach[$f.Parent].ContainsKey($f.Child))
        $nullable = @($f.Cols | Where-Object { $_[2] } | ForEach-Object { $_[0] })
        if ($cyclic -and $nullable.Count -gt 0) { $nullSteps += , @($f.Child, $nullable) }
        else { $liveEdges += , @($f.Child, $f.Parent) }
    }

    # Order: a table is deleted after every table that references it (Kahn over the remaining edges, children first). Leftovers (a hard cycle) go last and are retried.
    $pending = @{}; foreach ($n in $names) { $pending[$n] = 0 }
    foreach ($e in $liveEdges) { if ($e[0] -ne $e[1]) { $pending[$e[1]]++ } }
    $order = New-Object System.Collections.ArrayList
    $remaining = @{}; foreach ($n in $names) { $remaining[$n] = $true }
    while ($remaining.Count -gt 0) {
        $ready = @($remaining.Keys | Where-Object { $pending[$_] -eq 0 } | Sort-Object)
        if ($ready.Count -eq 0) { $ready = @($remaining.Keys | Sort-Object); Write-Host "note: unresolved foreign-key cycle among: $($ready -join ', '); they are retried" }
        foreach ($n in $ready) {
            [void]$order.Add($n); $remaining.Remove($n)
            foreach ($e in $liveEdges) { if ($e[0] -eq $n -and $e[0] -ne $e[1] -and $remaining.ContainsKey($e[1])) { $pending[$e[1]]-- } }
        }
    }

    # Row selector for a table: rows that belong to a doomed tenant, directly (TenantId) or through ANY foreign key to a scope table.
    # Steps: a table with TenantId tests it against #DoomedTenants; otherwise one EXISTS per foreign key to a scope parent (same selector, one alias
    # deeper), joined with OR. A row without a tenant column goes when any parent it references goes; following only one key left rows behind
    # (for example an agent version's tool link whose tool path was not the one chosen), which then blocked their parents' deletes.
    $script:aliasSeq = 0
    function Get-Selector {
        param([string]$Table, [string]$Alias, [int]$Depth)
        if ($tables[$Table].HasTenant) { return "$Alias.TenantId IN (SELECT TenantId FROM #DoomedTenants)" }
        if ($Depth -gt 8) { throw "Foreign-key chain too deep at $Table." }
        $parentFks = @($fks.Values | Where-Object { $_.Child -eq $Table -and $scope.ContainsKey($_.Parent) -and $_.Parent -ne $Table } | Sort-Object { -[int]$tables[$_.Parent].HasTenant })
        if ($parentFks.Count -eq 0) { throw "No route from $Table to a tenant." }
        $parts = foreach ($fk in $parentFks) {
            $script:aliasSeq++; $pa = "p$($script:aliasSeq)"
            $join = ($fk.Cols | ForEach-Object { "$pa.[$($_[1])] = $Alias.[$($_[0])]" }) -join ' AND '
            "EXISTS (SELECT 1 FROM [$($tables[$fk.Parent].Sch)].[$($tables[$fk.Parent].Tbl)] $pa WHERE $join AND $(Get-Selector $fk.Parent $pa ($Depth + 1)))"
        }
        return '(' + ($parts -join ' OR ') + ')'
    }
    $sel = @{}
    foreach ($n in $order) { $sel[$n] = Get-Selector $n 'x' 0 }

    # --- 3. Counts (dry run) or deletes (apply) --------------------------------------------------------------------------------------
    $report = @()
    if ($tenantCount -gt 0) {
        if ($Apply) {
            # Cycle columns are set to NULL first. A guard trigger that forbids the UPDATE is paused only inside the batch transaction (Invoke-Guarded).
            foreach ($s in $nullSteps) {
                $t = $tables[$s[0]]; $set = ($s[1] | ForEach-Object { "x.[$_] = NULL" }) -join ', '
                $any = ($s[1] | ForEach-Object { "x.[$_] IS NOT NULL" }) -join ' OR '
                $n = Invoke-Guarded $conn $s[0] 2 "UPDATE TOP ($BatchSize) x SET $set FROM [$($t.Sch)].[$($t.Tbl)] x WHERE ($any) AND $($sel[$s[0]]);"
                if ($n -gt 0) { Write-Host ("  broke cycle: {0} ({1} rows, columns {2})" -f $s[0], $n, ($s[1] -join ',')) }
            }
        }
        $failed = @()
        foreach ($n in $order) {
            $t = $tables[$n]
            if (-not $Apply) {
                $c = [long](Get-Scalar $conn "SELECT COUNT_BIG(*) FROM [$($t.Sch)].[$($t.Tbl)] x WHERE $($sel[$n]);")
                if ($c -gt 0) { $report += [pscustomobject]@{ Table = $n; Rows = $c } }
            } else {
                try {
                    $c = Invoke-Guarded $conn $n 3 "DELETE TOP ($BatchSize) x FROM [$($t.Sch)].[$($t.Tbl)] x WHERE $($sel[$n]);"
                    if ($c -gt 0) { $report += [pscustomobject]@{ Table = $n; Rows = $c } }
                } catch { $failed += $n; Write-Host "  first attempt failed on ${n}: $($_.Exception.Message)" }
            }
        }
        foreach ($n in $failed) {
            $t = $tables[$n]
            try {
                $c = Invoke-Guarded $conn $n 3 "DELETE TOP ($BatchSize) x FROM [$($t.Sch)].[$($t.Tbl)] x WHERE $($sel[$n]);"
                $report += [pscustomobject]@{ Table = $n; Rows = $c }
            } catch { Write-Warning "could not clean $n (a foreign key still points at it): $($_.Exception.Message)" }
        }
        # Memberships are tables with TenantId and so are already in the scope above. Now the tenants themselves.
        if ($Apply) {
            $c = Invoke-Guarded $conn 'tenancy.Tenants' 3 "DELETE TOP ($BatchSize) x FROM tenancy.Tenants x WHERE x.TenantId IN (SELECT TenantId FROM #DoomedTenants);"
            $report += [pscustomobject]@{ Table = 'tenancy.Tenants'; Rows = $c }
        } else {
            $report += [pscustomobject]@{ Table = 'tenancy.Tenants'; Rows = [long]$tenantCount }
        }
    }

    # Users who were only in doomed tenants and are no longer referenced by any foreign key.
    # Users still referenced by a row that will survive stay. Set based: collect the referenced ids of surviving rows once (rows of in-scope tables that belong to
    # doomed tenants will go, so they do not count; this makes a dry run and an apply agree), then use that set.
    Invoke-Sql $conn 'CREATE TABLE #KeepUsers (UserId uniqueidentifier NOT NULL PRIMARY KEY);' | Out-Null
    if ($userCount -gt 0) {
        foreach ($f in @($fks.Values | Where-Object { $_.Parent -eq 'tenancy.Users' -and $_.Cols.Count -eq 1 })) {
            $tb = $tables[$f.Child]; $col = $f.Cols[0][0]
            $survive = $(if ($sel.ContainsKey($f.Child)) { " AND NOT ($(Get-Selector $f.Child 'r' 0))" } else { '' })
            Invoke-Sql $conn "INSERT #KeepUsers SELECT DISTINCT r.[$col] FROM [$($tb.Sch)].[$($tb.Tbl)] r WHERE r.[$col] IN (SELECT UserId FROM #DoomedUsers) AND r.[$col] NOT IN (SELECT UserId FROM #KeepUsers)$survive;" | Out-Null
        }
    }
    $userWhere = 'u.UserId IN (SELECT UserId FROM #DoomedUsers) AND u.UserId NOT IN (SELECT UserId FROM #KeepUsers)'
    if ($userCount -gt 0) {
        if ($Apply) {
            $c = Invoke-Guarded $conn 'tenancy.Users' 3 "DELETE TOP ($BatchSize) u FROM tenancy.Users u WHERE $userWhere;"
            $report += [pscustomobject]@{ Table = 'tenancy.Users'; Rows = $c }
        } else {
            $c = [long](Get-Scalar $conn "SELECT COUNT_BIG(*) FROM tenancy.Users u WHERE $userWhere;")
            $report += [pscustomobject]@{ Table = 'tenancy.Users (only in doomed tenants, no surviving reference)'; Rows = $c }
        }
    }

    Write-Host ''
    Write-Host $(if ($Apply) { 'Rows deleted:' } else { 'Rows that would be deleted:' })
    if ($report.Count -eq 0) { Write-Host '  none' } else { $report | Sort-Object Rows -Descending | Format-Table -AutoSize | Out-String -Width 200 | Write-Host }

    # --- 3b. "tst-" published versions in the three test tenants (see Invoke-TstVersionsPass) ------------------------------------------------------------
    if (-not $SkipTstVersions) {
        $tstFailures = Invoke-TstVersionsPass $conn ([bool]$Apply) $TstMinAgeMinutes
        if ($tstFailures -gt 0) { Write-Warning "tst- versions pass: $tstFailures tenant(s) failed and were rolled back; see the warnings above." }
    }

    # --- 4. Leftover private test schemas --------------------------------------------------------------------------------------------
    # Steps: pick schemas whose name is exactly cf+10 hex, rs+10 hex or dtt+12 hex and whose newest object is older than the age limit; on apply drop
    # foreign keys, then views, procedures, functions, tables, table types and sequences, then the schema.
    $schemas = (Get-Rows $conn "SELECT s.name AS Name FROM sys.schemas s WHERE (s.name COLLATE Latin1_General_BIN LIKE 'cf[0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f]'
        OR s.name COLLATE Latin1_General_BIN LIKE 'rs[0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f]'
        OR s.name COLLATE Latin1_General_BIN LIKE 'dtt[0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f]')
        AND NOT EXISTS (SELECT 1 FROM sys.objects o WHERE o.schema_id = s.schema_id AND o.create_date > DATEADD(MINUTE, -$MinAgeMinutes, SYSDATETIME())) ORDER BY s.name")
    Write-Host "private test schemas $(if ($Apply) { 'to drop' } else { 'that would be dropped' }): $($schemas.Count)"
    if ($Apply) {
        $dropped = 0
        foreach ($s in $schemas) {
            $name = [string]$s.Name
            if ($name -notmatch '^(cf[0-9a-f]{10}|rs[0-9a-f]{10}|dtt[0-9a-f]{12})$') { continue }
            try {
                $stmts = New-Object System.Collections.ArrayList
                foreach ($r in (Get-Rows $conn "SELECT 'ALTER TABLE [' + SCHEMA_NAME(t.schema_id) + '].[' + t.name + '] DROP CONSTRAINT [' + fk.name + ']' AS S FROM sys.foreign_keys fk JOIN sys.tables t ON t.object_id = fk.parent_object_id WHERE SCHEMA_NAME(t.schema_id) = N'$name'")) { [void]$stmts.Add($r.S) }
                foreach ($r in (Get-Rows $conn "SELECT CASE o.type WHEN 'V' THEN 'DROP VIEW' WHEN 'P' THEN 'DROP PROCEDURE' WHEN 'U' THEN 'DROP TABLE' WHEN 'SO' THEN 'DROP SEQUENCE' ELSE 'DROP FUNCTION' END + ' [' + SCHEMA_NAME(o.schema_id) + '].[' + o.name + ']' AS S FROM sys.objects o WHERE SCHEMA_NAME(o.schema_id) = N'$name' AND o.type IN ('V','P','FN','IF','TF','U','SO') ORDER BY CASE o.type WHEN 'V' THEN 1 WHEN 'P' THEN 2 WHEN 'U' THEN 4 ELSE 3 END")) { [void]$stmts.Add($r.S) }
                foreach ($r in (Get-Rows $conn "SELECT 'DROP TYPE [' + SCHEMA_NAME(schema_id) + '].[' + name + ']' AS S FROM sys.types WHERE SCHEMA_NAME(schema_id) = N'$name' AND is_user_defined = 1")) { [void]$stmts.Add($r.S) }
                foreach ($q in $stmts) { Invoke-Sql $conn $q | Out-Null }
                Invoke-Sql $conn "DROP SCHEMA [$name]" | Out-Null
                $dropped++
            } catch { Write-Warning "could not drop schema ${name}: $($_.Exception.Message)" }
        }
        Write-Host "schemas dropped: $dropped"
    }

    # --- 5. Optional audit purge through the sanctioned procedure ------------------------------------------------------------------
    # Steps: skip unless asked; compute the rows the procedure would purge (the old-end prefix before the first row not older than the cutoff); refuse a cutoff under
    # 30 days (the procedure's floor) and, on -Apply, stop; otherwise run audit.PurgeOldEvents in one transaction, then check that the surviving rows still link.
    if ($null -ne $PurgeAuditOlderThanHours) {
        $hrs = [int]$PurgeAuditOlderThanHours
        $cut = "DATEADD(HOUR, -$hrs, SYSUTCDATETIME())"
        $prefix = [long](Get-Scalar $conn "SELECT COUNT_BIG(*) FROM audit.AuditEvents WHERE ChainId = 1 AND Sequence < COALESCE((SELECT MIN(Sequence) FROM audit.AuditEvents WHERE ChainId = 1 AND OccurredAtUtc >= $cut), (SELECT MAX(Sequence) FROM audit.AuditEvents WHERE ChainId = 1))")
        Write-Host "audit: events older than $hrs hours that audit.PurgeOldEvents would remove (old end of the chain only): $prefix"
        if ($hrs -lt 720) {
            Write-Warning "audit: audit.PurgeOldEvents refuses a cutoff younger than 30 days (720 hours); a cutoff of $hrs hours would be refused, so no audit rows are purged."
        } elseif ($Apply) {
            $res = Get-Rows $conn "SET XACT_ABORT ON; BEGIN TRAN; DECLARE @r BIGINT, @f DATETIME2(7), @t DATETIME2(7), @s BIGINT, @h BINARY(32);
                EXEC audit.PurgeOldEvents @ChainId = 1, @CutoffUtc = $cut, @RowsPurged = @r OUTPUT, @FromUtc = @f OUTPUT, @ToUtc = @t OUTPUT, @AnchorSequence = @s OUTPUT, @AnchorHash = @h OUTPUT;
                COMMIT; SELECT @r AS Purged, @s AS AnchorSequence;"
            Write-Host "audit: purged $($res[0].Purged) events through sequence $($res[0].AnchorSequence) (anchor recorded in audit.AuditPurgeAnchors)"
            $broken = [long](Get-Scalar $conn "SELECT COUNT_BIG(*) FROM (SELECT e.Sequence, e.PrevHash, LAG(e.Hash) OVER (ORDER BY e.Sequence) AS ExpectedPrev FROM audit.AuditEvents e WHERE e.ChainId = 1) q WHERE q.ExpectedPrev IS NOT NULL AND q.PrevHash <> q.ExpectedPrev")
            $firstOk = [long](Get-Scalar $conn "SELECT COUNT_BIG(*) FROM (SELECT TOP (1) PrevHash FROM audit.AuditEvents WHERE ChainId = 1 ORDER BY Sequence) f JOIN (SELECT TOP (1) PurgedThroughHash FROM audit.AuditPurgeAnchors WHERE ChainId = 1 ORDER BY PurgedThroughSequence DESC) a ON a.PurgedThroughHash = f.PrevHash")
            Write-Host "audit: chain link check after purge: broken links = $broken; first surviving row links to the anchor = $(if ($firstOk -eq 1) { 'yes' } else { 'NO' }). (Links only; the application's chain verifier recomputes the hashes.)"
        }
    }

    $pausable = @($script:guards.Keys | Where-Object { $tables.ContainsKey($_) -and ($scope.ContainsKey($_) -or $_ -in @('tenancy.Tenants', 'tenancy.Users')) } | Sort-Object)
    Write-Host "guard triggers $(if ($Apply) { 'paused (each inside one batch transaction, doomed rows only)' } else { 'that would be paused (each inside one batch transaction, doomed rows only)' }):"
    foreach ($g in $pausable) {
        $parts = @(); foreach ($ev in 2, 3) { if ($script:guards[$g].ContainsKey($ev)) { $parts += "$(if ($ev -eq 2) { 'UPDATE' } else { 'DELETE' }): $($script:guards[$g][$ev] -join ', ')" } }
        Write-Host "  $g  $($parts -join ' | ')"
    }
    Write-Host ''
    $disabledLeft = Test-AllTriggersEnabled $conn
    if ($disabledLeft -gt 0) { Write-Error "$disabledLeft trigger(s) are disabled; re-enable them with ENABLE TRIGGER before anything else uses the database." }
    Write-Host ''
    Write-Host 'Left alone: audit.AuditEvents and audit.AuditPurgeAnchors (append-only, hash-chained; rows of deleted tenants stay), reference tables, service accounts, the seed tenants, the fixed-name test schemas.'
    if (-not $Apply) { Write-Host 'This was a dry run. Run again with -Apply to delete.' }
    if ($SkipTstVersions -eq $false -and $tstFailures -gt 0) { exit 3 }
} finally {
    $conn.Dispose()
}
