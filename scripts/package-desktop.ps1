param(
    [string]$RuntimeIdentifier = "win-x64",
    [switch]$SkipInstaller
)

$ErrorActionPreference = "Stop"
$RepoRoot = Resolve-Path (Join-Path $PSScriptRoot "..")
$DesktopDir = Join-Path $RepoRoot "apps\desktop"
$RuntimeOut = Join-Path $DesktopDir "runtime"

Write-Host "1. Publishing PocketPilot .NET 10 runtime ($RuntimeIdentifier)..." -ForegroundColor Cyan
if (Test-Path $RuntimeOut) { Remove-Item $RuntimeOut -Recurse -Force }
dotnet publish (Join-Path $RepoRoot "src\PocketPilot.Cli\PocketPilot.Cli.csproj") `
    -c Release -r $RuntimeIdentifier --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
    -o $RuntimeOut
if ($LASTEXITCODE -ne 0) { throw "Runtime publish failed." }

Write-Host "2. Building PocketPilot Desktop IDE (Electron + Vite)..." -ForegroundColor Cyan
Push-Location $DesktopDir
try {
    npm.cmd run typecheck
    if ($LASTEXITCODE -ne 0) { throw "Desktop typecheck failed." }

    npm.cmd run build
    if ($LASTEXITCODE -ne 0) { throw "Desktop build failed." }

    if (-not $SkipInstaller) {
        Write-Host "3. Packaging installer with electron-builder..." -ForegroundColor Cyan
        $env:CSC_IDENTITY_AUTO_DISCOVERY = "false"
        npx.cmd electron-builder --win
        if ($LASTEXITCODE -ne 0) { throw "electron-builder failed." }
    }
}
finally {
    Pop-Location
}

Write-Host "Done! Runtime staged in $RuntimeOut" -ForegroundColor Green
