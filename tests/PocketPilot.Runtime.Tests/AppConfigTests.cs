using PocketPilot.Core;
using PocketPilot.Runtime;
using PocketPilot.Runtime.Persistence;
using Xunit;

namespace PocketPilot.Runtime.Tests;
/// <summary>
/// Covers configuration loading and workspace trust decisions.
/// The cases distinguish optional channel credentials, initial workspace trust, explicit allowed-root restrictions, and incomplete channel settings.
/// These checks keep startup convenient while preserving the configured workspace boundary.
/// </summary>
public sealed class AppConfigTests
{
    /// <summary>
    /// Exercises Load Succeeds WithoutTelegramCredentials through the test fixture's observable contract.
    /// </summary>
    [Fact]
    public void Load_Succeeds_WithoutTelegramCredentials()
    {
        Dictionary<string, string?> prev = ClearEnv(
            "TELEGRAM_BOT_TOKEN",
            "TELEGRAM_ALLOWED_CHAT_ID",
            "TELEGRAM_ALLOWED_USER_ID",
            "ALLOWED_ROOTS",
            "AGENT_REMOTE_NO_DOTENV");

        try
        {
            Environment.SetEnvironmentVariable("AGENT_REMOTE_NO_DOTENV", "1");
            AppConfig config = AppConfig.Load([], loadDotEnv: false);

            Assert.Null(config.Telegram);
            Assert.NotEmpty(config.AllowedRoots);
            Assert.False(config.HasExplicitAllowedRoots);
            Assert.NotEmpty(config.IpcEndpoint);
        }
        finally
        {
            RestoreEnv(prev);
        }
    }
    /// <summary>
    /// Exercises EnsureWorkspace AutoTrustsDirectory WhenAllowedRootsNotExplicit through the test fixture's observable contract.
    /// </summary>
    [Fact]
    public async Task EnsureWorkspace_AutoTrustsDirectory_WhenAllowedRootsNotExplicit()
    {
        string tempBase = Path.Combine(Path.GetTempPath(), $"pp-roots-{Guid.NewGuid():N}");
        string initialRoot = Path.Combine(tempBase, "home");
        string externalProject = Path.Combine(tempBase, "other-drive-project");
        string dataDir = Path.Combine(tempBase, "data");
        Directory.CreateDirectory(initialRoot);
        Directory.CreateDirectory(externalProject);
        Directory.CreateDirectory(dataDir);

        try
        {
            AppConfig config = new()
            {
                AllowedRoots = [initialRoot],
                HasExplicitAllowedRoots = false,
                DataDir = dataDir,
            };

            using SqliteSessionStore store = new(dataDir);
            WorkspaceService service = new(config, store);

            Assert.False(config.IsPathAllowed(externalProject));

            var ws = await service.EnsureWorkspaceAsync(externalProject);
            Assert.Equal(Path.GetFullPath(externalProject), ws.RootPath);
            Assert.True(config.IsPathAllowed(externalProject));
            Assert.Equal(Path.GetFullPath(externalProject), config.ResolveProjectPath(externalProject));
        }
        finally
        {
            try { Directory.Delete(tempBase, recursive: true); } catch { }
        }
    }
    /// <summary>
    /// Exercises EnsureWorkspace RejectsOutsidePath WhenAllowedRootsExplicit through the test fixture's observable contract.
    /// </summary>
    [Fact]
    public async Task EnsureWorkspace_RejectsOutsidePath_WhenAllowedRootsExplicit()
    {
        string tempBase = Path.Combine(Path.GetTempPath(), $"pp-roots-strict-{Guid.NewGuid():N}");
        string allowedRoot = Path.Combine(tempBase, "allowed");
        string outsideProject = Path.Combine(tempBase, "outside");
        string dataDir = Path.Combine(tempBase, "data");
        Directory.CreateDirectory(allowedRoot);
        Directory.CreateDirectory(outsideProject);
        Directory.CreateDirectory(dataDir);

        try
        {
            AppConfig config = new()
            {
                AllowedRoots = [allowedRoot],
                HasExplicitAllowedRoots = true,
                DataDir = dataDir,
            };

            using SqliteSessionStore store = new(dataDir);
            WorkspaceService service = new(config, store);

            await Assert.ThrowsAsync<ConfigException>(() => service.EnsureWorkspaceAsync(outsideProject));
            Assert.False(config.IsPathAllowed(outsideProject));
        }
        finally
        {
            try { Directory.Delete(tempBase, recursive: true); } catch { }
        }
    }
    /// <summary>
    /// Exercises Load Throws OnPartialTelegramConfiguration through the test fixture's observable contract.
    /// </summary>
    [Fact]
    public void Load_Throws_OnPartialTelegramConfiguration()
    {
        Dictionary<string, string?> prev = ClearEnv(
            "TELEGRAM_BOT_TOKEN",
            "TELEGRAM_ALLOWED_CHAT_ID",
            "TELEGRAM_ALLOWED_USER_ID",
            "AGENT_REMOTE_NO_DOTENV");

        try
        {
            Environment.SetEnvironmentVariable("AGENT_REMOTE_NO_DOTENV", "1");
            Environment.SetEnvironmentVariable("TELEGRAM_BOT_TOKEN", "test-token");

            ConfigException ex = Assert.Throws<ConfigException>(() => AppConfig.Load([], loadDotEnv: false));
            Assert.Contains("TELEGRAM_ALLOWED_CHAT_ID", ex.Message);
            Assert.Contains("TELEGRAM_ALLOWED_USER_ID", ex.Message);
        }
        finally
        {
            RestoreEnv(prev);
        }
    }

    private static Dictionary<string, string?> ClearEnv(params string[] keys)
    {
        Dictionary<string, string?> prev = new();
        foreach (string key in keys)
        {
            prev[key] = Environment.GetEnvironmentVariable(key);
            Environment.SetEnvironmentVariable(key, null);
        }
        return prev;
    }

    private static void RestoreEnv(Dictionary<string, string?> prev)
    {
        foreach ((string key, string? val) in prev)
            Environment.SetEnvironmentVariable(key, val);
    }
}
