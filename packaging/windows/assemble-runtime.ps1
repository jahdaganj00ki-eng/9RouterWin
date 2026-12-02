# Assemble the 9Router Windows runtime layout (portable Node + Next standalone build).
# Produces: <repo>/packaging/windows/dist/9Router/ with node.exe + app\ (server + node_modules).
# The launcher exe + WebView2 DLLs are copied in by the workflow after `dotnet build`.
#
# NOTE: package-lock.json is git-ignored in this repo, so we use `npm install` (not `npm ci`).

[CmdletBinding()]
param(
    [string]$RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path,
    [string]$DistDir  = (Join-Path $PSScriptRoot 'dist')
)

$ErrorActionPreference = 'Stop'

function Copy-Tree {
    param([string]$Source, [string]$Destination)
    if (-not (Test-Path $Source)) { throw "Missing source: $Source" }
    New-Item -ItemType Directory -Force -Path $Destination | Out-Null
    # robocopy: exit codes 0-7 are success; >=8 is failure.
    robocopy $Source $Destination /E /NFL /NDL /NJH /NJS /NP /R:1 /W:1 | Out-Null
    if ($LASTEXITCODE -ge 8) { throw "robocopy failed ($LASTEXITCODE): $Source -> $Destination" }
    $global:LASTEXITCODE = 0
}

$StageRoot = Join-Path $DistDir '9Router'
$AppDir    = Join-Path $StageRoot 'app'

Write-Host "==> Cleaning staging dir"
if (Test-Path $StageRoot) { Remove-Item -Recurse -Force $StageRoot }
New-Item -ItemType Directory -Force -Path $AppDir | Out-Null

Write-Host "==> Installing root dependencies (npm install)"
Push-Location $RepoRoot
try {
    $env:NEXT_TELEMETRY_DISABLED = '1'
    npm install --no-audit --no-fund
    if ($LASTEXITCODE -ne 0) { throw "npm install failed ($LASTEXITCODE)" }
} finally {
    Pop-Location
}

Write-Host "==> Building Next.js standalone (npm run build)"
Push-Location $RepoRoot
try {
    npm run build
    if ($LASTEXITCODE -ne 0) { throw "npm run build failed ($LASTEXITCODE)" }
} finally {
    Pop-Location
}

$NextDir = Join-Path $RepoRoot '.next'
$Standalone = Join-Path $NextDir 'standalone'
if (-not (Test-Path (Join-Path $Standalone 'server.js'))) {
    throw "Standalone build not found (expected $Standalone\server.js)"
}

Write-Host "==> Copying standalone build -> app"
Copy-Tree -Source $Standalone -Destination $AppDir

Write-Host "==> Copying static assets"
Copy-Tree -Source (Join-Path $NextDir 'static') -Destination (Join-Path $AppDir '.next\static')

Write-Host "==> Copying public/"
Copy-Tree -Source (Join-Path $RepoRoot 'public') -Destination (Join-Path $AppDir 'public')

Write-Host "==> Copying custom-server.js"
Copy-Item (Join-Path $RepoRoot 'custom-server.js') (Join-Path $AppDir 'custom-server.js') -Force

Write-Host "==> Copying src/mitm (MITM child spawned by initializeApp)"
Copy-Tree -Source (Join-Path $RepoRoot 'src\mitm') -Destination (Join-Path $AppDir 'src\mitm')

Write-Host "==> Copying runtime node_modules (external / not traced)"
$NodeModules = Join-Path $RepoRoot 'node_modules'
foreach ($pkg in @('sql.js','open','undici','node-machine-id','node-forge','next')) {
    $src = Join-Path $NodeModules $pkg
    if (-not (Test-Path $src)) { Write-Warning "node_modules/$pkg not found (skipping)"; continue }
    Copy-Tree -Source $src -Destination (Join-Path $AppDir "node_modules\$pkg")
}

Write-Host "==> Copying DeepSeek PoW worker files (runtime-loaded, not traced)"
$PowSrc = Join-Path $RepoRoot 'open-sse\lib'
$PowDst = Join-Path $AppDir 'open-sse\lib'
New-Item -ItemType Directory -Force -Path $PowDst | Out-Null
foreach ($f in @('deepseek-pow-worker.mjs','deepseek-pow-hash.js')) {
    $p = Join-Path $PowSrc $f
    if (-not (Test-Path $p)) { throw "Missing DeepSeek PoW file: $p" }
    Copy-Item $p (Join-Path $PowDst $f) -Force
}

Write-Host "==> Installing lazy runtime deps (wreq-js, playwright-core) in isolation"
# lazyRuntime.js needs these resolvable from app node_modules; bundled node.exe has no npm.
# Dir name must be a valid npm package name (no leading dot), so use 'lazy-runtime'.
$LazyDir = Join-Path $PSScriptRoot 'lazy-runtime'
if (Test-Path $LazyDir) { Remove-Item -Recurse -Force $LazyDir }
New-Item -ItemType Directory -Force -Path $LazyDir | Out-Null
Set-Content -Path (Join-Path $LazyDir 'package.json') -Value '{"name":"9router-lazy-runtime","private":true}' -Encoding utf8
Push-Location $LazyDir
try {
    npm install --no-save --no-audit --no-fund wreq-js playwright-core
    if ($LASTEXITCODE -ne 0) { throw "lazy runtime npm install failed ($LASTEXITCODE)" }
} finally {
    Pop-Location
}
Copy-Tree -Source (Join-Path $LazyDir 'node_modules') -Destination (Join-Path $AppDir 'node_modules')

Write-Host "==> Copying node.exe"
$nodeCmd = Get-Command node -ErrorAction Stop
Copy-Item $nodeCmd.Source (Join-Path $StageRoot 'node.exe') -Force

Write-Host ""
Write-Host "Runtime assembled at: $StageRoot"
Write-Host "Next: dotnet build the launcher, copy its outputs into the staging dir, then run ISCC."