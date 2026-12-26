using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using PocketPilot.Core;
using PocketPilot.Runtime.Handoff;

namespace PocketPilot.Cli;

/// <summary>
/// CLI shim run from a PC session to hand it over to the PocketPilot runtime.
/// </summary>
public static class HandoffCommand
{
    /// <summary>
    /// Sends the active Claude Code or Codex session to PocketPilot's loopback handoff endpoint.
    /// The command resolves session and process identity from arguments or local session metadata.
    /// Returns a nonzero exit code when identity is missing or the runtime rejects the request.
    /// </summary>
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

        JsonObject payload = new()
        {
            ["sessionId"] = sessionId,
            ["cwd"] = cwd,
            ["pid"] = pid,
        };
        if (codex) payload["engine"] = "codex";

        try
        {
            using HttpClient http = new() { Timeout = TimeSpan.FromSeconds(60) };
            using StringContent content = new(payload.ToJsonString(), Encoding.UTF8, "application/json");
            using HttpResponseMessage response = await http.PostAsync($"http://127.0.0.1:{port}/handoff", content);
            string raw = await response.Content.ReadAsStringAsync();
            string message = ParseMessage(raw);

            if (!response.IsSuccessStatusCode)
            {
                Console.WriteLine(message.Length > 0 ? message : $"PocketPilot rejected the handoff ({(int)response.StatusCode}).");
                return 1;
            }

            try { Console.WriteLine(message.Length > 0 ? message : "Handed off to PocketPilot."); }
            catch (Exception ex) { Log.Debug($"handoff print failed: {ex.Message}"); }
            return 0;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"PocketPilot is not reachable on 127.0.0.1:{port}: {ex.Message}");
            return 1;
        }
    }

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

    private static string ResolveCwd(string[] args)
    {
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i] == "--cwd" && !string.IsNullOrWhiteSpace(args[i + 1]))
                return Path.GetFullPath(args[i + 1]);
        }
        return Environment.CurrentDirectory;
    }

    private static string ResolveCodexSessionId(string[] args, string cwd)
    {
        string? arg = ArgValue(args, "--session");
        if (!string.IsNullOrWhiteSpace(arg)) return arg.Trim();

        string? env = Environment.GetEnvironmentVariable("CODEX_THREAD_ID")
            ?? Environment.GetEnvironmentVariable("CODEX_SESSION_ID");
        if (!string.IsNullOrWhiteSpace(env)) return env.Trim();

        return ResolveNewestCodexSession(cwd);
    }

    private static string ResolveNewestCodexSession(string cwd)
    {
        try
        {
            string sessions = Path.Combine(CodexSkill.CodexHome(), "sessions");
            if (!Directory.Exists(sessions)) return "";

            FileInfo? newest = Directory.EnumerateFiles(sessions, "rollout-*.jsonl", SearchOption.AllDirectories)
                .Select(f => new FileInfo(f))
                .Where(f => f.LastWriteTimeUtc > DateTime.UtcNow.AddMinutes(-30))
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .FirstOrDefault(f => RolloutMatchesCwd(f.FullName, cwd));
            if (newest is null) return "";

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
            return string.Equals(
                Path.GetFullPath(fileCwd).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                Path.GetFullPath(cwd).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
        }
        catch { return false; }
    }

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

    private static string? ArgValue(string[] args, string name)
    {
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i] == name) return args[i + 1];
        }
        return null;
    }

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
                .OrderByDescending(SafeStartTime)
                .FirstOrDefault();
            return newest?.Id ?? 0;
        }
        catch (Exception ex)
        {
            Log.Debug($"handoff pid lookup failed: {ex.Message}");
            return 0;
        }
    }

    private static DateTime SafeStartTime(System.Diagnostics.Process process)
    {
        try { return process.StartTime; }
        catch { return DateTime.MinValue; }
    }

    private static string ParseMessage(string raw)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(raw);
            if (doc.RootElement.TryGetProperty("message", out JsonElement m) && m.ValueKind == JsonValueKind.String)
                return m.GetString() ?? "";
        }
        catch (JsonException) { }
        return raw.Trim();
    }

    private static string ClaudeProjectsRoot()
    {
        string? configDir = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR");
        if (string.IsNullOrWhiteSpace(configDir))
            configDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude");
        return Path.Combine(configDir, "projects");
    }

    private static string EncodeProjectPath(string cwd)
        => new string(cwd.Select(c => char.IsLetterOrDigit(c) ? c : '-').ToArray());
}
