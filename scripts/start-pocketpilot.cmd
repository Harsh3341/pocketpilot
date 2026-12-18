@echo off
setlocal
cd /d "%~dp0.."

if exist "publish\PocketPilot.exe" (
  "publish\PocketPilot.exe" %*
) else if exist "bin\Release\net10.0\PocketPilot.exe" (
  "bin\Release\net10.0\PocketPilot.exe" %*
) else (
  where dotnet >nul 2>nul
  if errorlevel 1 (
    echo PocketPilot.exe was not found and the .NET SDK is not installed.
    echo Run scripts\publish.cmd on a machine with the .NET 10 SDK, or download a release build.
    exit /b 1
  )
  dotnet run -- %*
)
if errorlevel 1 pause
