using PocketPilot.Contracts;
using PocketPilot.Core;
using PocketPilot.Runtime;
using PocketPilot.Runtime.Approvals;
using PocketPilot.Runtime.Events;
using PocketPilot.Runtime.Ipc;
using PocketPilot.Runtime.Persistence;
using Xunit;

namespace PocketPilot.Runtime.Tests;
/// <summary>
/// Exercises credential persistence and its IPC management surface.
/// The tests verify protected storage, restrictive Unix permissions, configuration fallback, and status responses that reveal key names without secret values.
/// These checks protect credentials on disk and across the local runtime boundary.
/// </summary>
public sealed class CredentialStoreTests
{
    /// <summary>
    /// Verifies channel credentials round-trip through the platform store and AppConfig fallback.
    /// Windows storage must not contain the plaintext token, while Unix storage is restricted to the owner.
    /// The test restores environment variables after checking that key names and values remain distinct.
    /// </summary>
    [Fact]
    public void OsCredentialStore_EncryptsRoundTrip_AndConfigFallsBackToStore()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"pp-cred-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        string storeFile = Path.Combine(tempDir, "credentials.dat");
        UnixFileMode existingDirectoryMode = UnixFileMode.UserRead | UnixFileMode.UserWrite |
            UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute;
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(tempDir, existingDirectoryMode);

        Dictionary<string, string?> saved = new();
        string[] keys =
        {
            "AGENT_REMOTE_NO_DOTENV",
            "TELEGRAM_BOT_TOKEN", "TELEGRAM_ALLOWED_CHAT_ID", "TELEGRAM_ALLOWED_USER_ID",
            "DISCORD_BOT_TOKEN", "DISCORD_ALLOWED_CHANNEL_ID", "DISCORD_ALLOWED_USER_ID",
            "SLACK_BOT_TOKEN", "SLACK_APP_TOKEN", "SLACK_ALLOWED_CHANNEL_ID", "SLACK_ALLOWED_USER_ID",
        };
        foreach (string k in keys)
        {
            saved[k] = Environment.GetEnvironmentVariable(k);
            Environment.SetEnvironmentVariable(k, null);
        }

        try
        {
            Environment.SetEnvironmentVariable("AGENT_REMOTE_NO_DOTENV", "1");

            OsCredentialStore store = new(storeFile);
            store.Set("DISCORD_BOT_TOKEN", "secret-discord-token");
            store.Set("DISCORD_ALLOWED_CHANNEL_ID", "chan-99");
            store.Set("DISCORD_ALLOWED_USER_ID", "user-42");

            if (!OperatingSystem.IsWindows())
            {
                UnixFileMode ownerOnlyFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;
                Assert.Equal(ownerOnlyFile, File.GetUnixFileMode(storeFile));
                Assert.Equal(existingDirectoryMode, File.GetUnixFileMode(tempDir));
            }

            // On Windows, verify the file on disk does NOT contain plaintext secret
            if (OperatingSystem.IsWindows())
            {
                string rawDiskText = File.ReadAllText(storeFile);
                Assert.DoesNotContain("secret-discord-token", rawDiskText, StringComparison.Ordinal);
            }

            Assert.Equal("secret-discord-token", store.Get("discord_bot_token"));
            Assert.Equal(3, store.ListKeys().Count);

            // Verify AppConfig loads Discord settings from OS credential store when env vars are unset
            AppConfig cfg = AppConfig.Load([], loadDotEnv: false, credentialStore: store);
            Assert.NotNull(cfg.Discord);
            Assert.Equal("secret-discord-token", cfg.Discord!.BotToken);
            Assert.Equal("chan-99", cfg.Discord.AllowedChannelId);
            Assert.Equal("user-42", cfg.Discord.AllowedUserId);

            Assert.True(store.Delete("DISCORD_BOT_TOKEN"));
            Assert.Null(store.Get("DISCORD_BOT_TOKEN"));
        }
        finally
        {
            foreach ((string k, string? v) in saved)
                Environment.SetEnvironmentVariable(k, v);
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    /// <summary>
    /// Confirms a new Unix credential directory is created with owner-only access.
    /// The test uses a fresh nested path so it does not change permissions on a shared temporary directory.
    /// Windows skips the filesystem-mode assertion because its credential backend uses DPAPI.
    /// </summary>
    [Fact]
    public void OsCredentialStore_CreatesPrivateDirectoryForNewStorePath()
    {
        if (OperatingSystem.IsWindows()) return;

        string root = Path.Combine(Path.GetTempPath(), "pp-credential-dir-test-" + Guid.NewGuid().ToString("N"));
        string privateDir = Path.Combine(root, "credentials");
        try
        {
            OsCredentialStore store = new(Path.Combine(privateDir, "credentials.json"));
            store.Set("TELEGRAM_BOT_TOKEN", "secret");

            UnixFileMode ownerOnlyDirectory = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
            Assert.Equal(ownerOnlyDirectory, File.GetUnixFileMode(privateDir));
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    /// <summary>
    /// Verifies credentials can be set, listed, and deleted through the local IPC surface.
    /// The returned status may expose configured key names but must never include credential values.
    /// A temporary runtime endpoint and data directory isolate this round trip from other tests.
    /// </summary>
    [Fact]
    public async Task CredentialsIpc_SetsListsAndDeletes_WithoutLeakingValues()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"pp-cred-ipc-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        string storeFile = Path.Combine(tempDir, "credentials.dat");
        string endpoint = OperatingSystem.IsWindows()
            ? $"pp-cred-test-{Guid.NewGuid():N}"
            : Path.Combine(tempDir, "runtime.sock");

        try
        {
            AppConfig config = new()
            {
                AllowedRoots = [tempDir],
                DataDir = tempDir,
                IpcEndpoint = endpoint,
            };

            OsCredentialStore credStore = new(storeFile);
            using SqliteSessionStore store = new(tempDir);
            RuntimeEventBus bus = new();
            ApprovalManager approvals = new(store, bus, 60);
            await using PocketPilotRuntime runtime = new(config, store, bus, approvals, Array.Empty<IAgentProvider>(), credStore);
            await using RuntimeIpcServer server = new(runtime, endpoint);
            await server.StartAsync(CancellationToken.None);

            await using RuntimeIpcClient client = new(endpoint);

            CredentialStoreStatusDto initial = await client.GetCredentialStatusAsync();
            Assert.False(string.IsNullOrWhiteSpace(initial.Backend));
            Assert.Empty(initial.ConfiguredKeys);

            await client.SetCredentialAsync("SLACK_BOT_TOKEN", "xoxb-super-secret");
            CredentialStoreStatusDto afterSet = await client.GetCredentialStatusAsync();
            Assert.Contains("SLACK_BOT_TOKEN", afterSet.ConfiguredKeys);
            Assert.DoesNotContain("xoxb-super-secret", string.Join(",", afterSet.ConfiguredKeys));

            bool deleted = await client.DeleteCredentialAsync("SLACK_BOT_TOKEN");
            Assert.True(deleted);

            CredentialStoreStatusDto afterDelete = await client.GetCredentialStatusAsync();
            Assert.Empty(afterDelete.ConfiguredKeys);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }
}
