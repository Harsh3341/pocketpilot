using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using PocketPilot.Contracts;
using PocketPilot.Core;

namespace PocketPilot.Providers.Claude;

/// <summary>
/// Channel-independent Claude Code agent provider.
/// </summary>
public sealed class ClaudeProvider(AppConfig config, string settingsPath) : IAgentProvider, IAgentModelCatalog, IAgentUsageLimits
{
    private readonly ConcurrentDictionary<string, Process> _processes = new();
    private readonly object _limitsLock = new();
    private ProviderLimitsDto? _latestLimits;
    private static readonly IReadOnlyList<string> Efforts = ["low", "medium", "high", "xhigh", "max"];
    private static readonly IReadOnlyList<ProviderModelDto> Models =
    [
        new("fable", "Fable", Efforts),
        new("opus", "Opus", Efforts),
        new("sonnet", "Sonnet", Efforts),
        new("haiku", "Haiku", Efforts),
    ];
    /// <summary>
    /// Gets, sets, or exposes the Name member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public string Name => "claude";
    /// <summary>
    /// Gets, sets, or exposes the ct member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public Task<IReadOnlyList<ProviderModelDto>> ListModelsAsync(CancellationToken ct = default)
        => Task.FromResult(Models);
    /// <summary>
    /// Performs the GetUsageLimitsAsync operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    public Task<ProviderLimitsDto?> GetUsageLimitsAsync(CancellationToken ct = default)
    {
        lock (_limitsLock) return Task.FromResult<ProviderLimitsDto?>(_latestLimits ??
            new ProviderLimitsDto(Name, [], DateTimeOffset.UtcNow,
                "Claude quota data appears after Claude Code reports a rate-limit event during a turn."));
    }
    /// <summary>
    /// Performs the RunTurnAsync operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    public async Task RunTurnAsync(ProviderTurnContext context, ITurnEventSink sink, CancellationToken ct)
    {
        ProcessStartInfo psi = new ProcessStartInfo
        {
            FileName = config.ClaudeBin,
            WorkingDirectory = context.Session.Cwd,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = context.Attachment is not null,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };

        if (context.Attachment is not null)
            psi.StandardInputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

        if (context.Attachment is null)
        {
            psi.ArgumentList.Add("-p");
            psi.ArgumentList.Add(context.Prompt);
        }
        else
        {
            psi.ArgumentList.Add("-p");
            psi.ArgumentList.Add("--input-format");
            psi.ArgumentList.Add("stream-json");
        }

        psi.ArgumentList.Add("--output-format");
        psi.ArgumentList.Add("stream-json");
        psi.ArgumentList.Add("--verbose");
        psi.ArgumentList.Add("--permission-mode");
        psi.ArgumentList.Add(context.Session.TaskMode == AgentTaskMode.Plan ? "plan" : "default");
        psi.ArgumentList.Add("--settings");
        psi.ArgumentList.Add(settingsPath);
        if (context.ModelOptions?.Model is { } model)
        {
            psi.ArgumentList.Add("--model");
            psi.ArgumentList.Add(model);
        }
        if (context.ModelOptions?.Effort is { } effort)
        {
            psi.ArgumentList.Add("--effort");
            psi.ArgumentList.Add(effort);
        }
        if (!string.IsNullOrWhiteSpace(context.Session.EngineSessionId))
        {
            psi.ArgumentList.Add("--resume");
            psi.ArgumentList.Add(context.Session.EngineSessionId);
        }
        psi.Environment["APPROVAL_PORT"] = config.ApprovalPort.ToString();

        using Process process = new Process { StartInfo = psi, EnableRaisingEvents = true };
        _processes[context.Session.Id] = process;

        StringBuilder stderr = new();
        bool sawText = false;
        bool sawResult = false;
        bool finalUsagePublished = false;
        ClaudeUsageAccumulator usageAcc = new();
        Dictionary<string, string> toolNames = new();

        try
        {
            if (!process.Start())
                throw new InvalidOperationException("Could not start the Claude CLI.");

            if (context.Attachment is not null)
            {
                string base64 = Convert.ToBase64String(await File.ReadAllBytesAsync(context.Attachment.Path, ct));
                string line = JsonSerializer.Serialize(new
                {
                    type = "user",
                    message = new
                    {
                        role = "user",
                        content = new object[]
                        {
                            new { type = "text", text = context.Prompt },
                            new
                            {
                                type = "image",
                                source = new { type = "base64", media_type = context.Attachment.MediaType, data = base64 },
                            },
                        },
                    },
                    parent_tool_use_id = (string?)null,
                });
                await process.StandardInput.WriteLineAsync(line);
                await process.StandardInput.FlushAsync();
                process.StandardInput.Close();
            }

            using CancellationTokenRegistration registration = ct.Register(() => KillProcess(process));

            Task stderrTask = Task.Run(async () =>
            {
                try
                {
                    while (await process.StandardError.ReadLineAsync() is { } line)
                    {
                        lock (stderr)
                        {
                            if (stderr.Length < 8000) stderr.AppendLine(line);
                        }
                        Log.Debug($"claude stderr: {line}");
                    }
                }
                catch { /* process ended */ }
            });

            while (await process.StandardOutput.ReadLineAsync() is { } line)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                try
                {
                    using JsonDocument doc = JsonDocument.Parse(line);
                    JsonElement root = doc.RootElement;
                    string? type = root.TryGetProperty("type", out JsonElement t) ? t.GetString() : null;

                    if (type == "system" && root.TryGetProperty("session_id", out JsonElement sid) &&
                        sid.GetString() is { Length: > 0 } id)
                    {
                        context.OnEngineSessionId(id);
                    }
                    else if (type == "assistant")
                    {
                        ProcessAssistant(root, context, sink, toolNames, ref sawText);
                        if (usageAcc.ObserveAssistant(root) is { } liveUsage)
                        {
                            sink.Publish(new TurnUsageEvent(context.Session.Id, context.TurnId, liveUsage, DateTimeOffset.UtcNow));
                        }
                    }
                    else if (type == "user")
                    {
                        ProcessToolResults(root, context, sink, toolNames);
                    }
                    else if (type == "result")
                    {
                        sawResult = true;
                        if (usageAcc.ObserveResult(root) is { } finalUsage)
                        {
                            sink.Publish(new TurnUsageEvent(context.Session.Id, context.TurnId, finalUsage, DateTimeOffset.UtcNow));
                            finalUsagePublished = true;
                        }
                        if (root.TryGetProperty("session_id", out JsonElement rid) &&
                            rid.GetString() is { Length: > 0 } ridValue)
                        {
                            context.OnEngineSessionId(ridValue);
                        }

                        bool isError = root.TryGetProperty("is_error", out JsonElement ie) && ie.ValueKind == JsonValueKind.True;
                        string? resultText = root.TryGetProperty("result", out JsonElement r) && r.ValueKind == JsonValueKind.String
                            ? r.GetString()
                            : null;

                        if (isError)
                        {
                            sink.Publish(new TextDeltaEvent(
                                context.Session.Id,
                                context.TurnId,
                                $"\n\nError: {resultText ?? "Claude reported an error."}",
                                DateTimeOffset.UtcNow));
                        }
                        else if (!sawText && !string.IsNullOrWhiteSpace(resultText))
                        {
                            sink.Publish(new TextDeltaEvent(context.Session.Id, context.TurnId, resultText, DateTimeOffset.UtcNow));
                            sawText = true;
                        }
                    }
                    else if (type == "rate_limit_event")
                    {
                        ObserveRateLimits(root);
                    }
                }
                catch (JsonException)
                {
                    Log.Debug($"claude non-json output: {line}");
                }
            }

            await process.WaitForExitAsync(CancellationToken.None);
            await stderrTask;

            if (ct.IsCancellationRequested || context.IsStopRequested())
            {
                if (!finalUsagePublished && usageAcc.Latest is { } latestUsage)
                {
                    sink.Publish(new TurnUsageEvent(context.Session.Id, context.TurnId, latestUsage, DateTimeOffset.UtcNow));
                    finalUsagePublished = true;
                }
                sink.Publish(new TextDeltaEvent(
                    context.Session.Id,
                    context.TurnId,
                    sawText ? "\n\n(stopped)" : "Stopped.",
                    DateTimeOffset.UtcNow));
            }
            else if (!sawResult && process.ExitCode != 0)
            {
                if (!finalUsagePublished && usageAcc.Latest is { } latestUsage)
                    sink.Publish(new TurnUsageEvent(context.Session.Id, context.TurnId, latestUsage, DateTimeOffset.UtcNow));
                string err;
                lock (stderr) err = stderr.ToString().Trim();
                throw new InvalidOperationException(
                    $"Claude exited with code {process.ExitCode}." +
                    (err.Length > 0 ? $" {Tail(err, 1200)}" : ""));
            }
            else if (!sawText && !sawResult)
            {
                sink.Publish(new TextDeltaEvent(context.Session.Id, context.TurnId, "(no response)", DateTimeOffset.UtcNow));
            }
        }
        finally
        {
            _processes.TryRemove(context.Session.Id, out _);
        }
    }

    private void ObserveRateLimits(JsonElement root)
    {
        if (!root.TryGetProperty("rate_limit_info", out JsonElement info) || info.ValueKind != JsonValueKind.Object) return;
        List<ProviderLimitWindowDto> windows = [];
        if (info.TryGetProperty("unifiedWindows", out JsonElement unified) && unified.ValueKind == JsonValueKind.Object)
        {
            foreach (JsonProperty property in unified.EnumerateObject())
                AddLimitWindow(windows, property.Name, property.Value);
        }
        if (windows.Count == 0)
            AddLimitWindow(windows, StringValue(info, "rateLimitType") ?? "provider", info);
        if (windows.Count == 0) return;
        ProviderLimitsDto snapshot = new(Name, windows, DateTimeOffset.UtcNow);
        lock (_limitsLock) _latestLimits = snapshot;
    }

    private static void AddLimitWindow(List<ProviderLimitWindowDto> windows, string name, JsonElement window)
    {
        if (window.ValueKind != JsonValueKind.Object || !window.TryGetProperty("utilization", out JsonElement utilization) ||
            !utilization.TryGetDouble(out double used)) return;
        // Claude's stream rate_limit_event reports utilization as a fraction; tolerate percent-shaped values too.
        double percent = used <= 1 ? used * 100 : used;
        DateTimeOffset? reset = null;
        if (window.TryGetProperty("resetsAt", out JsonElement resetEl) && resetEl.TryGetInt64(out long timestamp))
        {
            long seconds = timestamp > 10_000_000_000 ? timestamp / 1000 : timestamp;
            if (seconds is >= 0 and <= 253402300799) reset = DateTimeOffset.FromUnixTimeSeconds(seconds);
        }
        windows.Add(new ProviderLimitWindowDto(name.Replace('_', ' '), Math.Clamp(percent, 0, 100), reset));
    }

    private static string? StringValue(JsonElement obj, string property)
        => obj.TryGetProperty(property, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    /// <summary>
    /// Performs the InterruptAsync operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    public Task InterruptAsync(SessionDto session, string? providerTurnId, CancellationToken ct = default)
    {
        if (_processes.TryGetValue(session.Id, out Process? process))
            KillProcess(process);
        return Task.CompletedTask;
    }
    /// <summary>
    /// Gets, sets, or exposes the ct member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public Task<IReadOnlyList<SavedSessionInfoDto>> ListSavedSessionsAsync(int limit = 10, CancellationToken ct = default)
        => Task.FromResult(ClaudeHistory.List(config, limit));
    /// <summary>
    /// Performs the FindSavedSessionAsync operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    public Task<SavedSessionInfoDto?> FindSavedSessionAsync(string engineSessionId, CancellationToken ct = default)
        => Task.FromResult(ClaudeHistory.Find(engineSessionId, config));
    /// <summary>
    /// Performs the DisposeAsync operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    public ValueTask DisposeAsync()
    {
        foreach (Process p in _processes.Values)
            KillProcess(p);
        _processes.Clear();
        return ValueTask.CompletedTask;
    }

    private static void ProcessAssistant(
        JsonElement root,
        ProviderTurnContext context,
        ITurnEventSink sink,
        Dictionary<string, string> toolNames,
        ref bool sawText)
    {
        if (!TryContent(root, out JsonElement content)) return;
        List<string> parts = new();
        foreach (JsonElement block in content.EnumerateArray())
        {
            if (block.ValueKind != JsonValueKind.Object) continue;
            string? type = Str(block, "type");
            if (type == "text")
            {
                string? text = Str(block, "text");
                if (!string.IsNullOrEmpty(text)) parts.Add(text);
            }
            else if (type == "tool_use")
            {
                string name = Str(block, "name") ?? "tool";
                string id = Str(block, "id") ?? Guid.NewGuid().ToString("N");
                toolNames[id] = name;
                JsonElement input = block.TryGetProperty("input", out JsonElement i) ? i : default;
                string? command = Str(input, "command");
                string summary = FormatToolStart(name, input);
                sink.Publish(new ToolStartedEvent(
                    context.Session.Id, context.TurnId, id, name, summary, command, DateTimeOffset.UtcNow));

                string? filePath = Str(input, "file_path") ?? Str(input, "path") ?? Str(input, "notebook_path");
                if (filePath is not null &&
                    (name.Contains("Edit", StringComparison.OrdinalIgnoreCase) ||
                     name.Contains("Write", StringComparison.OrdinalIgnoreCase)))
                {
                    sink.Publish(new FileChangedEvent(
                        context.Session.Id, context.TurnId, new[] { filePath }, "pending", DateTimeOffset.UtcNow));
                }
            }
        }

        string combined = string.Join("", parts);
        if (string.IsNullOrWhiteSpace(combined)) return;
        string chunk = sawText ? "\n\n" + combined : combined;
        sink.Publish(new TextDeltaEvent(context.Session.Id, context.TurnId, chunk, DateTimeOffset.UtcNow));
        sawText = true;
    }

    private static void ProcessToolResults(
        JsonElement root,
        ProviderTurnContext context,
        ITurnEventSink sink,
        Dictionary<string, string> toolNames)
    {
        if (!TryContent(root, out JsonElement content)) return;
        foreach (JsonElement block in content.EnumerateArray())
        {
            if (block.ValueKind != JsonValueKind.Object || Str(block, "type") != "tool_result") continue;
            string id = Str(block, "tool_use_id") ?? "";
            string? name = id.Length > 0 && toolNames.TryGetValue(id, out string? n) ? n : null;
            bool isError = block.TryGetProperty("is_error", out JsonElement ie) && ie.ValueKind == JsonValueKind.True;
            string text = ExtractResultText(root, block);
            string summary = FormatToolResult(name, isError, text);
            string? outputTail = !string.IsNullOrWhiteSpace(text) ? OneLine(Tail(text.Trim(), 240), 240) : null;
            sink.Publish(new ToolCompletedEvent(
                context.Session.Id, context.TurnId, id, isError, summary, outputTail, null, null, DateTimeOffset.UtcNow));
        }
    }

    private static void KillProcess(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch (Exception ex)
        {
            Log.Debug($"kill claude: {ex.Message}");
        }
    }

    private static string ExtractResultText(JsonElement root, JsonElement block)
    {
        if (root.TryGetProperty("tool_use_result", out JsonElement tur) && tur.ValueKind == JsonValueKind.Object)
        {
            string? stdout = Str(tur, "stdout");
            string? stderr = Str(tur, "stderr");
            string combined = string.Join("\n", new[] { stdout, stderr }.Where(s => !string.IsNullOrWhiteSpace(s)));
            if (combined.Length > 0) return combined;
        }

        if (!block.TryGetProperty("content", out JsonElement content)) return "";
        if (content.ValueKind == JsonValueKind.String) return content.GetString() ?? "";
        if (content.ValueKind != JsonValueKind.Array) return "";

        List<string> parts = new();
        foreach (JsonElement item in content.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String) parts.Add(item.GetString() ?? "");
            else if (item.ValueKind == JsonValueKind.Object && Str(item, "type") == "text")
                parts.Add(Str(item, "text") ?? "");
        }
        return string.Join("\n", parts);
    }

    private static string FormatToolStart(string name, JsonElement input)
    {
        string? command = Str(input, "command");
        if (!string.IsNullOrWhiteSpace(command))
            return "$ " + OneLine(command, 300);

        string? path = Str(input, "file_path") ?? Str(input, "path") ?? Str(input, "notebook_path");
        if (name.Contains("Read", StringComparison.OrdinalIgnoreCase) && path is not null)
            return $"📄 Read {Short(path, 90)}";
        if ((name.Contains("Edit", StringComparison.OrdinalIgnoreCase) ||
             name.Contains("Write", StringComparison.OrdinalIgnoreCase)) && path is not null)
            return $"✎ {name} {Short(path, 90)}";

        string? query = Str(input, "pattern") ?? Str(input, "query") ?? Str(input, "url");
        if (query is not null)
            return $"🔎 {name} {Short(OneLine(query, 160), 160)}";

        string? description = Str(input, "description");
        if (description is not null)
            return $"🤖 {Short(OneLine(description, 140), 140)}";

        return $"🔧 {name}";
    }

    private static string FormatToolResult(string? name, bool isError, string text)
    {
        if (isError)
        {
            string detail = OneLine(text, 240);
            return detail.Length > 0 ? $"  ✗ {detail}" : "  ✗ failed";
        }

        bool isShell = name is not null &&
            (name.Contains("Bash", StringComparison.OrdinalIgnoreCase) ||
             name.Contains("shell", StringComparison.OrdinalIgnoreCase));
        if (isShell && !string.IsNullOrWhiteSpace(text))
            return "  ↳ " + OneLine(Tail(text.Trim(), 240), 240);

        return "  ✓ done";
    }

    private static bool TryContent(JsonElement root, out JsonElement content)
    {
        content = default;
        return root.TryGetProperty("message", out JsonElement message) &&
               message.TryGetProperty("content", out content) &&
               content.ValueKind == JsonValueKind.Array;
    }

    private static string? Str(JsonElement obj, string name)
        => obj.ValueKind == JsonValueKind.Object &&
           obj.TryGetProperty(name, out JsonElement value) &&
           value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static string OneLine(string text, int max)
    {
        string value = text.Replace("\r", "").Replace("\n", " ⏎ ").Trim();
        while (value.Contains("  ", StringComparison.Ordinal))
            value = value.Replace("  ", " ", StringComparison.Ordinal);
        return Short(value, max);
    }

    private static string Short(string text, int max)
        => text.Length <= max ? text : text[..max] + "...";

    private static string Tail(string text, int max)
    {
        if (text.Length <= max) return text;
        int start = text.Length - max;
        if (char.IsLowSurrogate(text[start])) start++;
        return text[start..];
    }
}
