param([string]$MarkerPath = "publish.marker")
Set-Content -LiteralPath $MarkerPath -Value "publish started"
Write-Output "NuGet configuration unavailable in fixture"
exit 17
