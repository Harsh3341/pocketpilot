using System.Text;
using System.Text.Json;

namespace PocketPilot.Claude;

/// <summary>Metadata for one saved Claude conversation.</summary>
public sealed record ClaudeSessionInfo(
    string Id, string Cwd, string Preview, DateTimeOffset UpdatedAt);

/// <summary>Finds and reads saved Claude transcripts.</summary>
public static class ClaudeHistory
{
    /// <summary>Lists recent Claude sessions under allowed roots.</summary>
    public static IReadOnlyList<ClaudeSessionInfo> List(AppConfig config, int limit = 10)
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

        List<ClaudeSessionInfo> result = new List<ClaudeSessionInfo>();
        foreach (string file in files)
        {
            ClaudeSessionInfo? info = ReadFile(file, config);
            if (info is null) continue;
            if (result.Any(r => r.Id == info.Id)) continue;
            result.Add(info);
            if (result.Count >= limit) break;
        }
        return result;
    }

    /// <summary>Finds one Claude session by id.</summary>
    public static ClaudeSessionInfo? Find(string id, AppConfig config)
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

    /// <summary>Reads the working directory and preview from a transcript.</summary>
    private static ClaudeSessionInfo? ReadFile(string path, AppConfig config)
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
                catch (JsonException)
                {
                    // Ignore a partial trailing line from a session still being written.
                }
                if (cwd is not null && preview.Length > 0) break;
            }

            if (string.IsNullOrWhiteSpace(cwd) || !config.IsPathAllowed(cwd)) return null;
            if (!Directory.Exists(cwd)) return null;

            string id = Path.GetFileNameWithoutExtension(path);
            if (!IsValidId(id)) return null;
            preview = preview.Replace('\n', ' ').Replace('\r', ' ').Trim();
            if (preview.Length > 110) preview = preview[..110] + "...";
            if (preview.Length == 0) preview = "(no preview)";

            return new ClaudeSessionInfo(
                id, Path.GetFullPath(cwd), preview, File.GetLastWriteTimeUtc(path));
        }
        catch (Exception ex)
        {
            Log.Debug($"Could not read Claude transcript {path}: {ex.Message}");
            return null;
        }
    }

    /// <summary>Extracts the first user message text.</summary>
    private static string ExtractUserText(JsonElement root)
    {
        if (!root.TryGetProperty("message", out JsonElement message) ||
            !message.TryGetProperty("content", out JsonElement content))
            return "";
        if (content.ValueKind == JsonValueKind.String)
            return content.GetString() ?? "";
        if (content.ValueKind != JsonValueKind.Array) return "";

        List<string> parts = new List<string>();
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

    /// <summary>Returns the Claude projects directory.</summary>
    private static string ProjectsRoot()
    {
        string? configDir = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR");
        if (string.IsNullOrWhiteSpace(configDir))
            configDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude");
        return Path.Combine(configDir, "projects");
    }

    /// <summary>Checks that a session id is safe to use as a filename.</summary>
    private static bool IsValidId(string id)
        => id.Length is >= 8 and <= 80 &&
           id.All(c => char.IsLetterOrDigit(c) || c == '-' || c == '_');
}
