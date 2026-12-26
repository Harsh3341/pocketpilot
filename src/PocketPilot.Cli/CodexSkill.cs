using PocketPilot.Core;

namespace PocketPilot.Cli;

/// <summary>
/// Installs a Codex skill that hands the current Codex session to Telegram.
/// </summary>
public static class CodexSkill
{
    private const string Marker = "<!-- pocketpilot:handoff -->";
    private const string SkillName = "to-telegram";
    /// <summary>
    /// Returns the destination path for PocketPilot's Codex handoff skill.
    /// </summary>
    public static string PathFor()
        => Path.Combine(CodexHome(), "skills", SkillName, "SKILL.md");
    /// <summary>
    /// Writes PocketPilot's Telegram handoff skill into the active Codex home.
    /// Existing user-owned files are left untouched unless they carry PocketPilot's marker.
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
                    Log.Debug($"Leaving user-owned Codex skill untouched: {path}");
                    return null;
                }
            }

            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            string self = SelfCommand.Build("handoff", "--codex", "--port", config.ApprovalPort.ToString());
            string content =
                "---\n" +
                "name: to-telegram\n" +
                "description: Move this Codex session to Telegram and close the terminal. Use when the user asks to hand off, continue, or move this session to Telegram.\n" +
                "---\n\n" +
                Marker + "\n" +
                "# Move this session to Telegram\n\n" +
                "Run this command with the shell tool from the current project folder:\n\n" +
                "```\n" + self + "\n```\n\n" +
                "The command hands this session to PocketPilot on Telegram and closes Codex. " +
                "If the tool needs approval first, ask for it. If it printed an error instead, tell the user that error and stop. " +
                "Do not run other commands after this one.\n";
            File.WriteAllText(path, content);
            return path;
        }
        catch (Exception ex)
        {
            Log.Debug($"Could not install Codex skill {path}: {ex.Message}");
            return null;
        }
    }
    /// <summary>
    /// Resolves the Codex home from <c>CODEX_HOME</c> or the user's profile directory.
    /// </summary>
    public static string CodexHome()
    {
        string? home = Environment.GetEnvironmentVariable("CODEX_HOME");
        if (!string.IsNullOrWhiteSpace(home)) return home;
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex");
    }
}
