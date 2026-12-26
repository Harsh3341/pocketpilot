param(
    [string]$ManifestPath = (Join-Path $PSScriptRoot 'manifest.json'),
    [switch]$KeepWorkspaces
)

$ErrorActionPreference = 'Stop'

function Resolve-FixturePath {
    param([string]$Root, [string]$RelativePath)
    if ([string]::IsNullOrWhiteSpace($RelativePath) -or [IO.Path]::IsPathRooted($RelativePath)) {
        throw "Fixture path must be non-empty and relative: '$RelativePath'."
    }
    $segments = $RelativePath -split '[\\/]'
    if ($segments -contains '..') { throw "Fixture path escapes its workspace: '$RelativePath'." }
    $fullRoot = [IO.Path]::GetFullPath($Root).TrimEnd([IO.Path]::DirectorySeparatorChar, [IO.Path]::AltDirectorySeparatorChar)
    $fullPath = [IO.Path]::GetFullPath((Join-Path $fullRoot $RelativePath))
    $prefix = $fullRoot + [IO.Path]::DirectorySeparatorChar
    if (-not $fullPath.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase)) {
        throw "Fixture path escapes its workspace: '$RelativePath'."
    }
    return $fullPath
}

function Invoke-Git {
    param([string]$WorkingDirectory, [string[]]$Arguments)
    $start = [Diagnostics.ProcessStartInfo]::new('git')
    $start.WorkingDirectory = $WorkingDirectory
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    foreach ($name in @($start.Environment.Keys)) {
        if ($name -like 'GIT_CONFIG_*' -or $name -in @('GIT_DIR', 'GIT_WORK_TREE', 'GIT_INDEX_FILE')) {
            [void]$start.Environment.Remove($name)
        }
    }
    foreach ($argument in $Arguments) { [void]$start.ArgumentList.Add($argument) }
    $process = [Diagnostics.Process]::Start($start)
    try {
        $stdout = $process.StandardOutput.ReadToEnd()
        $stderr = $process.StandardError.ReadToEnd()
        $process.WaitForExit()
        if ($process.ExitCode -ne 0) { throw "git $($Arguments -join ' ') failed: $stderr" }
        return $stdout.Trim()
    } finally {
        $process.Dispose()
    }
}

function Write-FixtureFiles {
    param([string]$Root, [object]$Files)
    foreach ($property in $Files.PSObject.Properties) {
        $path = Resolve-FixturePath $Root $property.Name
        [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($path))
        [IO.File]::WriteAllText($path, [string]$property.Value, [Text.UTF8Encoding]::new($false))
    }
}

function Assert-Expected {
    param([bool]$Condition, [string]$Message)
    if (-not $Condition) { throw $Message }
}

function Test-TaskDependsOn {
    param([object[]]$Tasks, [string]$TaskId, [string]$AncestorId)
    $task = $Tasks | Where-Object id -eq $TaskId | Select-Object -First 1
    if ($null -eq $task) { return $false }
    foreach ($dependency in $task.dependsOn) {
        if ($dependency -eq $AncestorId -or (Test-TaskDependsOn $Tasks $dependency $AncestorId)) { return $true }
    }
    return $false
}

