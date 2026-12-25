namespace PocketPilot.Core;

/// <summary>
/// Optional Telegram bot settings.
/// </summary>
public sealed record TelegramConfig(
    string BotToken,
    string AllowedChatId,
    string AllowedUserId,
    string ApiBase = "https://api.telegram.org");

/// <summary>
/// Optional Discord bot settings (outbound Gateway WebSocket + REST API).
/// </summary>
public sealed record DiscordConfig(
    string BotToken,
    string AllowedChannelId,
    string AllowedUserId,
    string ApiBase = "https://discord.com/api/v10",
    string GatewayUrl = "wss://gateway.discord.gg/?v=10&encoding=json");

/// <summary>
/// Optional Slack app settings (outbound Socket Mode WebSocket + Web API).
/// </summary>
public sealed record SlackConfig(
    string BotToken,
    string AppToken,
    string AllowedChannelId,
    string AllowedUserId,
    string ApiBase = "https://slack.com/api");

/// <summary>
/// Optional ACP (Agent Client Protocol) external agent definition.
/// </summary>
public sealed record AcpProviderConfig(
    string Name,
    string Command,
    IReadOnlyList<string> Args);

/// <summary>
/// Application settings loaded from environment variables and optional .env file.
/// </summary>
public sealed class AppConfig
{
    private readonly object _rootsLock = new();
    private List<string> _allowedRoots = new();
    /// <summary>
    /// Gets, sets, or exposes the init member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public TelegramConfig? Telegram { get; init; }
    /// <summary>
    /// Gets, sets, or exposes the init member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public DiscordConfig? Discord { get; init; }
    /// <summary>
    /// Gets, sets, or exposes the init member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public SlackConfig? Slack { get; init; }
    /// <summary>
    /// Gets, sets, or exposes the init member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public IReadOnlyList<AcpProviderConfig> AcpProviders { get; init; } = Array.Empty<AcpProviderConfig>();
    /// <summary>
    /// Gets, sets, or exposes the init member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public bool AwayModeDefault { get; init; }
    /// <summary>
    /// Gets, sets, or exposes the true member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public bool HasExplicitAllowedRoots { get; init; } = true;
    /// <summary>
    /// Provides the documented public member of this PocketPilot type.
    /// Callers use it as part of the application API.
    /// </summary>
    public required IReadOnlyList<string> AllowedRoots
    {
        get
        {
            lock (_rootsLock) return _allowedRoots.ToArray();
        }
        init
        {
            lock (_rootsLock)
            {
                _allowedRoots = value
                    .Where(static r => !string.IsNullOrWhiteSpace(r))
                    .Select(ExpandHome)
                    .Select(Path.GetFullPath)
                    .Distinct(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal)
                    .ToList();
            }
        }
    }
    /// <summary>
    /// Gets, sets, or exposes the 8787 member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public int ApprovalPort { get; init; } = 8787;
    /// <summary>
    /// Gets, sets, or exposes the 1800 member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public int ApprovalTimeoutSec { get; init; } = 1800;
    /// <summary>
    /// Gets, sets, or exposes the init member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public string ClaudeBin { get; init; } = "claude";
    /// <summary>
    /// Gets, sets, or exposes the init member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public string CodexBin { get; init; } = "codex";
    /// <summary>
    /// Gets, sets, or exposes the init member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public string AntigravityBin { get; init; } = "agy";
    /// <summary>
    /// Gets, sets, or exposes the init member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public string? CodexModel { get; init; }
    /// <summary>
    /// Gets, sets, or exposes the init member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public string DataDir { get; init; } = ".data";
    /// <summary>
    /// Gets, sets, or exposes the init member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public string HandoffSeedMessage { get; init; } = "hi continuing from here";
    /// <summary>
    /// Gets, sets, or exposes the init member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public string IpcEndpoint { get; init; } = DefaultIpcEndpoint(".data");
    /// <summary>
    /// Gets, sets, or exposes the ApprovalHost member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public string ApprovalHost => $"http://127.0.0.1:{ApprovalPort}";

