using System.Diagnostics;
using System.Text.Json;
using PocketPilot.Contracts;
using PocketPilot.Core;
using PocketPilot.Providers.Acp;

namespace PocketPilot.Providers.Antigravity;

/// <summary>
/// Native Antigravity CLI provider using Antigravity's built-in ACP stdio server (<c>agy acp</c>).
/// Resolves <c>agy</c> from ANTIGRAVITY_BIN / ANTIGRAVITY_CLI, PATH, or the default local install path.
/// </summary>
public sealed class AntigravityProvider : IAgentProvider, IAgentUsageLimits
{
    private readonly AcpProvider _acp;
    private readonly SemaphoreSlim _usageLock = new(1, 1);
    private ProviderLimitsDto? _cachedLimits;
    private DateTimeOffset _cachedAt;
    /// <summary>
    /// Gets, sets, or exposes the Name member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public string Name => "antigravity";
    /// <summary>
    /// Gets, sets, or exposes the get member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public string ResolvedCommand { get; }
    /// <summary>
    /// Provides the documented public member of this PocketPilot type.
    /// Callers use it as part of the application API.
    /// </summary>
    public AntigravityProvider(AppConfig config, IApprovalService approvals)
    {
        ResolvedCommand = ResolveCliPath(config.AntigravityBin);
        _acp = new AcpProvider(
            new AcpProviderConfig(Name, ResolvedCommand, ["acp"]),
            approvals);
    }
    /// <summary>
    /// Performs the RunTurnAsync operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    public Task RunTurnAsync(ProviderTurnContext context, ITurnEventSink sink, CancellationToken ct)
        => _acp.RunTurnAsync(context, sink, ct);
    /// <summary>
    /// Performs the InterruptAsync operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    public Task InterruptAsync(SessionDto session, string? providerTurnId, CancellationToken ct = default)
        => _acp.InterruptAsync(session, providerTurnId, ct);
    /// <summary>
    /// Gets, sets, or exposes the ct member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public Task<IReadOnlyList<SavedSessionInfoDto>> ListSavedSessionsAsync(int limit = 10, CancellationToken ct = default)
        => _acp.ListSavedSessionsAsync(limit, ct);
    /// <summary>
    /// Performs the FindSavedSessionAsync operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    public Task<SavedSessionInfoDto?> FindSavedSessionAsync(string engineSessionId, CancellationToken ct = default)
        => _acp.FindSavedSessionAsync(engineSessionId, ct);
    /// <summary>
    /// Performs the GetUsageLimitsAsync operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    public async Task<ProviderLimitsDto?> GetUsageLimitsAsync(CancellationToken ct = default)
    {
        if (_cachedLimits is not null && DateTimeOffset.UtcNow - _cachedAt < TimeSpan.FromMinutes(1))
            return _cachedLimits;

        await _usageLock.WaitAsync(ct);
        try
        {
            if (_cachedLimits is not null && DateTimeOffset.UtcNow - _cachedAt < TimeSpan.FromMinutes(1))
                return _cachedLimits;

            using Process process = new()
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = ResolvedCommand,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                },
            };
            process.StartInfo.ArgumentList.Add("usage");
            process.StartInfo.ArgumentList.Add("--json");
            if (!process.Start())
                throw new InvalidOperationException("Could not start the Antigravity CLI quota command.");

            using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(20));
            using CancellationTokenRegistration registration = timeout.Token.Register(() =>
            {
                try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) { }
            });

            Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync(timeout.Token);
            Task<string> stderrTask = process.StandardError.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
            string stdout = await stdoutTask;
            string stderr = await stderrTask;
            if (process.ExitCode != 0)
                throw new InvalidOperationException(string.IsNullOrWhiteSpace(stderr)
                    ? "Antigravity did not return quota data."
                    : "Antigravity did not return quota data.");

            using JsonDocument document = JsonDocument.Parse(stdout);
            List<ProviderLimitWindowDto> windows = [];
            ReadQuotaBuckets(document.RootElement, windows);
            ProviderLimitsDto result = new(Name, windows, DateTimeOffset.UtcNow,
                windows.Count == 0 ? "Antigravity did not report account quota windows." : null);
            _cachedLimits = result;
            _cachedAt = DateTimeOffset.UtcNow;
            return result;
        }
        finally
        {
            _usageLock.Release();
        }
    }

    private static void ReadQuotaBuckets(JsonElement element, List<ProviderLimitWindowDto> windows, string? groupName = null)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            if (TryGetNumber(element, "remaining_fraction", out double remainingFraction))
            {
                AddBucket(element, Math.Clamp(remainingFraction * 100, 0, 100), windows, groupName);
                return;
            }
            if (TryGetNumber(element, "remaining_percent", out double remainingPercent))
            {
                AddBucket(element, Math.Clamp(remainingPercent, 0, 100), windows, groupName);
                return;
            }
            if (element.TryGetProperty("groups", out JsonElement groups) && groups.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement group in groups.EnumerateArray())
                {
                    string label = ReadString(group, "name") ?? ReadString(group, "id") ?? "Model quota";
                    ReadQuotaBuckets(group, windows, label);
                }
                return;
            }
            foreach (JsonProperty property in element.EnumerateObject())
                ReadQuotaBuckets(property.Value, windows, groupName);
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in element.EnumerateArray()) ReadQuotaBuckets(item, windows, groupName);
        }
    }

    private static void AddBucket(JsonElement bucket, double remainingPercent, List<ProviderLimitWindowDto> windows, string? groupName)
    {
        string name = ReadString(bucket, "name") ?? ReadString(bucket, "id") ?? "Model quota";
        DateTimeOffset? reset = null;
        if (bucket.TryGetProperty("reset_time", out JsonElement resetElement) ||
            bucket.TryGetProperty("resetTime", out resetElement))
        {
            if (resetElement.ValueKind == JsonValueKind.String &&
                DateTimeOffset.TryParse(resetElement.GetString(), out DateTimeOffset parsed) &&
                parsed > DateTimeOffset.UnixEpoch) reset = parsed;
            else if (resetElement.TryGetInt64(out long epoch))
            {
                long seconds = epoch > 10_000_000_000 ? epoch / 1000 : epoch;
                if (seconds is > 0 and <= 253402300799) reset = DateTimeOffset.FromUnixTimeSeconds(seconds);
            }
        }

        string? bucketWindow = ReadString(bucket, "window");
        int? duration = bucket.TryGetProperty("windowDurationMins", out JsonElement durationElement) && durationElement.TryGetInt32(out int minutes)
            ? minutes
            : string.Equals(bucketWindow, "weekly", StringComparison.OrdinalIgnoreCase) ? 10080
            : string.Equals(bucketWindow, "5h", StringComparison.OrdinalIgnoreCase) ? 300
            : null;
        string label = string.IsNullOrWhiteSpace(groupName) ? name : $"{groupName} · {name}";
        windows.Add(new ProviderLimitWindowDto(label.Replace('_', ' '), 100 - remainingPercent, reset, duration));
    }

    private static bool TryGetNumber(JsonElement element, string name, out double value)
    {
        value = 0;
        return element.TryGetProperty(name, out JsonElement number) && number.TryGetDouble(out value) && double.IsFinite(value);
    }

    private static string? ReadString(JsonElement element, string name)
        => element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    /// <summary>
    /// Performs the DisposeAsync operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        await _acp.DisposeAsync();
        _usageLock.Dispose();
    }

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
