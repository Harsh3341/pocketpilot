& "$PSScriptRoot/publish.ps1"
$publishExitCode = $LASTEXITCODE
& "$PSScriptRoot/package.ps1"
exit $publishExitCode