    /// <summary>
    /// Loads configuration from environment variables, optional .env file, and OS credential store.
    /// </summary>
    public static AppConfig Load(string[] args, bool loadDotEnv = true, OsCredentialStore? credentialStore = null)
    {
        if (loadDotEnv) LoadDotEnv();

        OsCredentialStore? store = credentialStore
            ?? (Environment.GetEnvironmentVariable("AGENT_REMOTE_NO_CREDENTIAL_STORE") == "1"
                ? null
                : new OsCredentialStore());

        TelegramConfig? telegram = LoadTelegramConfig(store);
        DiscordConfig? discord = LoadDiscordConfig(store);
        SlackConfig? slack = LoadSlackConfig(store);
        IReadOnlyList<AcpProviderConfig> acpProviders = LoadAcpProviders();
        bool awayModeDefault = ParseBool("POCKETPILOT_AWAY_MODE", false);

        string dataDir = Path.GetFullPath(ExpandHome(Environment.GetEnvironmentVariable("AGENT_REMOTE_DATA") ?? ".data"));

        string? rootsRaw = Environment.GetEnvironmentVariable("ALLOWED_ROOTS");
        bool hasExplicitAllowedRoots = !string.IsNullOrWhiteSpace(rootsRaw);
        List<string> roots;
        if (!hasExplicitAllowedRoots)
        {
            roots = new List<string> { Path.GetFullPath(Directory.GetCurrentDirectory()) };
        }
        else
        {
            roots = rootsRaw!
                .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(ExpandHome)
                .Select(Path.GetFullPath)
                .Distinct(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal)
                .ToList();
            if (roots.Count == 0)
                throw new ConfigException("ALLOWED_ROOTS must contain at least one directory.");
        }

        string ipcEndpoint = NullIfEmpty(Environment.GetEnvironmentVariable("POCKETPILOT_IPC_ENDPOINT"))
            ?? DefaultIpcEndpoint(dataDir);

        return new AppConfig
        {
            Telegram = telegram,
            Discord = discord,
            Slack = slack,
            AcpProviders = acpProviders,
            AwayModeDefault = awayModeDefault,
            HasExplicitAllowedRoots = hasExplicitAllowedRoots,
            AllowedRoots = roots,
            ApprovalPort = ParseInt("APPROVAL_PORT", 8787, 1, 65535),
            ApprovalTimeoutSec = ParseInt("APPROVAL_TIMEOUT_SEC", 1800, 10, 86400),
            ClaudeBin = Environment.GetEnvironmentVariable("CLAUDE_BIN") ?? "claude",
            CodexBin = Environment.GetEnvironmentVariable("CODEX_BIN") ?? "codex",
            AntigravityBin = NullIfEmpty(Environment.GetEnvironmentVariable("ANTIGRAVITY_BIN"))
                ?? NullIfEmpty(Environment.GetEnvironmentVariable("ANTIGRAVITY_CLI"))
                ?? "agy",
            CodexModel = NullIfEmpty(Environment.GetEnvironmentVariable("CODEX_MODEL")),
            DataDir = dataDir,
            HandoffSeedMessage = NullIfEmpty(Environment.GetEnvironmentVariable("HANDOFF_SEED_MESSAGE"))
                ?? "hi continuing from here",
            IpcEndpoint = ipcEndpoint,
        };
    }

    /// <summary>
    /// Returns the default per-user IPC pipe name (Windows) or socket path (Unix).
    /// </summary>
    public static string DefaultIpcEndpoint(string dataDir)
    {
        if (OperatingSystem.IsWindows())
        {
            string user = SanitizePipeSegment(Environment.UserName);
            return $"pocketpilot-runtime-{user}";
        }

        return Path.Combine(Path.GetFullPath(dataDir), "runtime.sock");
    }

    /// <summary>
    /// Returns the bot token for the pairing helper.
    /// </summary>
    public static string? GetTelegramToken()
    {
        LoadDotEnv();
        return NullIfEmpty(Environment.GetEnvironmentVariable("TELEGRAM_BOT_TOKEN"));
    }

