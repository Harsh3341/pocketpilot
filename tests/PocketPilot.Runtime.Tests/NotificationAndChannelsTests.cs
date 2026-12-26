using System.Text.Json;
using PocketPilot.Contracts;
using PocketPilot.Core;
using PocketPilot.Runtime;
using PocketPilot.Runtime.Approvals;
using PocketPilot.Runtime.Events;
using PocketPilot.Runtime.Ipc;
using PocketPilot.Runtime.Notifications;
using PocketPilot.Runtime.Persistence;
using Xunit;

namespace PocketPilot.Runtime.Tests;
/// <summary>
/// Checks optional channel configuration and Away Mode notification routing.
/// The suite rejects partial Discord or Slack credentials and verifies away notifications can be captured and queried over IPC.
/// This preserves startup validation and reliable retrieval of missed activity.
/// </summary>
public sealed class NotificationAndChannelsTests
{
    /// <summary>
    /// Verifies Config ThrowsOnPartialDiscordOrSlackEnv AndSucceedsWhenComplete.
    /// </summary>
    [Fact]
    public void Config_ThrowsOnPartialDiscordOrSlackEnv_AndSucceedsWhenComplete()
    {
        Dictionary<string, string?> saved = new();
        string[] keys =
        {
            "AGENT_REMOTE_NO_DOTENV",
            "TELEGRAM_BOT_TOKEN", "TELEGRAM_ALLOWED_CHAT_ID", "TELEGRAM_ALLOWED_USER_ID",
            "DISCORD_BOT_TOKEN", "DISCORD_ALLOWED_CHANNEL_ID", "DISCORD_ALLOWED_USER_ID",
            "SLACK_BOT_TOKEN", "SLACK_APP_TOKEN", "SLACK_ALLOWED_CHANNEL_ID", "SLACK_ALLOWED_USER_ID",
            "POCKETPILOT_AWAY_MODE",
        };
        foreach (string k in keys)
        {
            saved[k] = Environment.GetEnvironmentVariable(k);
            Environment.SetEnvironmentVariable(k, null);
        }

        try
        {
            Environment.SetEnvironmentVariable("AGENT_REMOTE_NO_DOTENV", "1");

            // Partial Discord config should throw
            Environment.SetEnvironmentVariable("DISCORD_BOT_TOKEN", "tok");
            Assert.Throws<ConfigException>(() => AppConfig.Load([], loadDotEnv: false));

            // Complete Discord config succeeds
            Environment.SetEnvironmentVariable("DISCORD_ALLOWED_CHANNEL_ID", "123");
            Environment.SetEnvironmentVariable("DISCORD_ALLOWED_USER_ID", "456");

            // Partial Slack config should throw
            Environment.SetEnvironmentVariable("SLACK_BOT_TOKEN", "xoxb-1");
            Assert.Throws<ConfigException>(() => AppConfig.Load([], loadDotEnv: false));

            // Complete Slack + Away Mode succeeds
            Environment.SetEnvironmentVariable("SLACK_APP_TOKEN", "xapp-1");
            Environment.SetEnvironmentVariable("SLACK_ALLOWED_CHANNEL_ID", "C123");
            Environment.SetEnvironmentVariable("SLACK_ALLOWED_USER_ID", "U456");
            Environment.SetEnvironmentVariable("POCKETPILOT_AWAY_MODE", "true");

            AppConfig cfg = AppConfig.Load([], loadDotEnv: false);
            Assert.Null(cfg.Telegram);
            Assert.NotNull(cfg.Discord);
            Assert.Equal("123", cfg.Discord!.AllowedChannelId);
            Assert.NotNull(cfg.Slack);
            Assert.Equal("C123", cfg.Slack!.AllowedChannelId);
            Assert.True(cfg.AwayModeDefault);
        }
        finally
        {
            foreach ((string k, string? v) in saved)
                Environment.SetEnvironmentVariable(k, v);
        }
    }
    /// <summary>
    /// Exercises NotificationRouter CapturesWhileYouWereAway AndRoutesOverIpc through the test fixture's observable contract.
    /// </summary>
    [Fact]
    public async Task NotificationRouter_CapturesWhileYouWereAway_AndRoutesOverIpc()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"pp-away-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        string endpoint = OperatingSystem.IsWindows()
            ? $"pp-away-test-{Guid.NewGuid():N}"
            : Path.Combine(tempDir, "runtime.sock");

        try
        {
            AppConfig config = new()
            {
                AllowedRoots = [tempDir],
                DataDir = tempDir,
                IpcEndpoint = endpoint,
            };

            using SqliteSessionStore store = new(tempDir);
            RuntimeEventBus bus = new();
            ApprovalManager approvals = new(store, bus, 60);
            await using PocketPilotRuntime runtime = new(config, store, bus, approvals, Array.Empty<IAgentProvider>());
            await using RuntimeIpcServer server = new(runtime, endpoint);
            await server.StartAsync(CancellationToken.None);

            await using RuntimeIpcClient client = new(endpoint);

            AwayModeStateDto initial = await client.GetAwayModeAsync();
            Assert.False(initial.Enabled);
            Assert.Equal(0, initial.QueuedSummaryCount);

            AwayModeStateDto enabled = await client.SetAwayModeAsync(true);
            Assert.True(enabled.Enabled);

            // Publish events while away
            DateTimeOffset now = DateTimeOffset.UtcNow;
            bus.Publish(new TurnCompletedEvent("sess-1", "turn-1", "Implemented feature X and passed tests.", now));
            bus.Publish(new FileChangedEvent("sess-1", "turn-1", ["src/Foo.cs"], "modified", now));

            // Verify notification routing policy under Away Mode
            var deltaEv = new TextDeltaEvent("sess-1", "turn-1", "chunk", now);
            var toolEv = new ToolStartedEvent("sess-1", "turn-1", "t1", "Bash", "run tests", "dotnet test", now);
            var doneEv = new TurnCompletedEvent("sess-1", "turn-1", "done", now);
            var approvalEv = new ApprovalRequestedEvent(
                new PendingDecisionDto("dec-1", "sess-1", "turn-1", DecisionKind.Approval, "claude", tempDir, "Bash",
                    JsonDocument.Parse("{}").RootElement, "claude:repo #a1", false, now),
                now);

            Assert.False(runtime.Notifications.ShouldNotifyRemote(deltaEv, isOriginChannel: false));
            Assert.False(runtime.Notifications.ShouldNotifyRemote(toolEv, isOriginChannel: true));
            Assert.True(runtime.Notifications.ShouldNotifyRemote(doneEv, isOriginChannel: false));
            Assert.True(runtime.Notifications.ShouldNotifyRemote(approvalEv, isOriginChannel: false));

            AwaySummaryDto summary = await client.GetAwaySummaryAsync(clear: false);
            Assert.True(summary.AwayModeEnabled);
            Assert.Equal(2, summary.Items.Count);
            Assert.Contains(summary.Items, i => i.Kind == "turn_completed");
            Assert.Contains(summary.Items, i => i.Kind == "file_changed");

            // Turn off away mode and clear summary on return
            AwayModeStateDto disabled = await client.SetAwayModeAsync(false);
            Assert.False(disabled.Enabled);
            Assert.Equal(2, disabled.QueuedSummaryCount);

            AwaySummaryDto cleared = await client.GetAwaySummaryAsync(clear: true);
            Assert.Equal(2, cleared.Items.Count);

            AwaySummaryDto afterClear = await client.GetAwaySummaryAsync(clear: false);
            Assert.Empty(afterClear.Items);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }
}
