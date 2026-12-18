using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace PocketPilot.Handoff;

/// <summary>Data sent by the PC shim when a Claude session moves to Telegram.</summary>
public sealed record HandoffRequest(string SessionId, string Cwd, int Pid);

/// <summary>Outcome of a handoff request.</summary>
public sealed record HandoffResult(bool Ok, string Message);

/// <summary>CLI shim run by the /to-telegram slash command inside Claude Code.</summary>
public static class HandoffCommand
{
    /// <summary>Notifies the local bot and closes the PC Claude process.</summary>
    public static async Task<int> RunAsync(string[] args)
    {
        int port = ParsePort(args);
        string sessionId = ResolveSessionId();
        int pid = ResolveClaudePid();
        string cwd = Environment.CurrentDirectory;

        if (sessionId.Length == 0)
        {
            Console.WriteLine("Could not determine the Claude session id.");
            return 1;
        }
        if (pid <= 0)
        {
            Console.WriteLine("Could not determine the running Claude process.");
            return 1;
        }

        JsonObject payload = new JsonObject
        {
            ["sessionId"] = sessionId,
            ["cwd"] = cwd,
            ["pid"] = pid,
        };

        try
        {
            using HttpClient http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
            using StringContent content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json");
            using HttpResponseMessage response = await http.PostAsync($"http://127.0.0.1:{port}/handoff", content);
            string raw = await response.Content.ReadAsStringAsync();
            string message = ParseMessage(raw);

            if (!response.IsSuccessStatusCode)
            {
                Console.WriteLine(message.Length > 0 ? message : $"PocketPilot rejected the handoff ({(int)response.StatusCode}).");
                return 1;
            }

            // Print first so the output is visible even if closing Claude breaks the pipe.
            // The bot closes the PC Claude process before replying, so nothing else is needed here.
            try { Console.WriteLine(message.Length > 0 ? message : "Handed off to Telegram."); }
            catch (Exception ex) { Log.Debug($"handoff print failed: {ex.Message}"); }
            return 0;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"PocketPilot is not reachable on 127.0.0.1:{port}: {ex.Message}");
            return 1;
        }
    }

    /// <summary>Reads --port or APPROVAL_PORT.</summary>
    private static int ParsePort(string[] args)
    {
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i] == "--port" && int.TryParse(args[i + 1], out int p) && p is > 0 and <= 65535)
                return p;
        }
        return int.TryParse(Environment.GetEnvironmentVariable("APPROVAL_PORT"), out int envPort) && envPort is > 0 and <= 65535
            ? envPort
            : 8787;
    }

    /// <summary>Reads the session id from the Claude environment or the newest transcript.</summary>
    private static string ResolveSessionId()
    {
        string? env = Environment.GetEnvironmentVariable("CLAUDE_CODE_SESSION_ID");
        if (!string.IsNullOrWhiteSpace(env)) return env.Trim();

        try
        {
            string projectDir = Path.Combine(ClaudeProjectsRoot(), EncodeProjectPath(Environment.CurrentDirectory));
            if (!Directory.Exists(projectDir)) return "";
            FileInfo? newest = new DirectoryInfo(projectDir)
                .GetFiles("*.jsonl")
                .Where(f => f.LastWriteTimeUtc > DateTime.UtcNow.AddMinutes(-15))
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .FirstOrDefault();
            return newest is null ? "" : Path.GetFileNameWithoutExtension(newest.Name);
        }
        catch (Exception ex)
        {
            Log.Debug($"handoff session lookup failed: {ex.Message}");
            return "";
        }
    }

    /// <summary>Reads CLAUDE_PID or picks the most recently started Claude process.</summary>
    private static int ResolveClaudePid()
    {
        if (int.TryParse(Environment.GetEnvironmentVariable("CLAUDE_PID"), out int envPid) && envPid > 0)
            return envPid;

        try
        {
            int self = Environment.ProcessId;
            System.Diagnostics.Process? newest = System.Diagnostics.Process.GetProcessesByName("claude")
                .Where(p => p.Id != self)
                .OrderByDescending(p => SafeStartTime(p))
                .FirstOrDefault();
            return newest?.Id ?? 0;
        }
        catch (Exception ex)
        {
            Log.Debug($"handoff pid lookup failed: {ex.Message}");
            return 0;
        }
    }

    /// <summary>Returns a process start time or DateTime.MinValue.</summary>
    private static DateTime SafeStartTime(System.Diagnostics.Process process)
    {
        try { return process.StartTime; }
        catch { return DateTime.MinValue; }
    }

    /// <summary>Extracts the message field from a response body.</summary>
    private static string ParseMessage(string raw)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(raw);
            if (doc.RootElement.TryGetProperty("message", out JsonElement m) && m.ValueKind == JsonValueKind.String)
                return m.GetString() ?? "";
        }
        catch (JsonException) { /* not json */ }
        return raw.Trim();
    }

    /// <summary>Returns the Claude projects directory.</summary>
    private static string ClaudeProjectsRoot()
    {
        string? configDir = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR");
        if (string.IsNullOrWhiteSpace(configDir))
            configDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude");
        return Path.Combine(configDir, "projects");
    }

    /// <summary>Encodes a working directory the way Claude Code names its project folders.</summary>
    private static string EncodeProjectPath(string cwd)
        => new string(cwd.Select(c => char.IsLetterOrDigit(c) ? c : '-').ToArray());
}
