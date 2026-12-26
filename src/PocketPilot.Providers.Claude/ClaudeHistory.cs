using System.Text;
using System.Text.Json;
using PocketPilot.Contracts;
using PocketPilot.Core;

namespace PocketPilot.Providers.Claude;

/// <summary>
/// Finds and reads saved Claude transcripts.
/// </summary>
public static class ClaudeHistory
{
    /// <summary>
    /// Lists recent readable Claude transcripts whose working directories are allowed.
    /// </summary>
    /// <remarks>Only transcript headers are scanned for a short preview, and duplicate session IDs are omitted.</remarks>
    /// <param name="config">Configuration used to enforce allowed workspace roots.</param>
    /// <param name="limit">Maximum number of sessions to return.</param>
    public static IReadOnlyList<SavedSessionInfoDto> List(AppConfig config, int limit = 10)
    {
        string root = ProjectsRoot();
        if (!Directory.Exists(root)) return [];

        IEnumerable<string> files;
        try
        {
            files = Directory.EnumerateDirectories(root)
                .SelectMany(d => Directory.EnumerateFiles(d, "*.jsonl", SearchOption.TopDirectoryOnly))
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .Take(80);
        }
        catch (Exception ex)
        {
            Log.Debug($"Claude history scan failed: {ex.Message}");
            return [];
        }

        List<SavedSessionInfoDto> result = new();
        foreach (string file in files)
        {
            SavedSessionInfoDto? info = ReadFile(file, config);
            if (info is null) continue;
            if (result.Any(r => r.EngineSessionId == info.EngineSessionId)) continue;
            result.Add(info);
            if (result.Count >= limit) break;
        }
        return result;
    }
    /// <summary>
    /// Finds a Claude transcript by session ID, subject to ID and workspace validation.
    /// </summary>
    public static SavedSessionInfoDto? Find(string id, AppConfig config)
    {
        if (!IsValidId(id)) return null;
        string root = ProjectsRoot();
        if (!Directory.Exists(root)) return null;

        try
        {
            foreach (string dir in Directory.EnumerateDirectories(root))
            {
                string candidate = Path.Combine(dir, id + ".jsonl");
                if (File.Exists(candidate))
                    return ReadFile(candidate, config);
            }
        }
        catch (Exception ex)
        {
            Log.Debug($"Claude history lookup failed: {ex.Message}");
        }
        return null;
    }
    /// <summary>
    /// Checks whether an ID is safe to use as a transcript filename.
    /// </summary>
    public static bool IsValidId(string id)
        => id.Length is >= 8 and <= 80 &&
           id.All(c => char.IsLetterOrDigit(c) || c == '-' || c == '_');

    private static SavedSessionInfoDto? ReadFile(string path, AppConfig config)
    {
        try
        {
            using FileStream stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using StreamReader reader = new StreamReader(stream, Encoding.UTF8);
            string? cwd = null;
            string preview = "";
            for (int i = 0; i < 200 && reader.ReadLine() is { } line; i++)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                try
                {
                    using JsonDocument doc = JsonDocument.Parse(line);
                    JsonElement root = doc.RootElement;
                    if (cwd is null && root.TryGetProperty("cwd", out JsonElement c) && c.ValueKind == JsonValueKind.String)
                        cwd = c.GetString();
                    if (preview.Length == 0 && root.TryGetProperty("type", out JsonElement type) && type.GetString() == "user")
                        preview = ExtractUserText(root);
                }
                catch (JsonException) { }
                if (cwd is not null && preview.Length > 0) break;
            }

            if (string.IsNullOrWhiteSpace(cwd) || !config.IsPathAllowed(cwd)) return null;
            if (!Directory.Exists(cwd)) return null;

            string id = Path.GetFileNameWithoutExtension(path);
            if (!IsValidId(id)) return null;
            preview = preview.Replace('\n', ' ').Replace('\r', ' ').Trim();
            if (preview.Length > 110) preview = preview[..110] + "...";
            if (preview.Length == 0) preview = "(no preview)";

            return new SavedSessionInfoDto(
                "claude", id, Path.GetFullPath(cwd), preview, File.GetLastWriteTimeUtc(path));
        }
        catch (Exception ex)
        {
            Log.Debug($"Could not read Claude transcript {path}: {ex.Message}");
            return null;
        }
    }

    private static string ExtractUserText(JsonElement root)
    {
        if (!root.TryGetProperty("message", out JsonElement message) ||
            !message.TryGetProperty("content", out JsonElement content))
            return "";
        if (content.ValueKind == JsonValueKind.String)
            return content.GetString() ?? "";
        if (content.ValueKind != JsonValueKind.Array) return "";

        List<string> parts = new();
        foreach (JsonElement block in content.EnumerateArray())
        {
            if (block.ValueKind == JsonValueKind.String)
                parts.Add(block.GetString() ?? "");
            else if (block.ValueKind == JsonValueKind.Object &&
                     block.TryGetProperty("type", out JsonElement type) &&
                     type.GetString() == "text" &&
                     block.TryGetProperty("text", out JsonElement text))
                parts.Add(text.GetString() ?? "");
        }
        return string.Join(" ", parts);
    }

    private static string ProjectsRoot()
    {
        string? configDir = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR");
        if (string.IsNullOrWhiteSpace(configDir))
            configDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude");
        return Path.Combine(configDir, "projects");
    }
}
