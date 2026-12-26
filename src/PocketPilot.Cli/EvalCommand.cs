using System.Text;
using System.Text.Json;
using PocketPilot.Contracts;
using PocketPilot.Core;
using PocketPilot.Runtime.Ipc;

namespace PocketPilot.Cli;

internal static class EvalCommand
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false,
    };
    /// <summary>
    /// Runs an evaluation case set or compares persisted evaluation results.
    /// Run mode records case outcomes as JSONL, while compare mode reports score changes between selections.
    /// Invalid options, unavailable runtime connections, and failed cases are surfaced through the exit code.
    /// </summary>
    public static async Task<int> RunAsync(string[] args)
    {
        if (args.Length > 1 && args[1].Equals("mission-live", StringComparison.OrdinalIgnoreCase))
            return await LiveMissionEvalCommand.RunAsync(args);
        if (args.Length > 1 && args[1].Equals("compare", StringComparison.OrdinalIgnoreCase))
            return Compare(args);
        if (args.Length < 5 || !args[1].Equals("run", StringComparison.OrdinalIgnoreCase))
            return Usage();

        string provider = args[2].Trim().ToLowerInvariant();
        string casesPath = Path.GetFullPath(args[3]);
        Dictionary<string, string> options;
        try
        {
            options = ParseOptions(args, 4);
        }
        catch (ArgumentException ex)
        {
            Console.Error.WriteLine(ex.Message);
            return Usage();
        }

        if (string.IsNullOrWhiteSpace(provider)) return Usage();
        if (!options.TryGetValue("variant", out string? variant) || variant is not ("baseline" or "candidate") ||
            !options.TryGetValue("run-id", out string? runId) || string.IsNullOrWhiteSpace(runId) ||
            !options.TryGetValue("output", out string? outputPath) || string.IsNullOrWhiteSpace(outputPath))
            return Usage();

        int timeoutSeconds = 3600;
        if (options.TryGetValue("timeout-seconds", out string? timeoutText) &&
            (!int.TryParse(timeoutText, out timeoutSeconds) || timeoutSeconds <= 0))
        {
            Console.Error.WriteLine("--timeout-seconds must be a positive integer.");
            return Usage();
        }
        bool includeAssistantText = options.TryGetValue("include-assistant-text", out string? includeText) &&
            bool.TryParse(includeText, out bool parsedIncludeText) && parsedIncludeText;
        string fullOutputPath = Path.GetFullPath(outputPath);

        EvalCaseFile caseFile;
        try
        {
            string json = await File.ReadAllTextAsync(casesPath);
            caseFile = JsonSerializer.Deserialize<EvalCaseFile>(json, JsonOptions)
                ?? throw new InvalidOperationException("Eval case file is empty.");
            ValidateCases(caseFile);
            EnsureNoDuplicateResults(fullOutputPath, runId, variant, caseFile.Cases);
        }
        catch (Exception ex) when (ex is IOException or JsonException or InvalidOperationException or ArgumentException)
        {
            Console.Error.WriteLine($"Invalid eval input: {ex.Message}");
            return 2;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(fullOutputPath)!);
        AppConfig config = AppConfig.Load(args);
        await using RuntimeIpcClient client = new(config.IpcEndpoint);
        using CancellationTokenSource runCts = new();
        ConsoleCancelEventHandler cancelHandler = (_, e) =>
        {
            e.Cancel = true;
            runCts.Cancel();
        };
        Console.CancelKeyPress += cancelHandler;
        try
        {
            _ = await client.GetStatusAsync(runCts.Token);
        }
        catch (Exception ex)
        {
            Console.CancelKeyPress -= cancelHandler;
            Console.Error.WriteLine($"Could not connect to the local PocketPilot runtime: {ex.Message}");
            return 1;
        }

        int failedCases = 0;
        try
        {
            foreach (EvalCase evalCase in caseFile.Cases)
            {
                if (runCts.IsCancellationRequested) break;
                string workspacePath = Path.GetFullPath(evalCase.Workspaces[variant]);
                Console.WriteLine($"Running {evalCase.Id} in {workspacePath}");
                SessionDto? session = null;
                TurnDto? turn = null;
                bool wasCancelled = false;
                try
                {
                    session = await client.CreateSessionAsync(new CreateSessionRequest(
                        provider,
                        workspacePath,
                        Title: $"Eval {runId} {evalCase.Id}"), runCts.Token);

                    TurnModelOptionsDto? modelOptions = string.IsNullOrWhiteSpace(evalCase.Model) &&
                        string.IsNullOrWhiteSpace(evalCase.Effort)
                            ? null
                            : new TurnModelOptionsDto(evalCase.Model, evalCase.Effort);
                    TurnDto started = await client.StartTurnAsync(new StartTurnRequest(
                        session.Id,
                        evalCase.Prompt,
                        ModelOptions: modelOptions), runCts.Token);
                    turn = await WaitForTurnAsync(
                        client,
                        session.Id,
                        started.Id,
                        TimeSpan.FromSeconds(timeoutSeconds),
                        runCts.Token);
                }
                catch (OperationCanceledException) when (runCts.IsCancellationRequested)
                {
                    wasCancelled = true;
                    failedCases++;
                    if (session is not null)
                    {
                        try { await client.StopTurnAsync(session.Id, CancellationToken.None); }
                        catch { /* The turn may have already finished or failed. */ }
                    }
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine($"Case {evalCase.Id} failed to run: {ex.Message}");
                    failedCases++;
                    if (session is not null)
                    {
                        try { await client.StopTurnAsync(session.Id, CancellationToken.None); }
                        catch { /* The turn may have already finished or failed. */ }
                    }
                }

                string outcome = wasCancelled
                    ? "interrupted"
                    : turn?.Status switch
                    {
                        TurnStatus.Completed => "completed",
                        TurnStatus.Interrupted => "interrupted",
                        _ => "failed",
                    };
                if (turn is not null && outcome != "completed") failedCases++;

                IReadOnlyList<string> acceptanceCriteria = evalCase.AcceptanceCriteria ?? Array.Empty<string>();
                if (evalCase.VariantAcceptanceCriteria is not null &&
                    evalCase.VariantAcceptanceCriteria.TryGetValue(variant, out IReadOnlyList<string>? variantCriteria))
                    acceptanceCriteria = acceptanceCriteria.Concat(variantCriteria).ToArray();

                EvalResult result = new(
                    1,
                    runId,
                    variant,
                    null,
                    evalCase.Id,
                    provider,
                    turn?.Usage?.Model ?? evalCase.Model,
                    turn?.CompletedAt?.ToString("O") ?? DateTimeOffset.UtcNow.ToString("O"),
                    outcome,
                    null,
                    null,
                    turn?.Usage is null
                        ? null
                        : new EvalUsage(
                            turn.Usage!.InputTokens,
                            turn.Usage.OutputTokens,
                            turn.Usage.CacheReadTokens,
                            turn.Usage.CacheWriteTokens,
                            turn.Usage.CostUsd,
                            turn.Usage.ContextUsedTokens,
                            turn.Usage.ContextWindowTokens),
                    evalCase.FailureClass,
                    evalCase.ExpectedBehavior,
                    acceptanceCriteria,
                    includeAssistantText ? turn?.AssistantText : null);

                await File.AppendAllTextAsync(
                    fullOutputPath,
                    JsonSerializer.Serialize(result, JsonOptions) + Environment.NewLine,
                    new UTF8Encoding(false));
                Console.WriteLine($"  {outcome}; session {session?.ShortId ?? "unavailable"}; usage {(turn?.Usage is null ? "unavailable" : "recorded")}");
                if (wasCancelled) break;
            }
        }
        finally
        {
            Console.CancelKeyPress -= cancelHandler;
        }

        Console.WriteLine($"Eval run {runId} finished: {caseFile.Cases.Count - failedCases}/{caseFile.Cases.Count} turns completed.");
        Console.WriteLine($"Results appended to {fullOutputPath}");
        return failedCases == 0 ? 0 : 1;
    }

    private static async Task<TurnDto> WaitForTurnAsync(
        RuntimeIpcClient client,
        string sessionId,
        string turnId,
        TimeSpan timeout,
        CancellationToken ct)
    {
        DateTimeOffset deadline = DateTimeOffset.UtcNow + timeout;
        while (DateTimeOffset.UtcNow < deadline)
        {
            IReadOnlyList<TurnDto> turns = await client.ListTurnsAsync(sessionId, 20, ct);
            TurnDto? turn = turns.FirstOrDefault(candidate => candidate.Id == turnId);
            if (turn is not null && turn.Status != TurnStatus.Running)
                return turn;
            await Task.Delay(TimeSpan.FromMilliseconds(500), ct);
        }

        throw new TimeoutException($"Turn '{turnId}' did not finish within {timeout}.");
    }

    private static Dictionary<string, string> ParseOptions(string[] args, int start)
    {
        Dictionary<string, string> options = new(StringComparer.OrdinalIgnoreCase);
        for (int i = start; i < args.Length; i++)
        {
            string key = args[i];
            if (!key.StartsWith("--", StringComparison.Ordinal) || i + 1 >= args.Length)
                throw new ArgumentException($"Invalid eval option '{key}'.");
            options[key[2..]] = args[++i];
        }
        return options;
    }

    private static void ValidateCases(EvalCaseFile caseFile)
    {
        if (caseFile.Cases is null || caseFile.Cases.Count == 0)
            throw new InvalidOperationException("At least one eval case is required.");
        if (caseFile.Cases.Any(c => string.IsNullOrWhiteSpace(c.Id) ||
                                    c.Workspaces is null ||
                                    !c.Workspaces.TryGetValue("baseline", out string? baselinePath) ||
                                    string.IsNullOrWhiteSpace(baselinePath) ||
                                    !c.Workspaces.TryGetValue("candidate", out string? candidatePath) ||
                                    string.IsNullOrWhiteSpace(candidatePath) ||
                                    string.IsNullOrWhiteSpace(c.Prompt)))
            throw new InvalidOperationException("Every case needs an id, prompt, and baseline/candidate workspace paths.");
        if (caseFile.Cases.Select(c => c.Id).Distinct(StringComparer.Ordinal).Count() != caseFile.Cases.Count)
            throw new InvalidOperationException("Eval case ids must be unique within a run.");
    }

    private static void EnsureNoDuplicateResults(string outputPath, string runId, string variant, IReadOnlyList<EvalCase> cases)
    {
        if (!File.Exists(outputPath)) return;
        HashSet<string> existing = new(StringComparer.Ordinal);
        foreach (string line in File.ReadLines(outputPath))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            EvalResult? record = JsonSerializer.Deserialize<EvalResult>(line, JsonOptions);
            if (record is not null)
                existing.Add($"{record.RunId}\0{record.Variant}\0{record.CaseId}");
        }

        string? duplicate = cases
            .Select(c => c.Id)
            .FirstOrDefault(id => existing.Contains($"{runId}\0{variant}\0{id}"));
        if (duplicate is not null)
            throw new InvalidOperationException($"Result already exists for run '{runId}', variant '{variant}', case '{duplicate}'. Use a new run id.");
    }

    private static int Usage()
    {
        Console.Error.WriteLine("Usage:");
        Console.Error.WriteLine("  PocketPilot eval run <provider> <cases.json> --variant <baseline|candidate> --run-id <id> --output <results.jsonl> [--timeout-seconds <n>] [--include-assistant-text <true|false>]");
        Console.Error.WriteLine("  PocketPilot eval compare <results.jsonl> [--baseline-run-id <id> --candidate-run-id <id>] [--max-token-increase-percent <n>] [--max-quality-drop <0..1>]");
        return 2;
    }

    private static int Compare(string[] args)
    {
        if (args.Length < 3) return Usage();

        Dictionary<string, string> options;
        try
        {
            options = ParseOptions(args, 3);
        }
        catch (ArgumentException ex)
        {
            Console.Error.WriteLine(ex.Message);
            return Usage();
        }

        bool hasBaselineRunId = options.TryGetValue("baseline-run-id", out string? baselineRunId);
        bool hasCandidateRunId = options.TryGetValue("candidate-run-id", out string? candidateRunId);
        if (hasBaselineRunId != hasCandidateRunId ||
            (hasBaselineRunId && (string.IsNullOrWhiteSpace(baselineRunId) || string.IsNullOrWhiteSpace(candidateRunId))))
        {
            Console.Error.WriteLine("Specify both --baseline-run-id and --candidate-run-id, or neither.");
            return Usage();
        }

        if (!TryOption(options, "max-token-increase-percent", 10, out double maxTokenIncreasePercent) ||
            maxTokenIncreasePercent < 0 ||
            !TryOption(options, "max-quality-drop", 0, out double maxQualityDrop) ||
            maxQualityDrop < 0 || maxQualityDrop > 1)
        {
            Console.Error.WriteLine("Comparison thresholds are invalid.");
            return Usage();
        }

        string resultsPath = Path.GetFullPath(args[2]);
        if (!File.Exists(resultsPath))
        {
            Console.Error.WriteLine($"Results file not found: {resultsPath}");
            return 2;
        }

        List<EvalResult> records = new();
        try
        {
            foreach (string line in File.ReadLines(resultsPath))
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                EvalResult record = JsonSerializer.Deserialize<EvalResult>(line, JsonOptions)
                    ?? throw new InvalidOperationException("A result record is null.");
                if (record.SchemaVersion != 1 || record.Variant is not ("baseline" or "candidate") ||
                    string.IsNullOrWhiteSpace(record.CaseId))
                    throw new InvalidOperationException("A result record has an unsupported schema or missing identifiers.");
                if (record.QualityScore is < 0 or > 1)
                    throw new InvalidOperationException($"Quality score is outside 0..1 for case '{record.CaseId}'.");
                records.Add(record);
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or InvalidOperationException)
        {
            Console.Error.WriteLine($"Could not read eval results: {ex.Message}");
            return 2;
        }

        if (records.Count == 0)
        {
            Console.Error.WriteLine("Results file has no JSONL records.");
            return 2;
        }

        if (hasBaselineRunId && hasCandidateRunId)
        {
            records = records.Where(record =>
                (record.Variant == "baseline" && record.RunId == baselineRunId) ||
                (record.Variant == "candidate" && record.RunId == candidateRunId)).ToList();
            if (!records.Any(record => record.Variant == "baseline") ||
                !records.Any(record => record.Variant == "candidate"))
            {
                Console.Error.WriteLine("The selected run IDs do not contain both baseline and candidate records.");
                return 2;
            }
        }
        else if (records.GroupBy(record => (record.CaseId, record.Variant))
                     .Any(group => group.Count() > 1))
        {
            Console.Error.WriteLine("Results contain multiple runs. Select a pair with --baseline-run-id and --candidate-run-id.");
            return 2;
        }

        bool failed = false;
        bool unscored = false;
        int compared = 0;
        Console.WriteLine("Case | Provider / Model | Prompt tokens | Change | Quality | Cache reads | Cost");
        foreach (string caseId in records.Select(r => r.CaseId).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            EvalResult[] baselineRows = records.Where(r => r.CaseId == caseId && r.Variant == "baseline").ToArray();
            EvalResult[] candidateRows = records.Where(r => r.CaseId == caseId && r.Variant == "candidate").ToArray();
            if (baselineRows.Length != 1 || candidateRows.Length != 1)
            {
                Console.WriteLine($"{caseId} | missing/duplicate baseline or candidate | unscored");
                unscored = true;
                continue;
            }

            EvalResult baseline = baselineRows[0];
            EvalResult candidate = candidateRows[0];
            long? baselinePrompt = PromptTokens(baseline.Usage);
            long? candidatePrompt = PromptTokens(candidate.Usage);
            double? tokenChange = baselinePrompt is > 0 && candidatePrompt is not null
                ? (candidatePrompt.Value - baselinePrompt.Value) * 100d / baselinePrompt.Value
                : null;
            double? qualityChange = baseline.QualityScore is not null && candidate.QualityScore is not null
                ? candidate.QualityScore.Value - baseline.QualityScore.Value
                : null;

            if (tokenChange is null || qualityChange is null) unscored = true;
            if (tokenChange > maxTokenIncreasePercent || qualityChange < -maxQualityDrop) failed = true;
            compared++;

            string promptText = baselinePrompt is null || candidatePrompt is null
                ? "n/a"
                : $"{baselinePrompt:N0} to {candidatePrompt:N0}";
            string tokenText = tokenChange is null ? "n/a" : $"{tokenChange:+0.0;-0.0;0}%";
            string qualityText = qualityChange is null ? "n/a" : $"{qualityChange:+0.000;-0.000;0.000}";
            string cacheText = candidate.Usage is null ? "n/a" : candidate.Usage.CacheReadTokens.ToString("N0");
            string costText = candidate.Usage?.CostUsd?.ToString("0.####") ?? "n/a";
            Console.WriteLine($"{caseId} | {candidate.Provider} / {candidate.Model ?? "unknown"} | {promptText} | {tokenText} | {qualityText} | {cacheText} | {costText}");
        }

        if (compared == 0) return 2;
        if (failed)
        {
            Console.Error.WriteLine("Eval thresholds failed.");
            return 1;
        }
        if (unscored)
        {
            Console.Error.WriteLine("Some eval cases are unscored because quality review or comparable usage is missing.");
            return 2;
        }

        Console.WriteLine("Eval thresholds passed.");
        return 0;
    }

    private static bool TryOption(Dictionary<string, string> options, string name, double defaultValue, out double value)
    {
        value = defaultValue;
        return !options.TryGetValue(name, out string? text) ||
               (double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out value) &&
                double.IsFinite(value));
    }

    private static long? PromptTokens(EvalUsage? usage) => usage is null
        ? null
        : usage.InputTokens + usage.CacheReadTokens + usage.CacheWriteTokens;

    private sealed record EvalCaseFile(IReadOnlyList<EvalCase> Cases);
    private sealed record EvalCase(
        string Id,
        IReadOnlyDictionary<string, string> Workspaces,
        string Prompt,
        string? Model = null,
        string? Effort = null,
        string? FailureClass = null,
        string? SourceEvidence = null,
        string? ExpectedBehavior = null,
        IReadOnlyList<string>? AcceptanceCriteria = null,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? VariantAcceptanceCriteria = null);
    private sealed record EvalUsage(
        long InputTokens,
        long OutputTokens,
        long CacheReadTokens,
        long CacheWriteTokens,
        decimal? CostUsd,
        long? ContextUsedTokens,
        long? ContextWindowTokens);
    private sealed record EvalResult(
        int SchemaVersion,
        string RunId,
        string Variant,
        string? Revision,
        string CaseId,
        string Provider,
        string? Model,
        string? CompletedAt,
        string Outcome,
        double? QualityScore,
        string? QualityNotes,
        EvalUsage? Usage,
        string? FailureClass = null,
        string? ExpectedBehavior = null,
        IReadOnlyList<string>? AcceptanceCriteria = null,
        string? AssistantText = null);
}
