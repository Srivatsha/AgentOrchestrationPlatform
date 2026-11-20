<#
  File: install-browsers.ps1
  Installs the version-locked Chromium that the Browser engine drives (build-browser-engine, BE-C45, BE-C46). The browsers are NEVER fetched at run time: this step runs in the
  Runner build, the dev scripts, CI and the container image. The version is locked by the exact Microsoft.Playwright package version in
  src/BrowserEngine/AgentPlatform.BrowserEngine.Playwright (the package carries the matching driver). Browsers go to a git-ignored folder (default: .browsers at the repository
  root); set BrowserEngine:BrowsersPath (or PLAYWRIGHT_BROWSERS_PATH) to the same folder when running. Enterprise networks can point PLAYWRIGHT_DOWNLOAD_HOST at a mirror for this step only.
  Windows version (the driver's bundled node); scripts/install-browsers.sh is the Linux/macOS twin used by CI and the container image.
  Idempotent: when a chromium folder is already present the script does nothing (use -Force to reinstall).
  Offline / enterprise: -From <folder> copies a pre-downloaded browsers folder (one holding chromium-*) and uses no network at all.
#>
param(
    [string]$BrowsersPath = (Join-Path (Split-Path -Parent $PSScriptRoot) '.browsers'),
    [string]$From = '',
    [switch]$Force
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'src\BrowserEngine\AgentPlatform.BrowserEngine.Playwright'
$env:MSBUILDDISABLENODEREUSE = '1'

New-Item -ItemType Directory -Force -Path $BrowsersPath | Out-Null
if (-not $Force -and (Get-ChildItem -Path $BrowsersPath -Directory -Filter 'chromium*' -ErrorAction SilentlyContinue)) {
    Write-Host "Chromium is already installed in $BrowsersPath (use -Force to reinstall)."
    return
}
if ($From) {
    if (-not (Get-ChildItem -Path $From -Directory -Filter 'chromium*' -ErrorAction SilentlyContinue)) { throw "The folder $From holds no chromium-* directory." }
    Copy-Item -Path (Join-Path $From '*') -Destination $BrowsersPath -Recurse -Force
    Write-Host "Chromium copied from $From into $BrowsersPath (offline install)."
    return
}

dotnet build $project -c Debug -nodeReuse:false | Out-Host
if ($LASTEXITCODE -ne 0) { throw 'The Playwright adapter project did not build.' }

$driver = Join-Path $project 'bin\Debug\net8.0\.playwright'
$node = Join-Path $driver 'node\win32_x64\node.exe'
$cli = Join-Path $driver 'package\cli.js'
if (-not (Test-Path $node) -or -not (Test-Path $cli)) { throw "The Playwright driver was not found under $driver." }

$env:PLAYWRIGHT_BROWSERS_PATH = (Resolve-Path $BrowsersPath).Path
& $node $cli install chromium | Out-Host
if ($LASTEXITCODE -ne 0) { throw 'The browser install failed.' }
Write-Host "Chromium installed in $($env:PLAYWRIGHT_BROWSERS_PATH)"
dotnet build-server shutdown | Out-Null
