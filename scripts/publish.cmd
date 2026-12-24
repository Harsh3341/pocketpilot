@echo off
setlocal
cd /d "%~dp0.."

set RID=win-x64
if /i "%PROCESSOR_ARCHITECTURE%"=="ARM64" set RID=win-arm64

dotnet publish src\PocketPilot.Cli\PocketPilot.Cli.csproj -c Release -r %RID% --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none -o publish
if errorlevel 1 exit /b 1

copy /y .env.example publish\.env.example >nul
echo Built self-contained PocketPilot.exe for %RID% in publish\
