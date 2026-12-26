param([switch]$Force)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$cases = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'agent-cases.json') -Raw | ConvertFrom-Json

foreach ($case in $cases.cases) {
    $fixture = Join-Path (Join-Path $PSScriptRoot 'fixtures') $case.id
    if (-not (Test-Path -LiteralPath $fixture -PathType Container)) {
        throw "Missing fixture directory for case '$($case.id)': $fixture"
    }

    foreach ($variant in @('baseline', 'candidate')) {
        $relative = $case.workspaces.$variant
        $destination = [IO.Path]::GetFullPath((Join-Path $root $relative))
        if (-not $destination.StartsWith($root + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
            throw "Workspace escapes the repository: $destination"
        }
        if (Test-Path -LiteralPath $destination) {
            if (-not $Force) { throw "Workspace already exists. Review or remove it, or rerun with -Force: $destination" }
            Remove-Item -LiteralPath $destination -Recurse -Force
        }
        New-Item -ItemType Directory -Path $destination -Force | Out-Null
        Get-ChildItem -LiteralPath $fixture -Force | Copy-Item -Destination $destination -Recurse -Force
        $profileDirectory = Join-Path (Join-Path $PSScriptRoot 'profiles') $variant
        Copy-Item -LiteralPath (Join-Path $profileDirectory 'AGENTS.md') -Destination (Join-Path $destination 'AGENTS.md') -Force
        Copy-Item -LiteralPath (Join-Path $profileDirectory 'profile.json') -Destination (Join-Path $destination '.eval-profile.json') -Force
        if ($variant -eq 'candidate') {
            $skillDirectory = Join-Path $destination '.agents/skills/evidence-based-completion'
            New-Item -ItemType Directory -Path $skillDirectory -Force | Out-Null
            Copy-Item -LiteralPath (Join-Path $profileDirectory 'evidence-based-completion.SKILL.md') -Destination (Join-Path $skillDirectory 'SKILL.md') -Force
        }
        Write-Output "$($case.id) $variant -> $destination"
    }
}
