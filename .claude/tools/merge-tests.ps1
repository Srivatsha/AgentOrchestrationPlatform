# File: merge-tests.ps1 (coordinator tooling, 2026-11-27). Runs the merge suites for a merge worktree on AgentPlatformOwnerTest.
# Speed-ups agreed with the owner on 2026-11-27:
#   1. The Console (install, build, vitest) runs as a background job ALONGSIDE the .NET suites; it does not use the database.
#      While both run, vitest uses 2 workers (VITEST_MAX_WORKERS) to leave memory for the .NET test hosts.
#   2. npm packages are reused: node_modules is a junction to a private cache folder keyed by the SHA-256 of package-lock.json
#      (C:\wt\_npmcache\<hash>). The cache is filled by one npm ci the first time a lock file is seen. The local packages
#      (frontend/packages, design-tokens) are path aliases in vite and tsconfig, never installed into node_modules, so the cache
#      holds no worktree-specific links. The owner's own frontend/console/node_modules is never touched.
# The .NET suites stay SEQUENTIAL: they share the test database and this machine is short of memory (build-test-stability).
# Failed classes are re-run alone once. Databases are listed before and after (owner rule: none may be created or dropped).
# At the end the test-data cleanup removes tenants and users the run created (older than 5 minutes), then prints the counts.
#
# Usage: powershell -File .claude\tools\merge-tests.ps1 -Worktree C:\wt\m19 -Out <scratch folder> [-Suites AgentRunner,WebApiGateway,...]
param(
    [Parameter(Mandatory = $true)][string]$Worktree,
    [Parameter(Mandatory = $true)][string]$Out,
    [string[]]$Suites = @('AgentRunner', 'TabularFiles', 'WorkflowRegistry', 'AgentCatalog', 'AgentHarness', 'AssetsService', 'BrowserEngine',
        'CredentialBroker', 'CredentialHosts', 'EmailIntake', 'QueueConsumer', 'RelationalEngine', 'Secrets', 'PlatformApi', 'WebApiGateway')
)
$ErrorActionPreference = 'Continue'
$env:MSBUILDDISABLENODEREUSE = '1'
$env:AGENTPLATFORM_TEST_DATABASE = 'AgentPlatformOwnerTest'
New-Item -ItemType Directory -Force $Out | Out-Null
$sum = Join-Path $Out 'summary.txt'; Remove-Item $sum -ErrorAction SilentlyContinue
$dbs = { (sqlcmd -S '.\SRI' -E -h -1 -W -Q "SET NOCOUNT ON; SELECT name FROM sys.databases WHERE database_id > 4 ORDER BY name") -join ',' }
Add-Content $sum ("started {0}; databases before: {1}" -f (Get-Date -Format 'HH:mm:ss'), (& $dbs))

# Console job: reuse or fill the package cache, then build and vitest. Writes its own lines to console-summary.txt.
$console = Start-Job -ArgumentList $Worktree, $Out -ScriptBlock {
    param($Worktree, $Out)
    $cs = Join-Path $Out 'console-summary.txt'
    $dir = Join-Path $Worktree 'frontend\console'
    Set-Location $dir
    $hash = (Get-FileHash (Join-Path $dir 'package-lock.json') -Algorithm SHA256).Hash.Substring(0, 16)
    $cache = "C:\wt\_npmcache\$hash\node_modules"
    $nm = Join-Path $dir 'node_modules'
    if (Test-Path $cache) {
        if (Test-Path $nm) { cmd /c rmdir /s /q "$nm" }
        cmd /c mklink /J "$nm" "$cache" | Out-Null
        Add-Content $cs "packages: reused cache $hash"
    } else {
        npm ci *> (Join-Path $Out 'npm-ci.log')
        Add-Content $cs "packages: npm ci exit $LASTEXITCODE (cache $hash filled)"
        if ($LASTEXITCODE -eq 0) {
            New-Item -ItemType Directory -Force (Split-Path $cache) | Out-Null
            Move-Item $nm $cache
            cmd /c mklink /J "$nm" "$cache" | Out-Null
        }
    }
    npm run build *> (Join-Path $Out 'console-build.log')
    Add-Content $cs ("console build exit: {0}" -f $LASTEXITCODE)
    $env:VITEST_MAX_WORKERS = '2'
    npx vitest run *> (Join-Path $Out 'vitest.log')
    $v = Get-Content (Join-Path $Out 'vitest.log') | Where-Object { $_ -match '^\s+(Test Files|Tests|Duration)\s' }
    Add-Content $cs ("vitest: {0}" -f ($v -join ' | '))
    # Drop the junction (not the cache) so removing the worktree later never follows it into the cache.
    cmd /c rmdir "$nm"
    Add-Content $cs ("console done {0}" -f (Get-Date -Format 'HH:mm:ss'))
}

