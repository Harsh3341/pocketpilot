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
/// Represents the CredentialStoreTests type in PocketPilot.
/// It groups related behavior and data used by the application.
/// </summary>
public sealed class CredentialStoreTests
{
    /// <summary>
    /// Performs the OsCredentialStore_EncryptsRoundTrip_AndConfigFallsBackToStore operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    [Fact]
    public void OsCredentialStore_EncryptsRoundTrip_AndConfigFallsBackToStore()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"pp-cred-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        string storeFile = Path.Combine(tempDir, "credentials.dat");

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
    /// Performs the CredentialsIpc_SetsListsAndDeletes_WithoutLeakingValues operation.
    /// It exposes this behavior to callers of the containing type.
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
