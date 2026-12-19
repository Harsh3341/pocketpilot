using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using PocketPilot.Approvals;
using PocketPilot.Telegram;

namespace PocketPilot.Claude;

/// <summary>Writes the temporary Claude settings with the approval hook.</summary>
public static class ClaudeSettings
{
    /// <summary>Creates the Claude settings file for this install.</summary>
    public static string Write(AppConfig config, string dataDir)
    {
        dataDir = Path.GetFullPath(dataDir);
        Directory.CreateDirectory(dataDir);
        string path = Path.Combine(dataDir, "claude-settings.json");
        string hookCommand = BuildHookCommand();
        int timeout = config.ApprovalTimeoutSec + 60;

        object settings = new
        {
            hooks = new
            {
                PermissionRequest = new[]
                {
                    new
                    {
                        hooks = new[]
                        {
                            new
                            {
                                type = "command",
                                command = hookCommand,
                                timeout,
                            },
                        },
                    },
                },
            },
        };

        File.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(settings, new System.Text.Json.JsonSerializerOptions
        {
            WriteIndented = true,
        }));
        return path;
    }

    /// <summary>Builds the command Claude runs for permission hooks.</summary>
    private static string BuildHookCommand() => BuildSelfCommand("hook");

    /// <summary>Builds a command line that invokes this PocketPilot executable.</summary>
    public static string BuildSelfCommand(params string[] arguments)
    {
        string exe = Environment.ProcessPath ?? "PocketPilot";
        string name = Path.GetFileNameWithoutExtension(exe);
        string prefix = string.Equals(name, "dotnet", StringComparison.OrdinalIgnoreCase)
            ? $"\"{exe}\" \"{Assembly.GetExecutingAssembly().Location}\""
            : $"\"{exe}\"";
        return arguments.Length == 0 ? prefix : prefix + " " + string.Join(' ', arguments);
    }
}

