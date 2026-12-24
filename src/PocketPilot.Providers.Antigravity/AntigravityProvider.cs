using PocketPilot.Contracts;
using PocketPilot.Core;
using PocketPilot.Providers.Acp;

namespace PocketPilot.Providers.Antigravity;

/// <summary>
/// Native Antigravity CLI provider using Antigravity's built-in ACP stdio server (<c>agy acp</c>).
/// Resolves <c>agy</c> from ANTIGRAVITY_BIN / ANTIGRAVITY_CLI, PATH, or the default local install path.
/// </summary>
public sealed class AntigravityProvider : IAgentProvider
{
    private readonly AcpProvider _acp;

    public string Name => "antigravity";

    public string ResolvedCommand { get; }

    public AntigravityProvider(AppConfig config, IApprovalService approvals)
    {
        ResolvedCommand = ResolveCliPath(config.AntigravityBin);
        _acp = new AcpProvider(
            new AcpProviderConfig(Name, ResolvedCommand, ["acp"]),
            approvals);
    }

    public Task RunTurnAsync(ProviderTurnContext context, ITurnEventSink sink, CancellationToken ct)
        => _acp.RunTurnAsync(context, sink, ct);

    public Task InterruptAsync(SessionDto session, string? providerTurnId, CancellationToken ct = default)
        => _acp.InterruptAsync(session, providerTurnId, ct);

    public Task<IReadOnlyList<SavedSessionInfoDto>> ListSavedSessionsAsync(int limit = 10, CancellationToken ct = default)
        => _acp.ListSavedSessionsAsync(limit, ct);

    public Task<SavedSessionInfoDto?> FindSavedSessionAsync(string engineSessionId, CancellationToken ct = default)
        => _acp.FindSavedSessionAsync(engineSessionId, ct);

    public ValueTask DisposeAsync() => _acp.DisposeAsync();

    /// <summary>
    /// Resolves the Antigravity CLI executable path: explicit config path, PATH lookup,
    /// platform-specific default install location, or fallback command name.
    /// </summary>
    public static string ResolveCliPath(string? configuredBin)
    {
        if (!string.IsNullOrWhiteSpace(configuredBin))
        {
            string trimmed = configuredBin.Trim().Trim('"');
            if (Path.IsPathRooted(trimmed) || trimmed.Contains(Path.DirectorySeparatorChar) || trimmed.Contains(Path.AltDirectorySeparatorChar))
                return Path.GetFullPath(trimmed);

            if (!string.Equals(trimmed, "agy", StringComparison.OrdinalIgnoreCase))
                return trimmed;
        }

        string? onPath = FindOnPath(OperatingSystem.IsWindows() ? ["agy.exe", "agy.cmd", "agy"] : ["agy"]);
        if (onPath is not null)
            return onPath;

        if (OperatingSystem.IsWindows())
        {
            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (!string.IsNullOrWhiteSpace(localAppData))
            {
                string defaultWin = Path.Combine(localAppData, "agy", "bin", "agy.exe");
                if (File.Exists(defaultWin))
                    return defaultWin;
            }
        }
        else
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!string.IsNullOrWhiteSpace(home))
            {
                string defaultUnix = Path.Combine(home, ".local", "bin", "agy");
                if (File.Exists(defaultUnix))
                    return defaultUnix;
            }
        }

        return "agy";
    }

    private static string? FindOnPath(IReadOnlyList<string> candidates)
    {
        string? pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(pathEnv))
            return null;

        foreach (string dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            foreach (string name in candidates)
            {
                try
                {
                    string full = Path.Combine(dir, name);
                    if (File.Exists(full))
                        return full;
                }
                catch
                {
                    // Ignore malformed PATH entries
                }
            }
        }

        return null;
    }
}