Set-Location $Worktree
dotnet build AgentOrchestrationPlatform.sln -nodeReuse:false -v:q *> (Join-Path $Out 'build.log')
Add-Content $sum ("build exit: {0} at {1}" -f $LASTEXITCODE, (Get-Date -Format 'HH:mm:ss'))
foreach ($p in $Suites) {
    $log = Join-Path $Out "$p.log"
    # RelationalEngine Live classes create and drop scratch databases (owner rule: never), so they are excluded.
    if ($p -eq 'RelationalEngine') { dotnet test "tests/AgentPlatform.$p.Tests" -nodeReuse:false --no-build --filter "FullyQualifiedName!~.Live." *> $log }
    else { dotnet test "tests/AgentPlatform.$p.Tests" -nodeReuse:false --no-build *> $log }
    $text = Get-Content $log
    $line = $text | Where-Object { $_ -match '^(Passed!|Failed!)' } | Select-Object -Last 1
    Add-Content $sum ("{0}: {1}" -f $p, $line)
    if ($line -match '^Failed!' -or -not $line) {
        $classes = $text | Where-Object { $_ -match '^\s+Failed (AgentPlatform\.[\w\.]+)\.\w+' } | ForEach-Object { ($Matches[1] -split '\.')[-1] } | Sort-Object -Unique
        if ($classes) {
            $filter = ($classes | ForEach-Object { "FullyQualifiedName~$_" }) -join '|'
            $r = dotnet test "tests/AgentPlatform.$p.Tests" -nodeReuse:false --no-build --filter $filter 2>&1 | Where-Object { $_ -match '^(Passed!|Failed!)|^\s+Failed [A-Z]' }
            Add-Content $sum ("  rerun alone ({0}): {1}" -f ($classes -join ', '), ($r -join ' | '))
        }
    }
}
Add-Content $sum ("dotnet done {0}; databases after: {1}" -f (Get-Date -Format 'HH:mm:ss'), (& $dbs))
dotnet build-server shutdown *> $null
Wait-Job $console | Out-Null
Receive-Job $console *> (Join-Path $Out 'console-job.log')
Get-Content (Join-Path $Out 'console-summary.txt') -ErrorAction SilentlyContinue | Add-Content $sum
# Until tests stop creating tenants and users (fixed test tenants, queue step 16), clear what this run left behind.
# The cleanup script refuses any database but AgentPlatformOwnerTest and never purges audit rows unless asked.
& (Join-Path $Worktree 'scripts\dev-cleanup-test-data.ps1') -MinAgeMinutes 5 -Apply *> (Join-Path $Out 'cleanup.log')
$t = sqlcmd -S '.\SRI' -d AgentPlatformOwnerTest -E -h -1 -W -Q "SET NOCOUNT ON; SELECT CONCAT((SELECT COUNT(*) FROM tenancy.Tenants), ' tenants, ', (SELECT COUNT(*) FROM tenancy.Users), ' users, ', (SELECT COUNT(*) FROM sys.triggers WHERE is_disabled = 1), ' disabled triggers')"
Add-Content $sum ("cleanup after the run: {0}" -f ($t -join ' '))
Add-Content $sum 'DONE'