/// <summary>Runs Claude Code turns and forwards activity and approvals.</summary>
public sealed class ClaudeEngine(AppConfig config, string settingsPath)
{
    /// <summary>Runs one prompt through the Claude CLI and streams the result.</summary>
    public async Task SendAsync(
        SessionRuntime session, string prompt, TelegramStreamer streamer, ActivityFeed activity,
        ImageAttachment? image = null, CancellationToken ct = default)
    {
        ProcessStartInfo psi = new ProcessStartInfo
        {
            FileName = config.ClaudeBin,
            WorkingDirectory = session.Record.Cwd,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = image is not null,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        if (image is null)
        {
            psi.ArgumentList.Add("-p");
            psi.ArgumentList.Add(prompt);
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
        psi.ArgumentList.Add("default");
        psi.ArgumentList.Add("--settings");
        psi.ArgumentList.Add(settingsPath);
        if (!string.IsNullOrWhiteSpace(session.Record.EngineSessionId))
        {
            psi.ArgumentList.Add("--resume");
            psi.ArgumentList.Add(session.Record.EngineSessionId);
        }
        psi.Environment["APPROVAL_PORT"] = config.ApprovalPort.ToString();

        using Process process = new Process { StartInfo = psi, EnableRaisingEvents = true };
        session.ClaudeProcess = process;

        System.Text.StringBuilder stderr = new System.Text.StringBuilder();
        bool sawText = false;
        bool sawResult = false;
        Dictionary<string, string> toolNames = new Dictionary<string, string>();

        try
        {
            if (!process.Start())
                throw new InvalidOperationException("Could not start the Claude CLI.");

            if (image is not null)
            {
                string base64 = Convert.ToBase64String(await File.ReadAllBytesAsync(image.Path, ct));
                string line = JsonSerializer.Serialize(new
                {
                    type = "user",
                    message = new
                    {
                        role = "user",
                        content = new object[]
                        {
                            new { type = "text", text = prompt },
                            new
                            {
                                type = "image",
                                source = new { type = "base64", media_type = image.MediaType, data = base64 },
                            },
                        },
                    },
                    parent_tool_use_id = (string?)null,
                });
                await process.StandardInput.WriteLineAsync(line);
                await process.StandardInput.FlushAsync();
                process.StandardInput.Close();
            }

            using CancellationTokenRegistration registration = ct.Register(() =>
            {
                try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
                catch (Exception ex) { Log.Debug($"kill claude: {ex.Message}"); }
            });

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
                catch (Exception) { /* process ended */ }
            });

            while (await process.StandardOutput.ReadLineAsync() is { } line)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                try
                {
                    using System.Text.Json.JsonDocument doc = System.Text.Json.JsonDocument.Parse(line);
                    JsonElement root = doc.RootElement;
                    string? type = root.TryGetProperty("type", out JsonElement t) ? t.GetString() : null;

                    if (type == "system" && root.TryGetProperty("session_id", out JsonElement sid) &&
                        sid.GetString() is { Length: > 0 } id)
                    {
                        session.SetEngineSessionId(id);
                    }
                    else if (type == "assistant")
                    {
                        ProcessAssistant(root, streamer, activity, toolNames, ref sawText);
                    }
                    else if (type == "user")
                    {
                        ProcessToolResults(root, activity, toolNames);
                    }
                    else if (type == "result")
                    {
                        sawResult = true;
                        if (root.TryGetProperty("session_id", out JsonElement rid) &&
                            rid.GetString() is { Length: > 0 } ridValue)
                        {
                            session.SetEngineSessionId(ridValue);
                        }

                        bool isError = root.TryGetProperty("is_error", out JsonElement ie) && ie.ValueKind == System.Text.Json.JsonValueKind.True;
                        string? resultText = root.TryGetProperty("result", out JsonElement r) && r.ValueKind == System.Text.Json.JsonValueKind.String
                            ? r.GetString()
                            : null;

                        if (isError)
                        {
                            streamer.Append($"\n\nError: {resultText ?? "Claude reported an error."}");
                        }
                        else if (!sawText && !string.IsNullOrWhiteSpace(resultText))
                        {
                            streamer.Append(resultText);
                            sawText = true;
                        }
                    }
                }
                catch (System.Text.Json.JsonException)
                {
                    Log.Debug($"claude non-json output: {line}");
                }
            }

            await process.WaitForExitAsync(CancellationToken.None);
            await stderrTask;

            if (ct.IsCancellationRequested || session.StopRequested)
            {
                streamer.Append(sawText ? "\n\n(stopped)" : "Stopped.");
            }
            else if (!sawResult && process.ExitCode != 0)
            {
                string err;
                lock (stderr) err = stderr.ToString().Trim();
                streamer.Append($"\n\nClaude exited with code {process.ExitCode}." +
                    (err.Length > 0 ? $" {Tail(err, 1200)}" : ""));
            }
            else if (!sawText && !sawResult)
            {
                streamer.Append("(no response)");
            }
        }
        catch (Exception ex)
        {
            streamer.Append($"Could not run Claude: {ex.Message}");
            Log.Error($"Claude run failed: {ex}");
        }
        finally
        {
            session.ClaudeProcess = null;
            session.Busy = false;
            session.StopRequested = false;
            await activity.FinishAsync();
            await streamer.FinishAsync();
        }
    }

    /// <summary>Shows tool use and streams assistant text.</summary>
    private static void ProcessAssistant(
        JsonElement root, TelegramStreamer streamer, ActivityFeed activity,
        Dictionary<string, string> toolNames, ref bool sawText)
    {
        if (!TryContent(root, out JsonElement content)) return;
        List<string> parts = new List<string>();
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
                string? id = Str(block, "id");
                if (id is not null) toolNames[id] = name;
                JsonElement input = block.TryGetProperty("input", out JsonElement i) ? i : default;
                activity.Add(FormatToolStart(name, input));
            }
        }

        string combined = string.Join("", parts);
        if (string.IsNullOrWhiteSpace(combined)) return;
        if (sawText) streamer.Append("\n\n");
        streamer.Append(combined);
        sawText = true;
    }

    /// <summary>Shows tool results in the activity feed.</summary>
    private static void ProcessToolResults(
        JsonElement root, ActivityFeed activity, Dictionary<string, string> toolNames)
    {
        if (!TryContent(root, out JsonElement content)) return;
        foreach (JsonElement block in content.EnumerateArray())
        {
            if (block.ValueKind != JsonValueKind.Object || Str(block, "type") != "tool_result") continue;
            string? id = Str(block, "tool_use_id");
            string? name = id is not null && toolNames.TryGetValue(id, out string? n) ? n : null;
            bool isError = block.TryGetProperty("is_error", out JsonElement ie) && ie.ValueKind == JsonValueKind.True;
            string text = ExtractResultText(root, block);
            activity.Add(FormatToolResult(name, isError, text));
        }
    }

    /// <summary>Extracts text output from a tool result.</summary>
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

        List<string> parts = new List<string>();
        foreach (JsonElement item in content.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String) parts.Add(item.GetString() ?? "");
            else if (item.ValueKind == JsonValueKind.Object && Str(item, "type") == "text")
                parts.Add(Str(item, "text") ?? "");
        }
        return string.Join("\n", parts);
    }

    /// <summary>Formats one tool call for the activity feed.</summary>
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

    /// <summary>Formats one tool result for the activity feed.</summary>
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

    /// <summary>Gets the message content array from a stream event.</summary>
    private static bool TryContent(JsonElement root, out JsonElement content)
    {
        content = default;
        return root.TryGetProperty("message", out JsonElement message) &&
               message.TryGetProperty("content", out content) &&
               content.ValueKind == JsonValueKind.Array;
    }

    /// <summary>Reads a string field from JSON.</summary>
    private static string? Str(JsonElement obj, string name)
        => obj.ValueKind == JsonValueKind.Object &&
           obj.TryGetProperty(name, out JsonElement value) &&
           value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    /// <summary>Collapses text into one short line.</summary>
    private static string OneLine(string text, int max)
    {
        string value = text.Replace("\r", "").Replace("\n", " ⏎ ").Trim();
        while (value.Contains("  ", StringComparison.Ordinal))
            value = value.Replace("  ", " ", StringComparison.Ordinal);
        return Short(value, max);
    }

    /// <summary>Truncates text to a maximum length.</summary>
    private static string Short(string text, int max)
        => text.Length <= max ? text : text[..max] + "...";

    /// <summary>Returns the end of text without splitting a surrogate pair.</summary>
    private static string Tail(string text, int max)
    {
        if (text.Length <= max) return text;
        int start = text.Length - max;
        if (char.IsLowSurrogate(text[start])) start++;
        return text[start..];
    }
}