    /// <summary>
    /// Validates a project path and returns its full path.
    /// </summary>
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

    /// <summary>
    /// Adds a directory to the allowed roots list at runtime (used when the local user
    /// opens a project folder in the Desktop IDE without an explicit ALLOWED_ROOTS restriction).
    /// </summary>
    public bool AddAllowedRoot(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        string full;
        try { full = Path.GetFullPath(ExpandHome(path.Trim().Trim('"'))); }
        catch { return false; }

        if (!Directory.Exists(full)) return false;

        StringComparison comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        lock (_rootsLock)
        {
            if (IsPathAllowedLocked(full, comparison))
                return false;

            _allowedRoots.Add(full);
            return true;
        }
    }

    /// <summary>
    /// Checks whether a path is inside one of the allowed roots.
    /// </summary>
    public bool IsPathAllowed(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        string full;
        try { full = Path.GetFullPath(ExpandHome(path)); }
        catch { return false; }

        StringComparison comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        lock (_rootsLock)
            return IsPathAllowedLocked(full, comparison);
    }

    private bool IsPathAllowedLocked(string full, StringComparison comparison)
    {
        foreach (string root in _allowedRoots)
        {
            string trimmed = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (string.Equals(full, trimmed, comparison) ||
                full.StartsWith(trimmed + Path.DirectorySeparatorChar, comparison))
                return true;
        }
        return false;
    }

    private static string? GetSecretSetting(string name, OsCredentialStore? store)
        => NullIfEmpty(Environment.GetEnvironmentVariable(name)) ?? NullIfEmpty(store?.Get(name));

    private static TelegramConfig? LoadTelegramConfig(OsCredentialStore? store)
    {
        string? token = GetSecretSetting("TELEGRAM_BOT_TOKEN", store);
        string? chat = GetSecretSetting("TELEGRAM_ALLOWED_CHAT_ID", store);
        string? user = GetSecretSetting("TELEGRAM_ALLOWED_USER_ID", store);

        if (token is null && chat is null && user is null)
            return null;

        List<string> missing = new();
        if (token is null) missing.Add("TELEGRAM_BOT_TOKEN");
        if (chat is null) missing.Add("TELEGRAM_ALLOWED_CHAT_ID");
        if (user is null) missing.Add("TELEGRAM_ALLOWED_USER_ID");
        if (missing.Count > 0)
        {
            throw new ConfigException(
                $"Incomplete Telegram configuration. Missing: {string.Join(", ", missing)}. " +
                "Set all three variables to enable Telegram, or unset all three to run without Telegram.");
        }

        string apiBase = NullIfEmpty(Environment.GetEnvironmentVariable("TELEGRAM_API_BASE"))
            ?? "https://api.telegram.org";
        return new TelegramConfig(token!, chat!, user!, apiBase);
    }

    private static DiscordConfig? LoadDiscordConfig(OsCredentialStore? store)
    {
        string? token = GetSecretSetting("DISCORD_BOT_TOKEN", store);
        string? channel = GetSecretSetting("DISCORD_ALLOWED_CHANNEL_ID", store);
        string? user = GetSecretSetting("DISCORD_ALLOWED_USER_ID", store);

        if (token is null && channel is null && user is null)
            return null;

        List<string> missing = new();
        if (token is null) missing.Add("DISCORD_BOT_TOKEN");
        if (channel is null) missing.Add("DISCORD_ALLOWED_CHANNEL_ID");
        if (user is null) missing.Add("DISCORD_ALLOWED_USER_ID");
        if (missing.Count > 0)
        {
            throw new ConfigException(
                $"Incomplete Discord configuration. Missing: {string.Join(", ", missing)}. " +
                "Set all three variables to enable Discord, or unset all three to run without Discord.");
        }

        string apiBase = NullIfEmpty(Environment.GetEnvironmentVariable("DISCORD_API_BASE"))
            ?? "https://discord.com/api/v10";
        string gatewayUrl = NullIfEmpty(Environment.GetEnvironmentVariable("DISCORD_GATEWAY_URL"))
            ?? "wss://gateway.discord.gg/?v=10&encoding=json";
        return new DiscordConfig(token!, channel!, user!, apiBase, gatewayUrl);
    }

