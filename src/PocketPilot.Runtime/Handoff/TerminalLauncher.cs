using System.Diagnostics;
using PocketPilot.Core;

namespace PocketPilot.Runtime.Handoff;

/// <summary>
/// Opens a terminal window resuming a saved Claude or Codex session on the PC.
/// </summary>
public static class TerminalLauncher
{
    /// <summary>
    /// Opens the configured terminal emulator with Claude Code resuming the supplied session.
    /// The working directory is preserved so relative project paths resolve as before handoff.
    /// Returns null when launch succeeds, or an error message when launch cannot be started.
    /// </summary>
    public static string? Launch(string cwd, string claudeBin, string sessionId)
        => Launch(cwd, claudeBin, new[] { "--resume", sessionId });
    /// <summary>
    /// Opens the configured terminal emulator with Codex resuming the supplied thread.
    /// The working directory is preserved so relative project paths resolve as before handoff.
    /// Returns null when launch succeeds, or an error message when launch cannot be started.
    /// </summary>
    public static string? LaunchCodex(string cwd, string codexBin, string threadId)
        => Launch(cwd, codexBin, new[] { "resume", threadId });

    private static string? Launch(string cwd, string bin, string[] args)
    {
        if (!Directory.Exists(cwd)) return $"Directory does not exist: {cwd}";
        try
        {
            if (OperatingSystem.IsWindows()) return LaunchWindows(cwd, bin, args);
            if (OperatingSystem.IsMacOS()) return LaunchMac(cwd, bin, args);
            return LaunchLinux(cwd, bin, args);
        }
        catch (Exception ex)
        {
            Log.Error($"Terminal launch failed: {ex.Message}");
            return ex.Message;
        }
    }

    private static string? LaunchWindows(string cwd, string bin, string[] args)
    {
        bool needsShell = NeedsWindowsShell(bin);
        string file = needsShell ? "cmd.exe" : bin;
        List<string> fullArgs = new();
        if (needsShell)
        {
            fullArgs.Add("/d");
            fullArgs.Add("/c");
            fullArgs.Add(bin);
        }
        fullArgs.AddRange(args);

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
            psi.ArgumentList.Add(file);
            foreach (string arg in fullArgs) psi.ArgumentList.Add(arg);
            if (Process.Start(psi) is not null) return null;
        }

        string joined = string.Join(' ', fullArgs.Select(a => a.Contains(' ') ? $"\"{a}\"" : a));
        string cmdArgs = $"/c start \"\" /D \"{cwd}\" cmd.exe /k \"{file}\" {joined}";
        Process.Start(new ProcessStartInfo("cmd.exe", cmdArgs) { UseShellExecute = false, CreateNoWindow = true });
        return null;
    }

    private static bool NeedsWindowsShell(string bin)
    {
        string extension = Path.GetExtension(bin);
        if (extension.Equals(".cmd", StringComparison.OrdinalIgnoreCase) ||
            extension.Equals(".bat", StringComparison.OrdinalIgnoreCase))
            return true;
        return extension.Length == 0 && !bin.Contains(Path.DirectorySeparatorChar) && !bin.Contains('/');
    }

    private static string? LaunchMac(string cwd, string bin, string[] args)
    {
        string joined = string.Join(' ', args.Select(ShellQuote));
        string command = $"cd {ShellQuote(cwd)} && {ShellQuote(bin)} {joined}";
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

    private static string? LaunchLinux(string cwd, string bin, string[] args)
    {
        string joined = string.Join(' ', args.Select(ShellQuote));
        string command = $"cd {ShellQuote(cwd)} && exec {ShellQuote(bin)} {joined}";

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

    private static string ShellQuote(string value)
        => "'" + value.Replace("'", "'\\''") + "'";

    private static string EscapeAppleScript(string value)
        => value.Replace("\\", "\\\\").Replace("\"", "\\\"");
}
