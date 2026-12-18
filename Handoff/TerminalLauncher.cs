using System.Diagnostics;
using System.Text;

namespace PocketPilot.Handoff;

/// <summary>Opens a terminal window running Claude Code on a saved session.</summary>
public static class TerminalLauncher
{
    /// <summary>Launches a terminal in the project folder resuming the session. Returns an error message or null.</summary>
    public static string? Launch(string cwd, string claudeBin, string sessionId)
    {
        if (!Directory.Exists(cwd)) return $"Directory does not exist: {cwd}";
        try
        {
            if (OperatingSystem.IsWindows()) return LaunchWindows(cwd, claudeBin, sessionId);
            if (OperatingSystem.IsMacOS()) return LaunchMac(cwd, claudeBin, sessionId);
            return LaunchLinux(cwd, claudeBin, sessionId);
        }
        catch (Exception ex)
        {
            Log.Error($"Terminal launch failed: {ex.Message}");
            return ex.Message;
        }
    }

    /// <summary>Opens Windows Terminal, falling back to cmd.</summary>
    private static string? LaunchWindows(string cwd, string claudeBin, string sessionId)
    {
        string? wt = FindOnPath("wt.exe");
        if (wt is not null)
        {
            ProcessStartInfo psi = new ProcessStartInfo
            {
                FileName = wt,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            psi.ArgumentList.Add("-d");
            psi.ArgumentList.Add(cwd);
            psi.ArgumentList.Add("--");
            psi.ArgumentList.Add(claudeBin);
            psi.ArgumentList.Add("--resume");
            psi.ArgumentList.Add(sessionId);
            if (Process.Start(psi) is not null) return null;
        }

        string args = $"/c start \"\" /D \"{cwd}\" cmd.exe /k \"{claudeBin}\" --resume {sessionId}";
        Process.Start(new ProcessStartInfo("cmd.exe", args) { UseShellExecute = false, CreateNoWindow = true });
        return null;
    }

    /// <summary>Opens Terminal.app with osascript.</summary>
    private static string? LaunchMac(string cwd, string claudeBin, string sessionId)
    {
        string command = $"cd {ShellQuote(cwd)} && {ShellQuote(claudeBin)} --resume {sessionId}";
        string script = $"tell application \"Terminal\" to do script \"{EscapeAppleScript(command)}\"";
        ProcessStartInfo psi = new ProcessStartInfo
        {
            FileName = "osascript",
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        psi.ArgumentList.Add("-e");
        psi.ArgumentList.Add(script);
        psi.ArgumentList.Add("-e");
        psi.ArgumentList.Add("tell application \"Terminal\" to activate");
        Process.Start(psi);
        return null;
    }

    /// <summary>Opens the first available Linux terminal emulator.</summary>
    private static string? LaunchLinux(string cwd, string claudeBin, string sessionId)
    {
        string command = $"cd {ShellQuote(cwd)} && exec {ShellQuote(claudeBin)} --resume {sessionId}";

        string? envTerminal = Environment.GetEnvironmentVariable("TERMINAL");
        if (!string.IsNullOrWhiteSpace(envTerminal))
        {
            string name = envTerminal.Trim();
            if (TryStartLinuxTerminal(name, new[] { "-e", "bash", "-lc", command })) return null;
        }

        (string Name, string[] Prefix)[] candidates =
        {
            ("gnome-terminal", new[] { "--", "bash", "-lc", command }),
            ("konsole", new[] { "-e", "bash", "-lc", command }),
            ("xfce4-terminal", new[] { "-x", "bash", "-lc", command }),
            ("alacritty", new[] { "-e", "bash", "-lc", command }),
            ("kitty", new[] { "bash", "-lc", command }),
            ("xterm", new[] { "-e", "bash", "-lc", command }),
        };
        foreach ((string name, string[] prefix) in candidates)
        {
            if (TryStartLinuxTerminal(name, prefix)) return null;
        }
        return "No terminal emulator found. Set TERMINAL in the environment.";
    }

    /// <summary>Tries to start a terminal emulator from PATH.</summary>
    private static bool TryStartLinuxTerminal(string name, string[] args)
    {
        string? resolved = FindOnPath(name);
        if (resolved is null) return false;
        try
        {
            ProcessStartInfo psi = new ProcessStartInfo
            {
                FileName = resolved,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            foreach (string arg in args) psi.ArgumentList.Add(arg);
            return Process.Start(psi) is not null;
        }
        catch (Exception ex)
        {
            Log.Debug($"Could not start {name}: {ex.Message}");
            return false;
        }
    }

    /// <summary>Finds an executable on PATH.</summary>
    private static string? FindOnPath(string name)
    {
        string? path = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(path)) return null;
        foreach (string dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            string candidate = Path.Combine(dir.Trim(), name);
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    /// <summary>Quotes one argument for a POSIX shell.</summary>
    private static string ShellQuote(string value)
        => "'" + value.Replace("'", "'\\''") + "'";

    /// <summary>Escapes a string for an AppleScript double-quoted literal.</summary>
    private static string EscapeAppleScript(string value)
        => value.Replace("\\", "\\\\").Replace("\"", "\\\"");
}
