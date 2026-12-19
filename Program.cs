using PocketPilot.Approvals;
using PocketPilot.Bot;
using PocketPilot.Claude;
using PocketPilot.Codex;
using PocketPilot.Handoff;
using PocketPilot.State;
using PocketPilot.Telegram;

namespace PocketPilot;

/// <summary>Entry point for the bot, hook shim and pairing helper.</summary>
public static class Program
{
    /// <summary>Dispatches to hook, pair or the long-running bot.</summary>
    public static async Task<int> Main(string[] args)
    {
        try
        {
            if (args.Length > 0 && args[0] == "hook")
                return await HookCommand.RunAsync();
            if (args.Length > 0 && args[0] == "handoff")
                return await HandoffCommand.RunAsync(args);
            if (args.Length > 0 && args[0] == "reset-tty")
                return TerminalReset.RunHelper(args);
            if (args.Length > 0 && args[0] == "pair")
                return await PairAsync();

            AppConfig config = AppConfig.Load(args);
            TelegramClient telegram = new TelegramClient(config.TelegramBotToken, config.TelegramApiBase);
            ApprovalBroker broker = new ApprovalBroker(
                telegram, config.TelegramChatId, config.TelegramUserId, config.ApprovalTimeoutSec);

            using CancellationTokenSource cts = new CancellationTokenSource();
            Console.CancelKeyPress += (_, e) =>
            {
                e.Cancel = true;
                cts.Cancel();
            };

            SessionStore store = new SessionStore(config.DataDir);
            string settingsPath = ClaudeSettings.Write(config, config.DataDir);
            ClaudeEngine claude = new ClaudeEngine(config, settingsPath);
            CodexEngine codex = new CodexEngine(config, broker);
            AgentBot bot = new AgentBot(config, telegram, broker, store, claude, codex);

            string? slashCommand = SlashCommand.EnsureInstalled(config);
            string? codexSkill = CodexSkill.EnsureInstalled(config);
            WebApplication server = await ApprovalServer.StartAsync(config, broker, bot.AcceptPcHandoffAsync, cts.Token);

            Log.Info($"Approval server listening on {config.ApprovalHost}");
            if (slashCommand is not null)
                Log.Info($"Installed Claude slash command /to-telegram at {slashCommand}");
            if (codexSkill is not null)
                Log.Info($"Installed Codex skill to-telegram at {codexSkill}");

            try
            {
                await bot.RunAsync(cts.Token);
            }
            finally
            {
                broker.CancelAll("Bot stopped");
                await codex.DisposeAsync();
                await server.StopAsync(CancellationToken.None);
                await server.DisposeAsync();
            }
            return 0;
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

    /// <summary>Waits for a Telegram message and prints the chat and user ids.</summary>
    private static async Task<int> PairAsync()
    {
        string? token = AppConfig.GetToken();
        if (string.IsNullOrWhiteSpace(token))
        {
            Console.Error.WriteLine("TELEGRAM_BOT_TOKEN is missing. Copy .env.example to .env and set it.");
            return 2;
        }

        TelegramClient telegram = new TelegramClient(token);
        TelegramUser me = await telegram.GetMeAsync();
        Console.WriteLine($"Bot: @{me.Username}");
        Console.WriteLine("Send any message to the bot from your phone now (for example: /start).");
        Console.WriteLine("Waiting up to 2 minutes...");

        using CancellationTokenSource cts = new CancellationTokenSource(TimeSpan.FromMinutes(2));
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
            // timed out
        }

        Console.Error.WriteLine("No message received. Send a DM to the bot, then run pair again.");
        return 1;
    }
}
