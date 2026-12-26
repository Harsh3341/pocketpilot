param(
    [string]$ManifestPath = (Join-Path $PSScriptRoot 'manifest.json')
)

$ErrorActionPreference = 'Stop'

function Assert-Valid {
    param(
        [bool]$Condition,
        [string]$Message
    )

    if (-not $Condition) {
        throw $Message
    }
}

function Test-HasProperties {
    param(
        [object]$Value,
        [string[]]$Names
    )

    if ($null -eq $Value) { return $false }
    foreach ($name in $Names) {
        if ($null -eq $Value.PSObject.Properties[$name]) { return $false }
    }
    return $true
}

try {
    $manifestFile = (Resolve-Path -LiteralPath $ManifestPath).Path
    $manifest = Get-Content -LiteralPath $manifestFile -Raw | ConvertFrom-Json

    Assert-Valid ($manifest.version -eq 1) 'Manifest version must be 1.'
    Assert-Valid ($manifest.kind -eq 'deterministic-fixture-definitions') 'Manifest kind must identify deterministic fixture definitions.'
    Assert-Valid (Test-HasProperties $manifest.provider @('name', 'mode', 'network')) 'Provider metadata is incomplete.'
    Assert-Valid ($manifest.provider.name -eq 'fake') 'Provider name must be fake.'
    Assert-Valid ($manifest.provider.mode -eq 'scripted') 'Provider mode must be scripted.'
    Assert-Valid ($manifest.provider.network -eq $false) 'Provider network metadata must be false.'
    Assert-Valid ($manifest.scenarios -is [System.Array] -and $manifest.scenarios.Count -gt 0) 'Manifest must contain at least one scenario.'

    $scenarioIds = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::Ordinal)
    foreach ($scenario in $manifest.scenarios) {
        Assert-Valid (Test-HasProperties $scenario @('id', 'title', 'goal', 'workspace', 'tasks', 'scriptedProvider', 'assertions')) 'A scenario is missing a required field.'
        Assert-Valid (-not [string]::IsNullOrWhiteSpace($scenario.id)) 'Scenario ID cannot be empty.'
        Assert-Valid ($scenarioIds.Add($scenario.id)) "Duplicate scenario ID '$($scenario.id)'."
        Assert-Valid (Test-HasProperties $scenario.workspace @('initialFiles', 'preExistingChanges')) "Scenario '$($scenario.id)' workspace data is incomplete."
        Assert-Valid ($scenario.workspace.initialFiles -is [pscustomobject]) "Scenario '$($scenario.id)' initialFiles must be an object keyed by relative path."
        Assert-Valid ($scenario.tasks -is [System.Array] -and $scenario.tasks.Count -gt 0) "Scenario '$($scenario.id)' must contain at least one task."
        Assert-Valid ($scenario.scriptedProvider -is [System.Array] -and $scenario.scriptedProvider.Count -gt 0) "Scenario '$($scenario.id)' must contain scripted provider entries."

        $taskIds = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::Ordinal)
        foreach ($task in $scenario.tasks) {
            Assert-Valid (Test-HasProperties $task @('id', 'role', 'dependsOn', 'writeScope')) "Scenario '$($scenario.id)' has a task with missing fields."
            Assert-Valid (-not [string]::IsNullOrWhiteSpace($task.id)) "Scenario '$($scenario.id)' has an empty task ID."
            Assert-Valid ($taskIds.Add($task.id)) "Scenario '$($scenario.id)' has duplicate task ID '$($task.id)'."
            Assert-Valid ($task.dependsOn -is [System.Array]) "Task '$($task.id)' dependsOn must be an array."
            Assert-Valid ($task.writeScope -is [System.Array]) "Task '$($task.id)' writeScope must be an array."
        }

        foreach ($task in $scenario.tasks) {
            foreach ($dependency in $task.dependsOn) {
                Assert-Valid ($dependency -ne $task.id) "Task '$($task.id)' cannot depend on itself."
                Assert-Valid ($taskIds.Contains($dependency)) "Task '$($task.id)' references missing dependency '$dependency'."
            }
        }

        foreach ($entry in $scenario.scriptedProvider) {
            Assert-Valid (Test-HasProperties $entry @('taskId', 'outcome')) "Scenario '$($scenario.id)' has an incomplete scripted provider entry."
            Assert-Valid ($taskIds.Contains($entry.taskId)) "Scenario '$($scenario.id)' provider script references missing task '$($entry.taskId)'."
        }

        foreach ($path in $scenario.workspace.initialFiles.PSObject.Properties.Name) {
            Assert-Valid (-not [System.IO.Path]::IsPathRooted($path)) "Scenario '$($scenario.id)' contains rooted fixture path '$path'."
            $segments = $path -split '[\\/]'
            Assert-Valid (-not ($segments -contains '..')) "Scenario '$($scenario.id)' contains parent traversal in fixture path '$path'."
        }
    }

    Write-Output "Validated $($scenarioIds.Count) mission scenarios. No provider commands were executed."
    exit 0
}
catch {
    [Console]::Error.WriteLine("Mission fixture validation failed: $($_.Exception.Message)")
    exit 1
}
