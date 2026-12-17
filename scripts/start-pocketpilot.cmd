@echo off
setlocal
cd /d "%~dp0.."
if exist "bin\Release\net10.0\PocketPilot.exe" (
  "bin\Release\net10.0\PocketPilot.exe" %*
) else (
  dotnet run -- %*
)
if errorlevel 1 pause
