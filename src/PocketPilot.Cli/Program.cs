using Microsoft.AspNetCore.Builder;
using PocketPilot.Channels.Discord;
using PocketPilot.Channels.Slack;
using PocketPilot.Channels.Telegram;
using PocketPilot.Contracts;
using PocketPilot.Core;
using PocketPilot.Providers.Acp;
using PocketPilot.Providers.Antigravity;
using PocketPilot.Providers.Claude;
using PocketPilot.Providers.Codex;
using PocketPilot.Runtime;
using PocketPilot.Runtime.Approvals;
using PocketPilot.Runtime.Events;
using PocketPilot.Runtime.Handoff;
using PocketPilot.Runtime.Ipc;
using PocketPilot.Runtime.Persistence;

namespace PocketPilot.Cli;

/// <summary>
/// Entry point for the PocketPilot local runtime, shims, and CLI commands.
/// </summary>
public static class Program
{
    /// <summary>
    /// Dispatches CLI subcommands or starts the local runtime when no command is supplied.
    /// Configuration errors use exit code 2, while other unhandled errors use exit code 1.
    /// </summary>
    public static async Task<int> Main(string[] args)
    {
        try
        {
            if (args.Length > 0)
            {
                switch (args[0])
                {
                    case "hook":
                        return await HookCommand.RunAsync();
                    case "handoff":
                        return await HandoffCommand.RunAsync(args);
                    case "reset-tty":
                        return TerminalReset.RunHelper(args);
                    case "pair":
                        return await PairAsync();
                    case "status":
                        return await StatusCommandAsync(args);
                    case "approve":
                        return await ResolveApprovalCommandAsync(args, ApprovalDecision.Allow);
                    case "deny":
                        return await ResolveApprovalCommandAsync(args, ApprovalDecision.Deny);
                    case "away":
                        return await AwayCommandAsync(args);
                    case "credentials":
                        return CredentialsCommand(args);
                    case "eval":
                        return await EvalCommand.RunAsync(args);
                }
            }

            return await RunRuntimeAsync(args);
        }
        catch (ConfigException ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 2;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            return 1;
        }
    }

    private static async Task<int> RunRuntimeAsync(string[] args)
    {
        AppConfig config = AppConfig.Load(args);

        using CancellationTokenSource cts = new();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cts.Cancel();
        };

        using SqliteSessionStore store = new(config.DataDir);
        RuntimeEventBus eventBus = new();
        ApprovalManager approvalManager = new(store, eventBus, config.ApprovalTimeoutSec);

        string claudeSettingsPath = ClaudeSettings.Write(config, config.DataDir);
        List<IAgentProvider> providers =
        [
            new ClaudeProvider(config, claudeSettingsPath),
            new CodexProvider(config, approvalManager),
            new AntigravityProvider(config, approvalManager),
        ];
        foreach (AcpProviderConfig acp in config.AcpProviders)
        {
            providers.Add(new AcpProvider(acp, approvalManager));
            Log.Info($"Registered ACP provider '{acp.Name}' ({acp.Command}).");
        }

        await using PocketPilotRuntime runtime = new(config, store, eventBus, approvalManager, providers);
        await using RuntimeIpcServer ipcServer = new(runtime, config.IpcEndpoint);
        await ipcServer.StartAsync(cts.Token);

        WebApplication bridge = await LocalBridgeServer.StartAsync(runtime, cts.Token);

        string? slashCommand = SlashCommand.EnsureInstalled(config);
        string? codexSkill = CodexSkill.EnsureInstalled(config);

        Log.Info($"PocketPilot runtime v{PocketPilotRuntime.RuntimeVersion} started (PID {Environment.ProcessId}).");
        Log.Info($"Local IPC listening on {config.IpcEndpoint}");
        Log.Info($"Local bridge listening on {config.ApprovalHost}");
        if (slashCommand is not null)
            Log.Info($"Installed Claude slash command /to-telegram at {slashCommand}");
        if (codexSkill is not null)
            Log.Info($"Installed Codex skill to-telegram at {codexSkill}");

