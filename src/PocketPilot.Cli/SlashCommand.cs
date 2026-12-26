using PocketPilot.Core;

namespace PocketPilot.Cli;

/// <summary>
/// Installs the /to-telegram Claude Code slash command.
/// </summary>
public static class SlashCommand
{
    private const string Marker = "<!-- pocketpilot:handoff -->";
    private const string FileName = "to-telegram.md";
    /// <summary>
    /// Returns the user-level Claude Code command path used for the Telegram handoff.
    /// </summary>
    public static string PathFor()
    {
        string? configDir = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR");
        if (string.IsNullOrWhiteSpace(configDir))
            configDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude");
        return Path.Combine(configDir, "commands", FileName);
    }
    /// <summary>
    /// Installs the Claude Code command that hands the current session to Telegram.
    /// Existing user-owned command files are preserved unless they contain PocketPilot's marker.
    /// Returns the installed path, or null when installation is skipped or fails.
    /// </summary>
    public static string? EnsureInstalled(AppConfig config)
    {
        string path = PathFor();
        try
        {
            if (File.Exists(path))
            {
                string existing = File.ReadAllText(path);
                if (!existing.Contains(Marker, StringComparison.Ordinal))
                {
                    Log.Debug($"Leaving user-owned slash command untouched: {path}");
                    return null;
                }
            }

            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            string self = SelfCommand.Build("handoff", "--port", config.ApprovalPort.ToString());
            string content =
                "---\n" +
                "description: Move this Claude session to Telegram and exit\n" +
                "allowed-tools: Bash\n" +
                "---\n\n" +
                Marker + "\n" +
                "!`" + self + "`\n\n" +
                "The command above hands this session to Telegram and closes Claude. " +
                "If it printed an error instead, tell the user that error and stop.\n";
            File.WriteAllText(path, content);
            return path;
        }
        catch (Exception ex)
        {
            Log.Debug($"Could not install slash command {path}: {ex.Message}");
            return null;
        }
    }
}