    private static SlackConfig? LoadSlackConfig(OsCredentialStore? store)
    {
        string? botToken = GetSecretSetting("SLACK_BOT_TOKEN", store);
        string? appToken = GetSecretSetting("SLACK_APP_TOKEN", store);
        string? channel = GetSecretSetting("SLACK_ALLOWED_CHANNEL_ID", store);
        string? user = GetSecretSetting("SLACK_ALLOWED_USER_ID", store);

        if (botToken is null && appToken is null && channel is null && user is null)
            return null;

        List<string> missing = new();
        if (botToken is null) missing.Add("SLACK_BOT_TOKEN");
        if (appToken is null) missing.Add("SLACK_APP_TOKEN");
        if (channel is null) missing.Add("SLACK_ALLOWED_CHANNEL_ID");
        if (user is null) missing.Add("SLACK_ALLOWED_USER_ID");
        if (missing.Count > 0)
        {
            throw new ConfigException(
                $"Incomplete Slack configuration. Missing: {string.Join(", ", missing)}. " +
                "Set all four variables to enable Slack Socket Mode, or unset all four to run without Slack.");
        }

        string apiBase = NullIfEmpty(Environment.GetEnvironmentVariable("SLACK_API_BASE"))
            ?? "https://slack.com/api";
        return new SlackConfig(botToken!, appToken!, channel!, user!, apiBase);
    }

    private static bool ParseBool(string name, bool fallback)
    {
        string? raw = NullIfEmpty(Environment.GetEnvironmentVariable(name));
        if (raw is null) return fallback;
        return raw.Equals("1", StringComparison.OrdinalIgnoreCase)
            || raw.Equals("true", StringComparison.OrdinalIgnoreCase)
            || raw.Equals("yes", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Parses optional ACP agent definitions from POCKETPILOT_ACP_PROVIDERS.
    /// Format: name=command arg1 arg2;other=other-cli acp
    /// </summary>
    private static IReadOnlyList<AcpProviderConfig> LoadAcpProviders()
    {
        string? raw = NullIfEmpty(Environment.GetEnvironmentVariable("POCKETPILOT_ACP_PROVIDERS"));
        if (raw is null) return Array.Empty<AcpProviderConfig>();

        List<AcpProviderConfig> list = new();
        foreach (string entry in raw.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            int eq = entry.IndexOf('=');
            if (eq <= 0 || eq == entry.Length - 1) continue;
            string name = entry[..eq].Trim().ToLowerInvariant();
            string cmdLine = entry[(eq + 1)..].Trim();
            string[] tokens = cmdLine.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length == 0 || string.IsNullOrWhiteSpace(name)) continue;
            list.Add(new AcpProviderConfig(name, tokens[0], tokens.Skip(1).ToArray()));
        }
        return list;
    }

    private static string SanitizePipeSegment(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "default";
        char[] chars = value.Select(c => char.IsLetterOrDigit(c) || c == '-' || c == '_' ? char.ToLowerInvariant(c) : '_').ToArray();
        return new string(chars);
    }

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

    private static int ParseInt(string name, int fallback, int min, int max)
    {
        string? raw = Environment.GetEnvironmentVariable(name);
        if (string.IsNullOrWhiteSpace(raw)) return fallback;
        if (!int.TryParse(raw, out int value) || value < min || value > max)
            throw new ConfigException($"{name} must be an integer between {min} and {max}.");
        return value;
    }

    private static void LoadDotEnv()
    {
        if (Environment.GetEnvironmentVariable("AGENT_REMOTE_NO_DOTENV") == "1") return;

        string[] candidates =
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

/// <summary>
/// Error thrown when configuration is missing or invalid.
/// </summary>
public sealed class ConfigException(string message) : Exception(message);
