using System.Text.Json;
using PocketPilot.Core;

namespace PocketPilot.Providers.Claude;

/// <summary>
/// Writes the temporary Claude settings with the permission hook.
/// </summary>
public static class ClaudeSettings
{
    /// <summary>
    /// Performs the Write operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    public static string Write(AppConfig config, string dataDir)
    {
        dataDir = Path.GetFullPath(dataDir);
        Directory.CreateDirectory(dataDir);
        string path = Path.Combine(dataDir, "claude-settings.json");
        string hookCommand = SelfCommand.Build("hook");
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

        File.WriteAllText(path, JsonSerializer.Serialize(settings, new JsonSerializerOptions
        {
            WriteIndented = true,
        }));
        return path;
    }
}
