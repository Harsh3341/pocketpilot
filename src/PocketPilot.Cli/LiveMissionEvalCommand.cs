using System.Diagnostics;
using System.Text;
using System.Text.Json;
using PocketPilot.Contracts;
using PocketPilot.Core;
using PocketPilot.Runtime.Ipc;
using PocketPilot.Runtime.Orchestration;

namespace PocketPilot.Cli;

internal static class LiveMissionEvalCommand
{
    private sealed record Options(string Manifest, string Provider, string Variant, string RunId, string Output,
        string WorkspaceRoot, string ModelSettings, int MaxTurns, int MaxSeconds, int MaxConcurrency);

    public static async Task<int> RunAsync(string[] args)
    {
        if (!TryParse(args, out Options? options, out string error))
        {
            Console.Error.WriteLine(error);
            Console.Error.WriteLine("Usage: PocketPilot eval mission-live --manifest PATH --provider NAME --variant engine --run-id ID --output JSONL --workspace-root EMPTY_PATH --model-settings LABEL --max-dispatch-turns N --max-elapsed-seconds N --max-concurrency 1..4 --acknowledge-live-provider-costs");
            return 2;
        }
        try
        {
            string manifestPath = Path.GetFullPath(options!.Manifest);
            using JsonDocument manifest = JsonDocument.Parse(await File.ReadAllTextAsync(manifestPath));
            JsonElement scenarios = manifest.RootElement.GetProperty("scenarios");
            if (scenarios.ValueKind != JsonValueKind.Array || scenarios.GetArrayLength() == 0)
                throw new InvalidOperationException("The manifest needs at least one mission scenario.");
            string root = Path.GetFullPath(options.WorkspaceRoot);
            if (Directory.Exists(root) && Directory.EnumerateFileSystemEntries(root).Any())
                throw new InvalidOperationException("Workspace root must be empty. Existing files are preserved.");
            Directory.CreateDirectory(root);
            string output = Path.GetFullPath(options.Output);
            string relativeOutput = Path.GetRelativePath(root, output);
            if (relativeOutput == "." || (!Path.IsPathRooted(relativeOutput) &&
                !relativeOutput.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)))
                throw new InvalidOperationException("Output manifest must be outside the evaluation workspace root.");
            if (File.Exists(output) && (await File.ReadAllLinesAsync(output)).Any(line =>
                line.Contains($"\"runId\":\"{options.RunId}-", StringComparison.Ordinal)))
                throw new InvalidOperationException("Run ID already exists in output.");
            Directory.CreateDirectory(Path.GetDirectoryName(output)!);

            AppConfig config = AppConfig.Load([]);
            await using RuntimeIpcClient client = new(config.IpcEndpoint);
            RuntimeStatusDto status = await client.GetStatusAsync();
            if (!status.Providers.Contains(options.Provider, StringComparer.OrdinalIgnoreCase))
                throw new InvalidOperationException($"Provider '{options.Provider}' is not registered in the running runtime.");
            IReadOnlyList<ProviderLimitsDto> limits = await client.GetProviderUsageLimitsAsync();
            ProviderLimitsDto? selected = limits.FirstOrDefault(item => item.Provider.Equals(options.Provider, StringComparison.OrdinalIgnoreCase));
            if (selected?.Windows.Any(window => window.UsedPercent >= 100 &&
                (window.ResetsAt is null || window.ResetsAt > DateTimeOffset.UtcNow)) == true)
                throw new InvalidOperationException("Provider reports an exhausted quota. No run was started.");
            if (selected?.Status is not null)
                Console.Error.WriteLine($"Provider quota status is unknown or limited: {selected.Status}");

            int index = 0;
            foreach (JsonElement scenario in scenarios.EnumerateArray())
            {
                string scenarioId = scenario.GetProperty("id").GetString() ?? throw new InvalidOperationException("Scenario ID is missing.");
                if (!System.Text.RegularExpressions.Regex.IsMatch(scenarioId, "^[A-Za-z0-9_-]{1,80}$"))
                    throw new InvalidOperationException("Scenario ID contains unsafe workspace path characters.");
                string workspace = Path.Combine(root, scenarioId);
                Directory.CreateDirectory(workspace);
                WriteFixtureFiles(workspace, scenario.GetProperty("workspace").GetProperty("initialFiles"));
                await Git(workspace, "init", "--quiet");
                await Git(workspace, "config", "user.email", "mission-eval@pocketpilot.local");
                await Git(workspace, "config", "user.name", "PocketPilot mission evaluation");
                await Git(workspace, "add", "--all");
                await Git(workspace, "commit", "--quiet", "-m", scenario.GetProperty("workspace").GetProperty("baseCommitLabel").GetString() ?? "mission evaluation baseline");
                string baseTree = (await Git(workspace, "rev-parse", "HEAD^{tree}")).Trim();

                var mission = await client.CreateMissionAsync(new CreateMissionRequest(workspace, scenario.GetProperty("goal").GetString() ?? scenarioId,
                    Mode: "Manual", MaxConcurrency: options.MaxConcurrency, MaxDispatchTurns: options.MaxTurns, MaxElapsedSeconds: options.MaxSeconds));
                JsonElement[] taskSpecs = scenario.GetProperty("tasks").EnumerateArray().ToArray();
                foreach (JsonElement spec in taskSpecs)
                {
                    string[] depends = spec.TryGetProperty("dependsOn", out JsonElement d) ? d.EnumerateArray().Select(x => x.GetString() ?? "").ToArray() : [];
                    string[] scope = spec.TryGetProperty("writeScope", out JsonElement w) ? w.EnumerateArray().Select(x => x.GetString() ?? "").ToArray() : [];
                    string[] checks = spec.TryGetProperty("requiredChecks", out JsonElement c) ? c.EnumerateArray().Select(x => x.GetString() ?? "").ToArray() : [];
                    string taskId = spec.GetProperty("id").GetString() ?? "";
                    await client.AddMissionTaskAsync(new(mission.Id, taskId, spec.GetProperty("role").GetString() ?? "worker",
                        depends, scope, checks, taskId));
                }

                using CancellationTokenSource budget = new(TimeSpan.FromSeconds(options.MaxSeconds + 15));
                bool stop = false;
                bool elapsedLimitReached = false;
                while (!stop)
                {
                    MissionDto current = await client.GetMissionAsync(mission.Id, budget.Token)
                        ?? throw new InvalidOperationException("Mission disappeared during evaluation.");
                    if (current.Tasks.All(task => task.Status is "Completed" or "Failed" or "Cancelled")) break;
                    MissionTaskDto[] running = current.Tasks.Where(task => task.Status == "Running").ToArray();
                    bool dispatched = false;
                    foreach (MissionTaskDto ready in current.Tasks.Where(task => task.Status == "Pending" && task.DependsOn.All(id =>
                        current.Tasks.Any(parent => parent.Id == id && parent.Status == "Completed"))))
                    {
                        if (running.Length >= options.MaxConcurrency) break;
                        if (running.Any(active => !MissionTaskGraph.AreWriteScopesDisjoint(ready, active))) continue;
                        try
                        {
                            await client.StartMissionTaskAsync(new StartMissionTaskRequest(mission.Id, ready.Id, options.Provider, UseWorktree: true), budget.Token);
                            running = [.. running, ready with { Status = "Running" }];
                            dispatched = true;
                        }
                        catch (InvalidOperationException)
                        {
                            stop = true;
                            foreach (MissionTaskDto active in running)
                                await client.CancelMissionTaskAsync(new CancelMissionTaskRequest(mission.Id, active.Id));
                            break;
                        }
                    }
                    if (stop) break;
                    if (running.Length == 0 && !dispatched) break;
                    try { await Task.Delay(500, budget.Token); }
                    catch (OperationCanceledException) when (budget.IsCancellationRequested)
                    {
                        elapsedLimitReached = true;
                        foreach (MissionTaskDto active in running)
                            await client.CancelMissionTaskAsync(new CancelMissionTaskRequest(mission.Id, active.Id));
                        break;
                    }
                }
                MissionDto result = await client.GetMissionAsync(mission.Id, CancellationToken.None)
                    ?? throw new InvalidOperationException("Mission disappeared before result capture.");
                if (result.Tasks.Any(task => task.Status == "Running"))
                {
                    using CancellationTokenSource settle = new(TimeSpan.FromSeconds(10));
                    while (result.Tasks.Any(task => task.Status == "Running") && !settle.IsCancellationRequested)
                    {
                        await Task.Delay(250, settle.Token).ContinueWith(_ => { }, CancellationToken.None);
                        result = await client.GetMissionAsync(mission.Id, CancellationToken.None) ?? result;
                    }
                }
                string[] changedPaths = result.Tasks.SelectMany(task => task.Attempts).SelectMany(attempt => attempt.ChangedFiles)
                    .Select(file => file.Path).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
                long? input = SumUsage(result, usage => usage.InputTokens);
                long? outputTokens = SumUsage(result, usage => usage.OutputTokens);
                var record = new
                {
                    runId = $"{options.RunId}-{scenarioId}-{index++}",
                    variant = options.Variant,
                    scenario = scenarioId,
                    revision = baseTree,
                    instructions = result.Goal,
                    modelSettings = options.ModelSettings,
                    budget = $"dispatches:{options.MaxTurns};elapsedSeconds:{options.MaxSeconds};concurrency:{options.MaxConcurrency}",
                    provider = options.Provider,
                    missionId = result.Id,
                    workspacePath = workspace,
                    status = result.Status,
                    elapsedLimitReached,
                    taskStatuses = result.Tasks.Select(task => new { task.Id, task.Status }).ToArray(),
                    changedPaths,
                    inputTokens = input,
                    outputTokens,
                    tokens = input.HasValue && outputTokens.HasValue ? input.Value + outputTokens.Value : (long?)null,
                    tokenBasis = "input+output",
                    costUsd = result.Tasks.SelectMany(task => task.Attempts).Any() &&
                        result.Tasks.SelectMany(task => task.Attempts).All(attempt => attempt.Usage?.CostUsd is not null)
                        ? result.Tasks.SelectMany(task => task.Attempts).Sum(attempt => attempt.Usage!.CostUsd!.Value)
                        : (decimal?)null,
                    elapsedSeconds = (DateTimeOffset.UtcNow - result.CreatedAt).TotalSeconds,
                    checksExecutedByHarness = false,
                    humanReviewRequired = true,
                    checksPassed = (bool?)null,
                    diffAccepted = (bool?)null,
                    falseSuccess = (bool?)null,
                    lostEdits = (bool?)null,
                    unauthorizedChanges = (bool?)null,
                };
                await File.AppendAllTextAsync(output, JsonSerializer.Serialize(record) + Environment.NewLine);
                Console.WriteLine($"Recorded {scenarioId} as {result.Status}. Review independent checks and blinded diff before scoring.");
                if (stop || budget.IsCancellationRequested) break;
            }
            return 0;
        }
        catch (Exception ex) when (ex is IOException or JsonException or InvalidOperationException or ArgumentException or OperationCanceledException)
        {
            Console.Error.WriteLine($"Live mission evaluation stopped safely: {ex.Message}");
            return 1;
        }
    }

    private static long? SumUsage(MissionDto mission, Func<TurnUsageDto, long> select)
    {
        MissionAttemptDto[] attempts = mission.Tasks.SelectMany(task => task.Attempts).ToArray();
        return attempts.Length == 0 || attempts.Any(attempt => attempt.Usage is null) ? null : attempts.Sum(attempt => select(attempt.Usage!));
    }

    private static async Task<string> Git(string directory, params string[] args)
    {
        ProcessStartInfo start = new("git") { WorkingDirectory = directory, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (string name in start.Environment.Keys.ToArray())
            if (name.StartsWith("GIT_CONFIG_", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("GIT_DIR", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("GIT_WORK_TREE", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("GIT_INDEX_FILE", StringComparison.OrdinalIgnoreCase))
                start.Environment.Remove(name);
        foreach (string arg in args) start.ArgumentList.Add(arg);
        using Process process = Process.Start(start) ?? throw new InvalidOperationException("Could not start Git.");
        string stdout = await process.StandardOutput.ReadToEndAsync();
        string stderr = await process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        if (process.ExitCode != 0) throw new InvalidOperationException($"Git {args[0]} failed: {stderr.Trim()}");
        return stdout;
    }

    private static void WriteFixtureFiles(string workspace, JsonElement files)
    {
        foreach (JsonProperty file in files.EnumerateObject())
        {
            string relative = file.Name.Replace('\\', '/');
            if (Path.IsPathRooted(relative) || relative.Split('/').Any(part => part is "" or "." or ".."))
                throw new InvalidOperationException($"Unsafe fixture path '{file.Name}'.");
            string path = Path.GetFullPath(Path.Combine(workspace, relative));
            if (!path.StartsWith(Path.GetFullPath(workspace) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"Fixture escapes workspace: '{file.Name}'.");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, file.Value.GetString() ?? "");
        }
    }

    private static bool TryParse(string[] args, out Options? options, out string error)
    {
        options = null;
        error = "Live evaluation requires explicit provider, bounded mission budgets, and --acknowledge-live-provider-costs.";
        Dictionary<string, string> values = new(StringComparer.OrdinalIgnoreCase);
        bool consent = false;
        for (int index = 2; index < args.Length; index++)
        {
            if (args[index] == "--acknowledge-live-provider-costs") { consent = true; continue; }
            if (!args[index].StartsWith("--", StringComparison.Ordinal) || index + 1 >= args.Length) return false;
            if (!values.TryAdd(args[index][2..], args[++index])) return false;
        }
        string[] required = ["manifest", "provider", "variant", "run-id", "output", "workspace-root", "model-settings", "max-dispatch-turns", "max-elapsed-seconds", "max-concurrency"];
        if (!consent || required.Any(key => !values.ContainsKey(key)) ||
            values["variant"] != "engine" ||
            !int.TryParse(values["max-dispatch-turns"], out int turns) || turns is < 1 or > 100 ||
            !int.TryParse(values["max-elapsed-seconds"], out int seconds) || seconds is < 1 or > 86400 ||
            !int.TryParse(values["max-concurrency"], out int concurrency) || concurrency is < 1 or > 4 ||
            string.IsNullOrWhiteSpace(values["provider"]) || string.IsNullOrWhiteSpace(values["run-id"]) ||
            string.IsNullOrWhiteSpace(values["model-settings"])) return false;
        options = new(values["manifest"], values["provider"], values["variant"], values["run-id"], values["output"],
            values["workspace-root"], values["model-settings"], turns, seconds, concurrency);
        error = "";
        return true;
    }
}