        List<IChannelAdapter> channels = new();
        if (config.Telegram is not null)
        {
            TelegramChannelAdapter telegram = new(runtime, config.Telegram);
            channels.Add(telegram);
            await telegram.StartAsync(cts.Token);
        }
        if (config.Discord is not null)
        {
            DiscordChannelAdapter discord = new(runtime, config.Discord);
            channels.Add(discord);
            await discord.StartAsync(cts.Token);
        }
        if (config.Slack is not null)
        {
            SlackChannelAdapter slack = new(runtime, config.Slack);
            channels.Add(slack);
            await slack.StartAsync(cts.Token);
        }
        if (channels.Count == 0)
        {
            Log.Info("No remote messaging channels configured — running in local-only mode.");
        }

        try
        {
            await Task.Delay(Timeout.Infinite, cts.Token);
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown via Ctrl+C
        }
        finally
        {
            Log.Info("Stopping PocketPilot runtime...");
            foreach (IChannelAdapter channel in channels)
            {
                await channel.StopAsync(CancellationToken.None);
                await channel.DisposeAsync();
            }
            await bridge.StopAsync(CancellationToken.None);
            await bridge.DisposeAsync();
        }

        return 0;
    }

    private static async Task<int> StatusCommandAsync(string[] args)
    {
        AppConfig config = AppConfig.Load(args);
        await using RuntimeIpcClient client = new(config.IpcEndpoint);
        try
        {
            RuntimeStatusDto status = await client.GetStatusAsync();
            IReadOnlyList<SessionDto> sessions = await client.ListSessionsAsync();
            IReadOnlyList<PendingDecisionDto> pending = await client.ListPendingDecisionsAsync();

            Console.WriteLine($"PocketPilot Runtime v{status.Version} (PID {status.ProcessId})");
            Console.WriteLine($"IPC: {config.IpcEndpoint}");
            Console.WriteLine($"Providers: {string.Join(", ", status.Providers)}");
            Console.WriteLine($"Channels: {(status.Channels.Count == 0 ? "(none)" : string.Join(", ", status.Channels))}");
            Console.WriteLine($"Away Mode: {(status.AwayModeEnabled ? "ON" : "OFF")}");
            Console.WriteLine($"Workspaces: {status.WorkspaceCount} | Sessions: {status.SessionCount} | Active turns: {status.ActiveTurnCount} | Pending decisions: {status.PendingDecisionCount}");

            if (sessions.Count > 0)
            {
                Console.WriteLine("\nSessions:");
                foreach (SessionDto s in sessions.Take(10))
                    Console.WriteLine($"  #{s.ShortId} [{s.Provider}] ({s.Status}) {s.Title} — {s.Cwd}");
            }

            if (pending.Count > 0)
            {
                Console.WriteLine("\nPending Decisions:");
                foreach (PendingDecisionDto d in pending)
                    Console.WriteLine($"  {d.Id} [{d.Kind}] {d.Source} / {d.ToolName} ({d.Cwd})");
            }
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Could not reach PocketPilot runtime at {config.IpcEndpoint}: {ex.Message}");
            return 1;
        }
    }

    private static async Task<int> ResolveApprovalCommandAsync(string[] args, ApprovalDecision decision)
    {
        if (args.Length < 2 || string.IsNullOrWhiteSpace(args[1]))
        {
            Console.Error.WriteLine($"Usage: PocketPilot {(decision == ApprovalDecision.Allow ? "approve" : "deny")} <decision-id>");
            return 2;
        }

        AppConfig config = AppConfig.Load(args);
        await using RuntimeIpcClient client = new(config.IpcEndpoint);
        DecisionResolutionResult result = await client.ResolveApprovalAsync(args[1].Trim(), decision, "CLI");
        Console.WriteLine($"{result.Status}: {result.Message}");
        return result.Status == DecisionResolutionStatus.Resolved ? 0 : 1;
    }

    private static async Task<int> AwayCommandAsync(string[] args)
    {
        AppConfig config = AppConfig.Load(args);
        await using RuntimeIpcClient client = new(config.IpcEndpoint);
        try
        {
            if (args.Length < 2)
            {
                AwaySummaryDto summary = await client.GetAwaySummaryAsync();
                Console.WriteLine($"Away Mode: {(summary.AwayModeEnabled ? "ON" : "OFF")}");
                if (summary.Since is not null)
                    Console.WriteLine($"Since: {summary.Since:O}");
                Console.WriteLine($"Queued summary items: {summary.Items.Count}");
                foreach (AwaySummaryItemDto item in summary.Items)
                    Console.WriteLine($"  [{item.Timestamp:HH:mm:ss}] ({item.Kind}) {item.SessionLabel ?? "-"}: {item.Summary}");
                return 0;
            }

            string arg = args[1].Trim().ToLowerInvariant();
            if (arg is "clear" or "reset")
            {
                AwaySummaryDto cleared = await client.GetAwaySummaryAsync(clear: true);
                Console.WriteLine($"Cleared {cleared.Items.Count} away summary item(s).");
                return 0;
            }

            bool enable = arg is "on" or "true" or "1";
            if (!enable && arg is not ("off" or "false" or "0"))
            {
                Console.Error.WriteLine("Usage: PocketPilot away [on|off|clear]");
                return 2;
            }

            AwayModeStateDto state = await client.SetAwayModeAsync(enable);
            Console.WriteLine($"Away Mode is now {(state.Enabled ? "ON" : "OFF")} ({state.QueuedSummaryCount} queued summary item(s)).");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Could not reach PocketPilot runtime at {config.IpcEndpoint}: {ex.Message}");
            return 1;
        }
    }

    private static int CredentialsCommand(string[] args)
    {
        OsCredentialStore store = new();
        if (args.Length < 2 || args[1].Equals("list", StringComparison.OrdinalIgnoreCase))
        {
            IReadOnlyList<string> keys = store.ListKeys();
            Console.WriteLine($"Credential Store: {store.BackendName}");
            if (keys.Count == 0)
            {
                Console.WriteLine("No credentials stored yet.");
            }
            else
            {
                Console.WriteLine("Configured keys:");
                foreach (string k in keys)
                    Console.WriteLine($"  - {k}");
            }
            return 0;
        }

        string action = args[1].ToLowerInvariant();
        if (action == "set" && args.Length >= 4)
        {
            store.Set(args[2], args[3]);
            Console.WriteLine($"Saved '{args[2].ToUpperInvariant()}' in {store.BackendName}.");
            return 0;
        }

        if (action == "delete" && args.Length >= 3)
        {
            bool removed = store.Delete(args[2]);
            Console.WriteLine(removed
                ? $"Deleted '{args[2].ToUpperInvariant()}' from {store.BackendName}."
                : $"Key '{args[2].ToUpperInvariant()}' was not found.");
            return removed ? 0 : 1;
        }

        Console.Error.WriteLine("Usage: PocketPilot credentials [list | set <KEY> <VALUE> | delete <KEY>]");
        return 2;
    }

    private static async Task<int> PairAsync()
    {
        string? token = AppConfig.GetTelegramToken();
        if (string.IsNullOrWhiteSpace(token))
        {
            Console.Error.WriteLine("TELEGRAM_BOT_TOKEN is missing. Copy .env.example to .env and set it.");
            return 2;
        }

        TelegramClient telegram = new(token);
        TelegramUser me = await telegram.GetMeAsync();
        Console.WriteLine($"Bot: @{me.Username}");
        Console.WriteLine("Send any message to the bot from your phone now (for example: /start).");
        Console.WriteLine("Waiting up to 2 minutes...");

        using CancellationTokenSource cts = new(TimeSpan.FromMinutes(2));
        long offset = 0;
        try
        {
            while (!cts.IsCancellationRequested)
            {
                IReadOnlyList<TelegramUpdate> updates = await telegram.GetUpdatesAsync(offset, 20, cts.Token);
                foreach (TelegramUpdate update in updates)
                {
                    offset = Math.Max(offset, update.UpdateId + 1);
                    TelegramMessage? message = update.Message;
                    if (message?.From is null) continue;
                    Console.WriteLine();
                    Console.WriteLine($"TELEGRAM_ALLOWED_CHAT_ID={message.Chat.Id}");
                    Console.WriteLine($"TELEGRAM_ALLOWED_USER_ID={message.From.Id}");
                    return 0;
                }
            }
        }
        catch (OperationCanceledException)
        {
        }

        Console.Error.WriteLine("No message received. Send a DM to the bot, then run pair again.");
        return 1;
    }
}