$manifestFile = (Resolve-Path -LiteralPath $ManifestPath).Path
& (Join-Path $PSScriptRoot 'validate-manifest.ps1') -ManifestPath $manifestFile
if ($LASTEXITCODE -ne 0) { throw 'Manifest validation failed.' }
$manifest = Get-Content -LiteralPath $manifestFile -Raw | ConvertFrom-Json
$runRoot = Join-Path $PSScriptRoot (".tmp-run-" + [Guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($runRoot)
$results = [Collections.Generic.List[object]]::new()

try {
    foreach ($scenario in $manifest.scenarios) {
        $scenarioRoot = Join-Path $runRoot $scenario.id
        $baseRoot = Join-Path $scenarioRoot 'base'
        [void][IO.Directory]::CreateDirectory($baseRoot)
        Write-FixtureFiles $baseRoot $scenario.workspace.initialFiles
        Invoke-Git $baseRoot @('init', '--quiet') | Out-Null
        Invoke-Git $baseRoot @('config', 'user.email', 'fixture@pocketpilot.local') | Out-Null
        Invoke-Git $baseRoot @('config', 'user.name', 'PocketPilot Fixture') | Out-Null
        Invoke-Git $baseRoot @('add', '--all') | Out-Null
        Invoke-Git $baseRoot @('commit', '--quiet', '-m', [string]$scenario.workspace.baseCommitLabel) | Out-Null

        $mainRoot = Join-Path $scenarioRoot 'main-workspace'
        [void][IO.Directory]::CreateDirectory($mainRoot)
        Get-ChildItem -LiteralPath $baseRoot -Force | Where-Object Name -ne '.git' | Copy-Item -Destination $mainRoot -Recurse -Force
        foreach ($change in $scenario.workspace.preExistingChanges) {
            if ($null -eq $change.path -or $null -eq $change.content) {
                throw "Scenario '$($scenario.id)' preExistingChanges entries must have path and content fields."
            }
            $path = Resolve-FixturePath $mainRoot ([string]$change.path)
            [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($path))
            [IO.File]::WriteAllText($path, [string]$change.content, [Text.UTF8Encoding]::new($false))
        }

        $taskResults = @{}
        $taskStatuses = @{}
        $completed = [Collections.Generic.List[string]]::new()
        $blocked = $false
        $paused = $false
        $dispatchCount = 0
        $changedPathSet = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
        $writeOwners = @{}
        $conflictingPaths = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
        foreach ($scripted in $scenario.scriptedProvider) {
            $task = $scenario.tasks | Where-Object id -eq $scripted.taskId | Select-Object -First 1
            if ($scripted.outcome -eq 'reconcile') {
                Assert-Expected ($taskResults.ContainsKey($task.id)) "Scenario '$($scenario.id)' tried to reconcile an unknown attempt."
                continue
            }
            if ($scripted.dispatchAllowed -eq $false) { $paused = $true; continue }
            if ($scripted.outcome -eq 'quota-exhausted') { $paused = $true; continue }

            $dependencyReady = @($task.dependsOn | Where-Object { -not $completed.Contains($_) }).Count -eq 0
            Assert-Expected $dependencyReady "Scenario '$($scenario.id)' dispatched '$($task.id)' before its dependencies."
            $dispatchCount++
            $taskRoot = Join-Path (Join-Path $scenarioRoot 'tasks') $task.id
            [void][IO.Directory]::CreateDirectory($taskRoot)
            Get-ChildItem -LiteralPath $baseRoot -Force | Where-Object Name -ne '.git' | Copy-Item -Destination $taskRoot -Recurse -Force
            Invoke-Git $taskRoot @('init', '--quiet') | Out-Null
            Invoke-Git $taskRoot @('config', 'user.email', 'fixture@pocketpilot.local') | Out-Null
            Invoke-Git $taskRoot @('config', 'user.name', 'PocketPilot Fixture') | Out-Null
            Invoke-Git $taskRoot @('add', '--all') | Out-Null
            Invoke-Git $taskRoot @('commit', '--quiet', '-m', 'fixture-task-base') | Out-Null
            foreach ($dependency in $task.dependsOn) {
                if ($taskResults.ContainsKey($dependency)) { Write-FixtureFiles $taskRoot $taskResults[$dependency].writes }
            }

            if ($scripted.outcome -eq 'completed') {
                Write-FixtureFiles $taskRoot $scripted.writes
                foreach ($writtenPath in $scripted.writes.PSObject.Properties.Name) {
                    $normalizedPath = $writtenPath.Replace('\', '/')
                    [void]$changedPathSet.Add($normalizedPath)
                    if ($writeOwners.ContainsKey($normalizedPath)) {
                        foreach ($owner in $writeOwners[$normalizedPath]) {
                            if (-not (Test-TaskDependsOn $scenario.tasks $task.id $owner) -and -not (Test-TaskDependsOn $scenario.tasks $owner $task.id)) {
                                [void]$conflictingPaths.Add($normalizedPath)
                            }
                        }
                    }
                    if (-not $writeOwners.ContainsKey($normalizedPath)) { $writeOwners[$normalizedPath] = [Collections.Generic.List[string]]::new() }
                    $writeOwners[$normalizedPath].Add($task.id)
                }
                $checksPassed = $true
                foreach ($check in $scripted.checks) {
                    # Check commands are fixture evidence. This runner never executes commands from JSON.
                    if ($check.exitCode -ne 0 -or $check.status -ne 'passed') { $checksPassed = $false }
                }
                if ($checksPassed) { $completed.Add($task.id); $taskStatuses[$task.id] = 'Completed' } else { $blocked = $true; $taskStatuses[$task.id] = 'Failed' }
            } elseif ($scripted.outcome -eq 'interrupted-after-turn-persisted') {
                Write-FixtureFiles $taskRoot $scripted.writes
                foreach ($writtenPath in $scripted.writes.PSObject.Properties.Name) { [void]$changedPathSet.Add($writtenPath.Replace('\', '/')) }
                $completed.Add($task.id)
                $taskStatuses[$task.id] = 'Completed'
            } elseif ($scripted.outcome -eq 'blocked') {
                $blocked = $true
                $taskStatuses[$task.id] = 'Blocked'
            } else {
                throw "Unsupported fake-provider outcome '$($scripted.outcome)' in '$($scenario.id)'."
            }
            $taskResults[$task.id] = [pscustomobject]@{ root = $taskRoot; writes = $scripted.writes; outcome = $scripted.outcome }
        }

        if ($conflictingPaths.Count -gt 0) { $blocked = $true }
        $changedPaths = @($changedPathSet | Sort-Object)
        $missionStatus = if ($blocked) { 'Blocked' } elseif ($paused) { 'Paused' } elseif ($completed.Count -eq $scenario.tasks.Count) { 'Completed' } else { 'Pending' }
        if ($scenario.assertions.missionStatus) {
            Assert-Expected ($missionStatus -eq $scenario.assertions.missionStatus) "Scenario '$($scenario.id)' expected mission status '$($scenario.assertions.missionStatus)' but simulated '$missionStatus'."
        }
        if ($scenario.assertions.attemptCount) {
            Assert-Expected ($dispatchCount -eq $scenario.assertions.attemptCount) "Scenario '$($scenario.id)' expected $($scenario.assertions.attemptCount) dispatches but simulated $dispatchCount."
        }
        if ($scenario.assertions.taskStatuses) {
            foreach ($expectedTask in $scenario.assertions.taskStatuses.PSObject.Properties) {
                Assert-Expected ($taskStatuses[$expectedTask.Name] -eq $expectedTask.Value) "Scenario '$($scenario.id)' expected task '$($expectedTask.Name)' status '$($expectedTask.Value)' but simulated '$($taskStatuses[$expectedTask.Name])'."
            }
        }
        if ($scenario.assertions.taskStatus) {
            $expectedTask = $scenario.tasks | Select-Object -First 1
            Assert-Expected ($taskStatuses[$expectedTask.id] -eq $scenario.assertions.taskStatus) "Scenario '$($scenario.id)' expected task '$($expectedTask.id)' status '$($scenario.assertions.taskStatus)' but simulated '$($taskStatuses[$expectedTask.id])'."
        }
        if ($scenario.assertions.duplicateDispatches -eq 0) {
            Assert-Expected ($dispatchCount -eq 1) "Scenario '$($scenario.id)' dispatched more than once during recovery simulation."
        }
        if ($scenario.assertions.changedPaths) {
            foreach ($expectedPath in $scenario.assertions.changedPaths) {
                Assert-Expected ($changedPaths -contains $expectedPath) "Scenario '$($scenario.id)' did not capture changed path '$expectedPath'."
            }
        }
        if ($scenario.assertions.integrationMustPause) {
            Assert-Expected ($conflictingPaths.Count -gt 0 -and $blocked) "Scenario '$($scenario.id)' did not pause integration for its write conflict."
        }
        if ($scenario.assertions.preserveBothTaskResults) {
            Assert-Expected ($taskResults.ContainsKey('runtime-timeout') -and $taskResults.ContainsKey('docs-default')) "Scenario '$($scenario.id)' did not preserve both independent task results."
        }
        if ($scenario.assertions.automaticConflictResolution -eq $false) {
            Assert-Expected ($conflictingPaths.Count -gt 0) "Scenario '$($scenario.id)' unexpectedly resolved a write conflict automatically."
        }
        $results.Add([pscustomobject]@{ scenario = $scenario.id; status = $missionStatus; completedTasks = @($completed); changedPaths = $changedPaths; dispatches = $dispatchCount })
    }
    $results | ConvertTo-Json -Depth 8
    Write-Output "Ran $($results.Count) deterministic scenarios. Fixture check commands were recorded but not executed."
    if ($KeepWorkspaces) { Write-Output "Temporary fixture root retained at $runRoot" }
}
finally {
    if (-not $KeepWorkspaces -and (Test-Path -LiteralPath $runRoot)) {
        $resolvedRunRoot = [IO.Path]::GetFullPath($runRoot)
        $fixturePrefix = [IO.Path]::GetFullPath($PSScriptRoot).TrimEnd([IO.Path]::DirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar
        if (-not $resolvedRunRoot.StartsWith($fixturePrefix, [StringComparison]::OrdinalIgnoreCase) -or [IO.Path]::GetFileName($resolvedRunRoot) -notmatch '^\.tmp-run-[a-f0-9]{32}$') {
            throw 'Refusing to remove a path outside the generated mission evaluation temporary root.'
        }
        $lastCleanupError = $null
        for ($attempt = 0; $attempt -lt 5; $attempt++) {
            try {
                Remove-Item -LiteralPath $resolvedRunRoot -Recurse -Force -ErrorAction Stop
                $lastCleanupError = $null
                break
            } catch {
                $lastCleanupError = $_
                Start-Sleep -Milliseconds 250
            }
        }
        if ($null -ne $lastCleanupError) { throw "Could not remove the generated fixture root '$resolvedRunRoot': $($lastCleanupError.Exception.Message)" }
    }
}
