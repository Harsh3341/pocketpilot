namespace PocketPilot;

/// <summary>Application settings loaded from environment variables.</summary>
public sealed class AppConfig
{
    public required string TelegramBotToken { get; init; }
    public required string TelegramChatId { get; init; }
    public required string TelegramUserId { get; init; }
    public required IReadOnlyList<string> AllowedRoots { get; init; }
    public string TelegramApiBase { get; init; } = "https://api.telegram.org";
    public int ApprovalPort { get; init; } = 8787;
    public int ApprovalTimeoutSec { get; init; } = 1800;
    public string ClaudeBin { get; init; } = "claude";
    public string CodexBin { get; init; } = "codex";
    public string? CodexModel { get; init; }
    public string DataDir { get; init; } = ".data";
    public string HandoffSeedMessage { get; init; } = "hi continuing from here";
    public string ApprovalHost => $"http://127.0.0.1:{ApprovalPort}";

    /// <summary>Loads configuration from the environment and an optional .env file.</summary>
    public static AppConfig Load(string[] args)
    {
        LoadDotEnv();

        string token = Require("TELEGRAM_BOT_TOKEN");
        string chat = Require("TELEGRAM_ALLOWED_CHAT_ID");
        string user = Require("TELEGRAM_ALLOWED_USER_ID");

        string rootsRaw = Require("ALLOWED_ROOTS");
        List<string> roots = rootsRaw
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(ExpandHome)
            .Select(Path.GetFullPath)
            .Distinct(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal)
            .ToList();
        if (roots.Count == 0)
            throw new ConfigException("ALLOWED_ROOTS must contain at least one directory.");

        return new AppConfig
        {
            TelegramBotToken = token,
            TelegramChatId = chat,
            TelegramUserId = user,
            AllowedRoots = roots,
            TelegramApiBase = Environment.GetEnvironmentVariable("TELEGRAM_API_BASE") ?? "https://api.telegram.org",
            ApprovalPort = ParseInt("APPROVAL_PORT", 8787, 1, 65535),
            ApprovalTimeoutSec = ParseInt("APPROVAL_TIMEOUT_SEC", 1800, 10, 86400),
            ClaudeBin = Environment.GetEnvironmentVariable("CLAUDE_BIN") ?? "claude",
            CodexBin = Environment.GetEnvironmentVariable("CODEX_BIN") ?? "codex",
            CodexModel = NullIfEmpty(Environment.GetEnvironmentVariable("CODEX_MODEL")),
            DataDir = Path.GetFullPath(ExpandHome(Environment.GetEnvironmentVariable("AGENT_REMOTE_DATA") ?? ".data")),
            HandoffSeedMessage = NullIfEmpty(Environment.GetEnvironmentVariable("HANDOFF_SEED_MESSAGE"))
                ?? "hi continuing from here",
        };
    }

    /// <summary>Returns the bot token for the pairing helper.</summary>
    public static string? GetToken()
    {
        LoadDotEnv();
        return Environment.GetEnvironmentVariable("TELEGRAM_BOT_TOKEN");
    }

    /// <summary>Validates a project path and returns its full path.</summary>
    public string ResolveProjectPath(string input)
    {
        if (string.IsNullOrWhiteSpace(input))
            throw new ConfigException("Project path is required.");
        input = ExpandHome(input.Trim().Trim('"'));
        string full = Path.GetFullPath(input);
        if (IsPathAllowed(full))
        {
            if (!Directory.Exists(full))
                throw new ConfigException($"Directory does not exist: {full}");
            return full;
        }
        throw new ConfigException(
            $"Path is outside ALLOWED_ROOTS ({string.Join(", ", AllowedRoots)}): {full}");
    }

    /// <summary>Checks whether a path is inside one of the allowed roots.</summary>
    public bool IsPathAllowed(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        string full;
        try { full = Path.GetFullPath(ExpandHome(path)); }
        catch { return false; }

        StringComparison comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        foreach (string root in AllowedRoots)
        {
            string trimmed = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (string.Equals(full, trimmed, comparison) ||
                full.StartsWith(trimmed + Path.DirectorySeparatorChar, comparison))
                return true;
        }
        return false;
    }

    /// <summary>Returns null for blank strings.</summary>
    private static string ExpandHome(string path)
    {
        if (path == "~")
            return Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (path.StartsWith("~/", StringComparison.Ordinal) || path.StartsWith("~\\", StringComparison.Ordinal))
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                path[2..]);
        return path;
    }

    private static string? NullIfEmpty(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    /// <summary>Reads a required environment variable.</summary>
    private static string Require(string name)
    {
        string? value = Environment.GetEnvironmentVariable(name);
        if (string.IsNullOrWhiteSpace(value))
            throw new ConfigException($"Missing required environment variable {name}. Copy .env.example to .env and fill it in.");
        return value.Trim();
    }

    /// <summary>Reads an integer environment variable within a range.</summary>
    private static int ParseInt(string name, int fallback, int min, int max)
    {
        string? raw = Environment.GetEnvironmentVariable(name);
        if (string.IsNullOrWhiteSpace(raw)) return fallback;
        if (!int.TryParse(raw, out int value) || value < min || value > max)
            throw new ConfigException($"{name} must be an integer between {min} and {max}.");
        return value;
    }

    /// <summary>Loads key-value pairs from the nearest .env file.</summary>
    private static void LoadDotEnv()
    {
        if (Environment.GetEnvironmentVariable("AGENT_REMOTE_NO_DOTENV") == "1") return;

        string[] candidates = new[]
        {
            Path.Combine(Directory.GetCurrentDirectory(), ".env"),
            Path.Combine(AppContext.BaseDirectory, ".env"),
        };
        string? path = candidates.FirstOrDefault(File.Exists);
        if (path is null) return;

        foreach (string raw in File.ReadAllLines(path))
        {
            string line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            int eq = line.IndexOf('=');
            if (eq <= 0) continue;
            string key = line[..eq].Trim();
            string value = line[(eq + 1)..].Trim();
            if (value.Length >= 2 && value[0] == '"' && value[^1] == '"')
                value = value[1..^1];
            if (Environment.GetEnvironmentVariable(key) is null)
                Environment.SetEnvironmentVariable(key, value);
        }
    }
}

/// <summary>Error thrown when configuration is missing or invalid.</summary>
public sealed class ConfigException(string message) : Exception(message);
