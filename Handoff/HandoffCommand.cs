using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace PocketPilot.Handoff;

/// <summary>Data sent by the PC shim when a PC session moves to Telegram.</summary>
public sealed record HandoffRequest(string SessionId, string Cwd, int Pid, string? Engine = null);

/// <summary>Outcome of a handoff request.</summary>
public sealed record HandoffResult(bool Ok, string Message);

/// <summary>CLI shim run from a PC session to hand it over to Telegram.</summary>
public static class HandoffCommand
{
    /// <summary>Notifies the local bot and closes the PC agent process.</summary>
    public static async Task<int> RunAsync(string[] args)
    {
        int port = ParsePort(args);
        bool codex = IsCodex(args);
        string cwd = ResolveCwd(args);
        string sessionId = codex ? ResolveCodexSessionId(args, cwd) : ResolveSessionId();
        int pid = codex ? ResolveCodexPid(args) : ResolveClaudePid();

        if (sessionId.Length == 0)
        {
            Console.WriteLine(codex
                ? "Could not determine the Codex thread id. Pass --session <thread-id>."
                : "Could not determine the Claude session id.");
            return 1;
        }
        if (pid <= 0)
        {
            Console.WriteLine(codex
                ? "Could not determine the running Codex process. Pass --pid <pid>."
                : "Could not determine the running Claude process.");
            return 1;
        }

        JsonObject payload = new JsonObject
        {
            ["sessionId"] = sessionId,
            ["cwd"] = cwd,
            ["pid"] = pid,
        };
        if (codex) payload["engine"] = "codex";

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

            // Print first so the output is visible even if closing the agent breaks the pipe.
            // The bot closes the PC agent process before replying, so nothing else is needed here.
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

    /// <summary>Checks for --engine codex or --codex.</summary>
    private static bool IsCodex(string[] args)
    {
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--codex") return true;
            if (args[i] == "--engine" && i + 1 < args.Length &&
                string.Equals(args[i + 1], "codex", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    /// <summary>Reads --cwd, else the current directory.</summary>
    private static string ResolveCwd(string[] args)
    {
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i] == "--cwd" && !string.IsNullOrWhiteSpace(args[i + 1]))
                return Path.GetFullPath(args[i + 1]);
        }
        return Environment.CurrentDirectory;
    }

    /// <summary>Reads --session, or CODEX_THREAD_ID / CODEX_SESSION_ID for Codex.</summary>
    private static string ResolveCodexSessionId(string[] args, string cwd)
    {
        string? arg = ArgValue(args, "--session");
        if (!string.IsNullOrWhiteSpace(arg)) return arg.Trim();

        string? env = Environment.GetEnvironmentVariable("CODEX_THREAD_ID")
            ?? Environment.GetEnvironmentVariable("CODEX_SESSION_ID");
        if (!string.IsNullOrWhiteSpace(env)) return env.Trim();

        return ResolveNewestCodexSession(cwd);
    }

    /// <summary>Finds the newest Codex rollout file for the project folder.</summary>
    private static string ResolveNewestCodexSession(string cwd)
    {
        try
        {
            string root = CodexHome();
            string sessions = Path.Combine(root, "sessions");
            if (!Directory.Exists(sessions)) return "";

            FileInfo? newest = Directory.EnumerateFiles(sessions, "rollout-*.jsonl", SearchOption.AllDirectories)
                .Select(f => new FileInfo(f))
                .Where(f => f.LastWriteTimeUtc > DateTime.UtcNow.AddMinutes(-30))
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .FirstOrDefault(f => RolloutMatchesCwd(f.FullName, cwd));
            if (newest is null) return "";

            // rollout-2026-12-17T19-14-03-<uuid>.jsonl
            string name = Path.GetFileNameWithoutExtension(newest.Name);
            string[] parts = name.Split('-');
            if (parts.Length < 8) return "";
            return string.Join('-', parts[^5..]);
        }
        catch (Exception ex)
        {
            Log.Debug($"codex handoff session lookup failed: {ex.Message}");
            return "";
        }
    }

    /// <summary>Checks whether a rollout file belongs to the given project directory.</summary>
    private static bool RolloutMatchesCwd(string path, string cwd)
    {
        try
        {
            using FileStream stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using StreamReader reader = new StreamReader(stream, Encoding.UTF8);
            string? first = reader.ReadLine();
            if (first is null || first.Length > 200_000) return false;
            using JsonDocument doc = JsonDocument.Parse(first);
            string? fileCwd = doc.RootElement.TryGetProperty("payload", out JsonElement payload) &&
                              payload.TryGetProperty("cwd", out JsonElement c)
                ? c.GetString()
                : null;
            if (string.IsNullOrWhiteSpace(fileCwd)) return false;
            return string.Equals(Path.GetFullPath(fileCwd).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                Path.GetFullPath(cwd).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>Reads --pid, then the ancestor codex process, then the newest codex process.</summary>
    private static int ResolveCodexPid(string[] args)
    {
        if (int.TryParse(ArgValue(args, "--pid"), out int argPid) && argPid > 0) return argPid;
        if (int.TryParse(Environment.GetEnvironmentVariable("CODEX_PID"), out int envPid) && envPid > 0)
            return envPid;

        int ancestor = ProcessTree.FindAgentAncestor(Environment.ProcessId, "codex");
        if (ancestor > 0) return ancestor;

        try
        {
            int self = Environment.ProcessId;
            System.Diagnostics.Process? newest = System.Diagnostics.Process.GetProcessesByName("codex")
                .Where(p => p.Id != self)
                .OrderByDescending(SafeStartTime)
                .FirstOrDefault();
            return newest?.Id ?? 0;
        }
        catch (Exception ex)
        {
            Log.Debug($"codex handoff pid lookup failed: {ex.Message}");
            return 0;
        }
    }

    /// <summary>Reads a named argument value.</summary>
    private static string? ArgValue(string[] args, string name)
    {
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i] == name) return args[i + 1];
        }
        return null;
    }

    /// <summary>Returns the Codex home directory.</summary>
    private static string CodexHome() => CodexSkill.CodexHome();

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

    /// <summary>Reads CLAUDE_PID, the ancestor Claude process, or the most recently started Claude process.</summary>
    private static int ResolveClaudePid()
    {
        if (int.TryParse(Environment.GetEnvironmentVariable("CLAUDE_PID"), out int envPid) && envPid > 0)
            return envPid;

        int ancestor = ProcessTree.FindAgentAncestor(Environment.ProcessId, "claude");
        if (ancestor > 0) return ancestor;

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
