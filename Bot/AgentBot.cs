using System.Diagnostics;
using System.Security.Cryptography;
using PocketPilot.Approvals;
using PocketPilot.Claude;
using PocketPilot.Codex;
using PocketPilot.Handoff;
using PocketPilot.State;
using PocketPilot.Telegram;

namespace PocketPilot.Bot;

/// <summary>Telegram bot that manages sessions, prompts and approvals.</summary>
public sealed class AgentBot(
    AppConfig config,
    TelegramClient telegram,
    ApprovalBroker broker,
    SessionStore store,
    ClaudeEngine claude,
    CodexEngine codex)
{
    private const string ButtonNew = "🆕 New";
    private const string ButtonSessions = "📂 Sessions";
    private const string ButtonAttach = "🔗 Attach";
    private const string ButtonStatus = "📊 Status";
    private const string ButtonStop = "⏹ Stop";
    private const string ButtonPc = "💻 PC";
    private const string ButtonHelp = "❓ Help";

    private sealed record NewChoice(string Engine, string Path, DateTimeOffset CreatedAt);

    private readonly Dictionary<string, SessionRuntime> _runtimes = new();
    private readonly Dictionary<string, NewChoice> _newChoices = new();
    private readonly object _choicesLock = new();
    private long _offset;

    /// <summary>Polls Telegram and dispatches updates until stopped.</summary>
    public async Task RunAsync(CancellationToken ct)
    {
        TelegramUser me = await telegram.GetMeAsync(ct);
        await telegram.DeleteWebhookAsync(ct);
        Log.Info($"Connected to Telegram as @{me.Username}. Waiting for messages.");

        TimeSpan backoff = TimeSpan.FromSeconds(1);
        while (!ct.IsCancellationRequested)
        {
            try
            {
                IReadOnlyList<TelegramUpdate> updates = await telegram.GetUpdatesAsync(_offset, 25, ct);
                backoff = TimeSpan.FromSeconds(1);
                foreach (TelegramUpdate update in updates)
                {
                    _offset = Math.Max(_offset, update.UpdateId + 1);
                    try
                    {
                        await HandleUpdateAsync(update, ct);
                    }
                    catch (Exception ex)
                    {
                        Log.Error($"Update {update.UpdateId} failed: {ex.Message}");
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                Log.Error($"Telegram polling failed: {ex.Message}");
                try { await Task.Delay(backoff, ct); } catch (OperationCanceledException) { break; }
                backoff = TimeSpan.FromSeconds(Math.Min(30, backoff.TotalSeconds * 2));
            }
        }
    }

    /// <summary>Routes a callback or message update.</summary>
    private async Task HandleUpdateAsync(TelegramUpdate update, CancellationToken ct)
    {
        if (update.CallbackQuery is { } query)
        {
            if (query.Data is { } data && (data.StartsWith("a:") || data.StartsWith("d:") ||
                data.StartsWith("q:") || data.StartsWith("qd:") || data.StartsWith("qs:") || data.StartsWith("qt:")))
                await broker.HandleCallbackAsync(query);
            else
                await HandleUiCallbackAsync(query, ct);
            return;
        }
        if (update.Message is not null)
            await HandleMessageAsync(update.Message, ct);
    }

    /// <summary>Handles a text, image, or menu button message.</summary>
    private async Task HandleMessageAsync(TelegramMessage message, CancellationToken ct)
    {
        if (message.From is null) return;
        string chatId = message.Chat.Id.ToString();
        string userId = message.From.Id.ToString();
        if (chatId != config.TelegramChatId || userId != config.TelegramUserId)
        {
            Log.Debug($"Ignored message from chat {chatId} user {userId}");
            return;
        }

        (ImageSource? imageSource, string? imageError) = ImageInput.Describe(message);
        if (imageError is not null)
        {
            await telegram.SendMessageAsync(chatId, imageError, ct: ct);
            return;
        }

        string? text = message.Text?.Trim();
        if (imageSource is not null)
        {
            string caption = message.Caption?.Trim() ?? "";
            if (await TryHandleImageAsync(chatId, imageSource, caption, ct)) return;
            return;
        }
        if (string.IsNullOrEmpty(text)) return;

        if (broker.TryHandleTextInput(message)) return;

        if (await TryHandleMainButtonAsync(chatId, text, ct)) return;

        if (text.StartsWith('/'))
        {
            await HandleCommandAsync(chatId, text, ct);
            return;
        }

        ChatState chat = store.ForChat(chatId);
        if (chat.ActiveId is null || chat.Sessions.All(s => s.Id != chat.ActiveId))
        {
            await telegram.SendMessageAsync(chatId,
                "No active session. Tap New to start one or Attach to resume a saved session.",
                replyMarkup: MainKeyboard(), ct: ct);
            return;
        }

        SessionRuntime runtime = GetRuntime(chatId, chat.Sessions.First(s => s.Id == chat.ActiveId));
        bool busy;
        lock (runtime.Sync) busy = runtime.Busy;
        if (busy)
        {
            await telegram.SendMessageAsync(chatId,
                "Still working on the previous message. Wait for it to finish or tap Stop.", ct: ct);
            return;
        }

        _ = Task.Run(() => RunTurnAsync(chatId, runtime, text, announce: false));
    }

    /// <summary>Downloads an image attachment and starts a turn with it. Returns false when no turn was started.</summary>
    private async Task<bool> TryHandleImageAsync(string chatId, ImageSource source, string caption, CancellationToken ct)
    {
        ChatState chat = store.ForChat(chatId);
        if (chat.ActiveId is null || chat.Sessions.All(s => s.Id != chat.ActiveId))
        {
            await telegram.SendMessageAsync(chatId,
                "No active session. Tap New to start one or Attach to resume a saved session, then resend the image.",
                replyMarkup: MainKeyboard(), ct: ct);
            return false;
        }

        SessionRuntime runtime = GetRuntime(chatId, chat.Sessions.First(s => s.Id == chat.ActiveId));
        bool busy;
        lock (runtime.Sync) busy = runtime.Busy;
        if (busy)
        {
            await telegram.SendMessageAsync(chatId,
                "Still working on the previous message. Wait for it to finish or tap Stop.", ct: ct);
            return false;
        }

        ImageAttachment attachment;
        try
        {
            attachment = await ImageInput.DownloadAsync(telegram, source, config.DataDir, ct);
        }
        catch (Exception ex)
        {
            Log.Error($"Image download failed: {ex.Message}");
            await telegram.SendMessageAsync(chatId, $"Could not download the image: {ex.Message}", ct: ct);
            return false;
        }

        string prompt = string.IsNullOrWhiteSpace(caption) ? ImageInput.DefaultPrompt : caption;
        _ = Task.Run(() => RunTurnAsync(chatId, runtime, prompt, announce: false, attachment));
        return true;
    }

    /// <summary>Runs the action for a main keyboard button.</summary>
    private async Task<bool> TryHandleMainButtonAsync(string chatId, string text, CancellationToken ct)
    {
        switch (text)
        {
            case ButtonNew:
                await ShowNewEnginePickerAsync(chatId, ct);
                return true;
            case ButtonSessions:
                await ListSessionsAsync(chatId, ct);
                return true;
            case ButtonAttach:
                await ListAttachableAsync(chatId, ct);
                return true;
            case ButtonStatus:
                await StatusAsync(chatId, ct);
                return true;
            case ButtonStop:
                await StopAsync(chatId, "", ct);
                return true;
            case ButtonPc:
                await MoveToPcAsync(chatId, ct);
                return true;
            case ButtonHelp:
                await SendHelpAsync(chatId, ct);
                return true;
            default:
                return false;
        }
    }

    /// <summary>Handles slash commands.</summary>
    private async Task HandleCommandAsync(string chatId, string text, CancellationToken ct)
    {
        int space = text.IndexOf(' ');
        string command = (space < 0 ? text : text[..space]).Split('@')[0].ToLowerInvariant();
        string rest = space < 0 ? "" : text[(space + 1)..].Trim();

        switch (command)
        {
            case "/start":
            case "/help":
                await SendHelpAsync(chatId, ct);
                return;

            case "/menu":
                await telegram.SendMessageAsync(chatId, "Menu is ready. Tap a button below.",
                    replyMarkup: MainKeyboard(), ct: ct);
                return;

            case "/new":
                await NewSessionAsync(chatId, rest, ct);
                return;

            case "/attach":
            case "/resume":
                await AttachAsync(chatId, rest, ct);
                return;

            case "/sessions":
                await ListSessionsAsync(chatId, ct);
                return;

            case "/use":
                await UseSessionAsync(chatId, rest, ct);
                return;

            case "/status":
                await StatusAsync(chatId, ct);
                return;

            case "/stop":
                await StopAsync(chatId, rest, ct);
                return;

            case "/pc":
            case "/desktop":
                await MoveToPcAsync(chatId, ct);
                return;

            default:
                await telegram.SendMessageAsync(chatId, "Unknown command. Tap Help for the list.", ct: ct);
                return;
        }
    }

    /// <summary>Sends help with the main keyboard.</summary>
    private async Task SendHelpAsync(string chatId, CancellationToken ct)
    {
        await telegram.SendMessageAsync(chatId, HelpText(), replyMarkup: MainKeyboard(), ct: ct);
    }

    /// <summary>Shows Claude and Codex buttons.</summary>
    private async Task ShowNewEnginePickerAsync(string chatId, CancellationToken ct)
    {
        object markup = InlineKeyboard(new[]
        {
            new[] { ("Claude", "new:claude"), ("Codex", "new:codex") },
        });
        await telegram.SendMessageAsync(chatId, "Which agent should the new session use?",
            replyMarkup: markup, ct: ct);
    }

    /// <summary>Shows project folder buttons for a new session.</summary>
    private async Task ShowProjectPickerAsync(string chatId, long messageId, string engine, CancellationToken ct)
    {
        List<string> dirs = ProjectDirectories();
        if (dirs.Count == 0)
        {
            await telegram.EditMessageTextAsync(chatId, messageId,
                "No project folders were found under ALLOWED_ROOTS. Use /new <engine> <path> instead.", ct: ct);
            return;
        }

        List<(string Text, string Data)[]> rows = new List<(string Text, string Data)[]>();
        lock (_choicesLock)
        {
            PruneChoices();
            foreach (string dir in dirs)
            {
                string token = NewChoiceToken();
                _newChoices[token] = new NewChoice(engine, dir, DateTimeOffset.UtcNow);
                rows.Add(new[] { ($"📁 {ShortName(Path.GetFileName(dir), 40)}", $"newp:{token}") });
            }
        }

        string text = $"Choose a project for {engine}:" +
                   (dirs.Count >= 20 ? "\nShowing the first 20; use /new <engine> <path> for another." : "");
        await telegram.EditMessageTextAsync(chatId, messageId, text,
            replyMarkup: InlineKeyboard(rows.ToArray()), ct: ct);
    }

    /// <summary>Lists allowed project folders for the picker.</summary>
    private List<string> ProjectDirectories()
    {
        List<string> list = new List<string>();
        foreach (string root in config.AllowedRoots)
        {
            if (!Directory.Exists(root)) continue;
            try
            {
                foreach (string? dir in Directory.EnumerateDirectories(root).OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase))
                {
                    list.Add(Path.GetFullPath(dir));
                    if (list.Count >= 20) return list;
                }
            }
            catch (Exception ex)
            {
                Log.Debug($"Could not list {root}: {ex.Message}");
            }
        }
        if (list.Count == 0)
            list.AddRange(config.AllowedRoots.Where(Directory.Exists));
        return list;
    }

    /// <summary>Starts a new session from a command.</summary>
    private async Task NewSessionAsync(string chatId, string rest, CancellationToken ct)
    {
        string[] parts = rest.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length < 1)
        {
            await ShowNewEnginePickerAsync(chatId, ct);
            return;
        }

        string engine = parts[0].ToLowerInvariant();
        if (engine is not ("claude" or "codex"))
        {
            await telegram.SendMessageAsync(chatId, "Engine must be claude or codex.", ct: ct);
            return;
        }
        if (parts.Length < 2)
        {
            await ShowProjectPickerForEngineAsync(chatId, engine, ct);
            return;
        }

        string cwd;
        try
        {
            cwd = config.ResolveProjectPath(parts[1]);
        }
        catch (ConfigException ex)
        {
            await telegram.SendMessageAsync(chatId, ex.Message, ct: ct);
            return;
        }

        SessionRecord record = CreateSessionRecord(chatId, engine, cwd);
        await telegram.SendMessageAsync(chatId,
            $"Started {engine} session #{record.Id} in {cwd}\nIt is now active. Send a message to begin.", ct: ct);
    }

    /// <summary>Shows project buttons for a chosen engine.</summary>
    private async Task ShowProjectPickerForEngineAsync(string chatId, string engine, CancellationToken ct)
    {
        List<string> dirs = ProjectDirectories();
        if (dirs.Count == 0)
        {
            await telegram.SendMessageAsync(chatId,
                $"Usage: /new {engine} <project-path>", ct: ct);
            return;
        }

        List<(string Text, string Data)[]> rows = new List<(string Text, string Data)[]>();
        lock (_choicesLock)
        {
            PruneChoices();
            foreach (string dir in dirs)
            {
                string token = NewChoiceToken();
                _newChoices[token] = new NewChoice(engine, dir, DateTimeOffset.UtcNow);
                rows.Add(new[] { ($"📁 {ShortName(Path.GetFileName(dir), 40)}", $"newp:{token}") });
            }
        }

        await telegram.SendMessageAsync(chatId, $"Choose a project for {engine}:",
            replyMarkup: InlineKeyboard(rows.ToArray()), ct: ct);
    }

    /// <summary>Creates a session from a project button.</summary>
    private async Task HandleNewChoiceAsync(string chatId, string token, long messageId, CancellationToken ct)
    {
        NewChoice? choice;
        lock (_choicesLock)
        {
            if (_newChoices.TryGetValue(token, out choice))
                _newChoices.Remove(token);
        }

        if (choice is null)
        {
            await telegram.EditMessageTextAsync(chatId, messageId,
                "That choice expired. Tap New to try again.", ct: ct);
            return;
        }

        await telegram.EditMessageTextAsync(chatId, messageId,
            $"Starting {choice.Engine} in {choice.Path}...", ct: ct);
        SessionRecord record = CreateSessionRecord(chatId, choice.Engine, choice.Path);
        await telegram.SendMessageAsync(chatId,
            $"Started {choice.Engine} session #{record.Id} in {choice.Path}\nIt is now active. Send a message to begin.", ct: ct);
    }

    /// <summary>Lists or attaches saved sessions from a command.</summary>
    private async Task AttachAsync(string chatId, string rest, CancellationToken ct)
    {
        string[] args = rest.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (args.Length == 0)
        {
            await ListAttachableAsync(chatId, ct);
            return;
        }

        string? requestedEngine = null;
        string id;
        if (args.Length >= 2 && args[0] is "claude" or "codex")
        {
            requestedEngine = args[0];
            id = args[1];
        }
        else
        {
            id = args[0];
        }
        id = id.TrimStart('#');

        await AttachByIdAsync(chatId, requestedEngine, id, ct);
    }

    /// <summary>Attaches one saved Claude or Codex session.</summary>
    private async Task AttachByIdAsync(string chatId, string? requestedEngine, string id, CancellationToken ct)
    {
        ClaudeSessionInfo? claudeInfo = null;
        CodexThreadInfo? codexInfo = null;

        if (requestedEngine is null or "claude")
            claudeInfo = ClaudeHistory.Find(id, config);

        if (claudeInfo is null && (requestedEngine is null or "codex"))
        {
            try
            {
                codexInfo = await codex.ReadThreadAsync(id, ct);
            }
            catch (Exception ex)
            {
                Log.Debug($"Codex attach lookup failed: {ex.Message}");
                if (requestedEngine == "codex")
                {
                    await telegram.SendMessageAsync(chatId,
                        $"Could not look up Codex session: {ex.Message}", ct: ct);
                    return;
                }
            }
        }

        if (claudeInfo is null && codexInfo is null)
        {
            await telegram.SendMessageAsync(chatId,
                "No saved session with that id was found under ALLOWED_ROOTS.\n" +
                "Tap Attach to list recent sessions.", ct: ct);
            return;
        }

        string engine = claudeInfo is not null ? "claude" : "codex";
        string cwd = claudeInfo?.Cwd ?? codexInfo!.Cwd;
        string preview = claudeInfo?.Preview ?? codexInfo!.Title;
        string threadId = claudeInfo?.Id ?? codexInfo!.Id;

        if (!Directory.Exists(cwd))
        {
            await telegram.SendMessageAsync(chatId, $"The saved project folder no longer exists: {cwd}", ct: ct);
            return;
        }

        ChatState chat = store.ForChat(chatId);
        SessionRecord? existing = chat.Sessions.FirstOrDefault(s =>
            s.Engine == engine && s.EngineSessionId == threadId);
        if (existing is not null)
        {
            chat.ActiveId = existing.Id;
            store.Save();
            await telegram.SendMessageAsync(chatId,
                $"Session #{existing.Id} is already attached and is now active.", ct: ct);
            return;
        }

        SessionRecord record = CreateSessionRecord(chatId, engine, cwd, threadId,
            preview.Length > 60 ? preview[..60] : preview);

        await telegram.SendMessageAsync(chatId,
            $"Attached {engine} session #{record.Id} in {cwd}\n" +
            $"Saved conversation: {threadId}\n" +
            $"Last topic: {preview}\n\n" +
            "It is now active. Send a message to continue it.", ct: ct);
    }

    /// <summary>Shows recent saved sessions as buttons.</summary>
    private async Task ListAttachableAsync(string chatId, CancellationToken ct)
    {
        IReadOnlyList<ClaudeSessionInfo> claudeSessions = ClaudeHistory.List(config, 10);
        IReadOnlyList<CodexThreadInfo> codexThreads = [];
        try
        {
            codexThreads = await codex.ListThreadsAsync(10, ct);
        }
        catch (Exception ex)
        {
            Log.Debug($"Codex thread list failed: {ex.Message}");
        }

        if (claudeSessions.Count == 0 && codexThreads.Count == 0)
        {
            await telegram.SendMessageAsync(chatId,
                "No saved sessions found under ALLOWED_ROOTS.", ct: ct);
            return;
        }

        List<(string Text, string Data)[]> rows = new List<(string Text, string Data)[]>();
        foreach (ClaudeSessionInfo s in claudeSessions)
            rows.Add(new[] { ($"Claude · {ShortName(Path.GetFileName(s.Cwd), 18)} · {ShortName(s.Preview, 28)}", $"att:claude:{s.Id}") });
        foreach (CodexThreadInfo t in codexThreads)
            rows.Add(new[] { ($"Codex · {ShortName(Path.GetFileName(t.Cwd), 18)} · {ShortName(t.Title, 28)}", $"att:codex:{t.Id}") });

        await telegram.SendMessageAsync(chatId,
            "Recent saved sessions. Tap one to attach:",
            replyMarkup: InlineKeyboard(rows.ToArray()), ct: ct);
    }

    /// <summary>Shows bot sessions as buttons.</summary>
    private async Task ListSessionsAsync(string chatId, CancellationToken ct)
    {
        ChatState chat = store.ForChat(chatId);
        if (chat.Sessions.Count == 0)
        {
            await telegram.SendMessageAsync(chatId, "No sessions yet. Tap New to start one.",
                replyMarkup: MainKeyboard(), ct: ct);
            return;
        }

        List<(string Text, string Data)[]> rows = new List<(string Text, string Data)[]>();
        foreach (SessionRecord? s in chat.Sessions.OrderByDescending(s => s.CreatedAt).Take(15))
        {
            string active = s.Id == chat.ActiveId ? "✓ " : "";
            string busy = GetRuntime(chatId, s).Busy ? " · working" : "";
            rows.Add(new[] { ($"{active}#{s.Id} {s.Engine} · {ShortName(s.Title, 30)}{busy}", $"use:{s.Id}") });
        }

        await telegram.SendMessageAsync(chatId,
            "Sessions. Tap one to make it active:",
            replyMarkup: InlineKeyboard(rows.ToArray()), ct: ct);
    }

    /// <summary>Switches the active session from a command.</summary>
    private async Task UseSessionAsync(string chatId, string rest, CancellationToken ct)
    {
        string id = rest.Trim().TrimStart('#');
        string? message = SetActiveSession(chatId, id);
        await telegram.SendMessageAsync(chatId, message ?? "No session with that id.", ct: ct);
    }

    /// <summary>Makes a session active for a chat.</summary>
    private string? SetActiveSession(string chatId, string id)
    {
        ChatState chat = store.ForChat(chatId);
        SessionRecord? match = chat.Sessions.FirstOrDefault(s => string.Equals(s.Id, id, StringComparison.OrdinalIgnoreCase));
        if (match is null) return null;
        chat.ActiveId = match.Id;
        store.Save();
        return $"Active session is now #{match.Id} ({match.Engine}, {match.Cwd}).";
    }

    /// <summary>Shows the active session status.</summary>
    private async Task StatusAsync(string chatId, CancellationToken ct)
    {
        ChatState chat = store.ForChat(chatId);
        SessionRecord? record = chat.Sessions.FirstOrDefault(s => s.Id == chat.ActiveId);
        if (record is null)
        {
            await telegram.SendMessageAsync(chatId, "No active session.",
                replyMarkup: MainKeyboard(), ct: ct);
            return;
        }
        SessionRuntime runtime = GetRuntime(chatId, record);
        string[] lines = new[]
        {
            $"Session #{record.Id}",
            $"Engine: {record.Engine}",
            $"Project: {record.Cwd}",
            $"State: {(runtime.Busy ? "working" : "idle")}",
            $"Engine session: {record.EngineSessionId ?? "(not started)"}",
        };
        await telegram.SendMessageAsync(chatId, string.Join('\n', lines), ct: ct);
    }

    /// <summary>Stops the active or named session's current turn.</summary>
    private async Task StopAsync(string chatId, string rest, CancellationToken ct)
    {
        ChatState chat = store.ForChat(chatId);
        SessionRecord? record = ResolveSession(chat, rest);
        if (record is null)
        {
            await telegram.SendMessageAsync(chatId, "No active session.", ct: ct);
            return;
        }
        SessionRuntime runtime = GetRuntime(chatId, record);
        if (!runtime.Busy)
        {
            await telegram.SendMessageAsync(chatId, "Nothing is running.", ct: ct);
            return;
        }

        try
        {
            await StopTurnAsync(runtime);
            await telegram.SendMessageAsync(chatId, "Stopping...", ct: ct);
        }
        catch (Exception ex)
        {
            await telegram.SendMessageAsync(chatId, $"Could not stop: {ex.Message}", ct: ct);
        }
    }

    /// <summary>Stops a running turn and waits briefly for it to finish.</summary>
    private async Task StopTurnAsync(SessionRuntime runtime, int timeoutMs = 15000)
    {
        lock (runtime.Sync)
        {
            if (!runtime.Busy) return;
            runtime.StopRequested = true;
        }

        if (runtime.Record.Engine == "claude")
        {
            Process? process = runtime.ClaudeProcess;
            try
            {
                if (process is not null && !process.HasExited)
                    process.Kill(entireProcessTree: true);
            }
            catch (Exception ex)
            {
                Log.Debug($"stop claude: {ex.Message}");
            }
        }
        else
        {
            await codex.InterruptAsync(runtime);
        }

        DateTime deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < deadline)
        {
            lock (runtime.Sync)
            {
                if (!runtime.Busy) return;
            }
            await Task.Delay(200);
        }
    }

    /// <summary>Resolves the active session or the one given by short id.</summary>
    private static SessionRecord? ResolveSession(ChatState chat, string rest)
    {
        string id = rest.Trim().TrimStart('#');
        if (id.Length == 0)
            return chat.Sessions.FirstOrDefault(s => s.Id == chat.ActiveId);
        return chat.Sessions.FirstOrDefault(s => string.Equals(s.Id, id, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Stops the active session in Telegram and opens it in a PC terminal.</summary>
    private async Task MoveToPcAsync(string chatId, CancellationToken ct)
    {
        ChatState chat = store.ForChat(chatId);
        SessionRecord? record = chat.Sessions.FirstOrDefault(s => s.Id == chat.ActiveId);
        if (record is null)
        {
            await telegram.SendMessageAsync(chatId, "No active session.", ct: ct);
            return;
        }
        if (record.Engine is not ("claude" or "codex"))
        {
            await telegram.SendMessageAsync(chatId, "Moving a session to the PC is only supported for Claude and Codex sessions.", ct: ct);
            return;
        }
        if (string.IsNullOrWhiteSpace(record.EngineSessionId))
        {
            await telegram.SendMessageAsync(chatId, "This session has no saved conversation yet. Send a message first.", ct: ct);
            return;
        }

        SessionRuntime runtime = GetRuntime(chatId, record);
        await StopTurnAsync(runtime);

        string? error = record.Engine == "codex"
            ? TerminalLauncher.LaunchCodex(record.Cwd, config.CodexBin, record.EngineSessionId)
            : TerminalLauncher.Launch(record.Cwd, config.ClaudeBin, record.EngineSessionId);
        if (error is not null)
        {
            await telegram.SendMessageAsync(chatId, $"Could not open a terminal on the PC: {error}", ct: ct);
            return;
        }

        string engineSessionId = record.EngineSessionId;
        chat.Sessions.Remove(record);
        if (chat.ActiveId == record.Id) chat.ActiveId = null;
        store.Save();
        lock (_runtimes) _runtimes.Remove(chatId + ":" + record.Id);

        await telegram.SendMessageAsync(chatId,
            $"Opened session #{record.Id} in a terminal on the PC.\n" +
            $"Project: {record.Cwd}\n" +
            $"Conversation: {engineSessionId}\n\n" +
            "It was removed from Telegram. To bring it back, use /attach " + engineSessionId, ct: ct);
    }

    /// <summary>Hands a PC Claude or Codex session to Telegram and starts it with the seed message.</summary>
    public async Task<HandoffResult> AcceptPcHandoffAsync(HandoffRequest request)
    {
        string sessionId = request.SessionId.Trim();
        string engine = string.Equals(request.Engine, "codex", StringComparison.OrdinalIgnoreCase) ? "codex" : "claude";
        if (!ClaudeHistory.IsValidId(sessionId))
            return new HandoffResult(false, "Invalid session id.");
        if (!config.IsPathAllowed(request.Cwd) || !Directory.Exists(request.Cwd))
            return new HandoffResult(false, "The project folder is outside ALLOWED_ROOTS or does not exist.");
        if (request.Pid <= 0 || !IsRunningProcess(request.Pid))
            return new HandoffResult(false, $"The PC {engine} process is not running.");

        string chatId = config.TelegramChatId;
        ChatState chat = store.ForChat(chatId);
        string preview;
        if (engine == "codex")
        {
            CodexThreadInfo? info = await codex.ReadThreadAsync(sessionId);
            if (info is null)
                return new HandoffResult(false, "No saved Codex thread with that id was found.");
            if (!config.IsPathAllowed(info.Cwd) || !Directory.Exists(info.Cwd))
                return new HandoffResult(false, "The Codex thread folder is outside ALLOWED_ROOTS or does not exist.");
            preview = info.Title;
        }
        else
        {
            preview = ClaudeHistory.Find(sessionId, config)?.Preview ?? "";
        }
        string title = preview.Length > 60 ? preview[..60] : preview;
        if (title.Length == 0) title = Path.GetFileName(request.Cwd.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));

        SessionRecord? record = chat.Sessions.FirstOrDefault(s =>
            s.Engine == engine && s.EngineSessionId == sessionId);
        if (record is null)
        {
            record = CreateSessionRecord(chatId, engine, request.Cwd, sessionId, title);
        }
        else
        {
            record.Cwd = request.Cwd;
            chat.ActiveId = record.Id;
            store.Save();
        }

        SessionRuntime runtime = GetRuntime(chatId, record);
        await StopTurnAsync(runtime);

        // Close the PC agent process and restore the terminal before the bot resumes the conversation.
        TerminalReset.CloseProcess(request.Pid);

        _ = Task.Run(() => RunTurnAsync(chatId, runtime, config.HandoffSeedMessage, announce: true));
        return new HandoffResult(true, "Continuing in Telegram.");
    }

    /// <summary>Checks that a process id exists.</summary>
    private static bool IsRunningProcess(int pid)
    {
        try
        {
            using Process process = Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>Runs one prompt turn and streams it to Telegram.</summary>
    private async Task RunTurnAsync(
        string chatId, SessionRuntime runtime, string prompt, bool announce, ImageAttachment? image = null)
    {
        lock (runtime.Sync)
        {
            if (runtime.Busy) { ImageInput.Cleanup(image); return; }
            runtime.Busy = true;
            runtime.StopRequested = false;
        }

        TelegramStreamer streamer = new TelegramStreamer(telegram, chatId);
        ActivityFeed activity = new ActivityFeed(telegram, chatId);
        if (announce)
            streamer.Append($"Continuing from PC: {prompt}\n\n");
        if (image is not null)
            activity.Add($"🖼 image: {ShortName(image.FileName, 60)} · {image.SizeLabel}");

        try
        {
            if (runtime.Record.Engine == "claude")
                await claude.SendAsync(runtime, prompt, streamer, activity, image, CancellationToken.None);
            else
                await codex.SendAsync(runtime, prompt, streamer, activity, image, CancellationToken.None);
        }
        catch (Exception ex)
        {
            streamer.Append($"Error: {ex.Message}");
            lock (runtime.Sync) runtime.Busy = false;
            await activity.FinishAsync();
            await streamer.FinishAsync();
        }
        finally
        {
            ImageInput.Cleanup(image);
        }
    }

    /// <summary>Handles inline button presses for menus.</summary>
    private async Task HandleUiCallbackAsync(TelegramCallbackQuery query, CancellationToken ct)
    {
        if (query.From is null || query.Message is null)
            return;

        string chatId = query.Message.Chat.Id.ToString();
        string userId = query.From.Id.ToString();
        if (chatId != config.TelegramChatId || userId != config.TelegramUserId)
        {
            await telegram.AnswerCallbackQueryAsync(query.Id, "Not allowed");
            return;
        }

        string data = query.Data ?? "";
        long messageId = query.Message.MessageId;

        if (data.StartsWith("new:"))
        {
            string engine = data[4..];
            if (engine is not ("claude" or "codex"))
            {
                await telegram.AnswerCallbackQueryAsync(query.Id, "Unknown engine");
                return;
            }
            await telegram.AnswerCallbackQueryAsync(query.Id);
            await ShowProjectPickerAsync(chatId, messageId, engine, ct);
            return;
        }

        if (data.StartsWith("newp:"))
        {
            await telegram.AnswerCallbackQueryAsync(query.Id);
            await HandleNewChoiceAsync(chatId, data[5..], messageId, ct);
            return;
        }

        if (data.StartsWith("att:"))
        {
            string[] parts = data.Split(':', 3);
            if (parts.Length != 3)
            {
                await telegram.AnswerCallbackQueryAsync(query.Id, "Bad attach action");
                return;
            }
            await telegram.AnswerCallbackQueryAsync(query.Id, "Attaching...");
            await telegram.EditMessageTextAsync(chatId, messageId, "Attaching...", ct: ct);
            await AttachByIdAsync(chatId, parts[1], parts[2], ct);
            return;
        }

        if (data.StartsWith("use:"))
        {
            string? message = SetActiveSession(chatId, data[4..]);
            await telegram.AnswerCallbackQueryAsync(query.Id, message is null ? "Not found" : "Switched");
            if (message is not null)
                await telegram.EditMessageTextAsync(chatId, messageId, message, ct: ct);
            return;
        }

        await telegram.AnswerCallbackQueryAsync(query.Id, "Unknown action");
    }

    /// <summary>Adds a session to the chat and makes it active.</summary>
    private SessionRecord CreateSessionRecord(
        string chatId, string engine, string cwd, string? engineSessionId = null, string? title = null)
    {
        ChatState chat = store.ForChat(chatId);
        string id = NewSessionId(chat);
        SessionRecord record = new SessionRecord
        {
            Id = id,
            Engine = engine,
            Cwd = cwd,
            EngineSessionId = engineSessionId,
            Title = title ?? Path.GetFileName(cwd.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)),
            CreatedAt = DateTimeOffset.UtcNow,
        };
        chat.Sessions.Add(record);
        chat.ActiveId = id;
        GetRuntime(chatId, record);
        store.Save();
        return record;
    }

    /// <summary>Returns or creates the live runtime for a session.</summary>
    private SessionRuntime GetRuntime(string chatId, SessionRecord record)
    {
        string key = chatId + ":" + record.Id;
        lock (_runtimes)
        {
            if (_runtimes.TryGetValue(key, out SessionRuntime? existing)) return existing;
            SessionRuntime runtime = new SessionRuntime(record, store.Save);
            _runtimes[key] = runtime;
            return runtime;
        }
    }

    /// <summary>Removes expired project picker choices.</summary>
    private void PruneChoices()
    {
        DateTimeOffset cutoff = DateTimeOffset.UtcNow.AddHours(-1);
        foreach (string? key in _newChoices.Where(p => p.Value.CreatedAt < cutoff).Select(p => p.Key).ToList())
            _newChoices.Remove(key);
    }

    /// <summary>Creates a random project choice token.</summary>
    private static string NewChoiceToken()
    {
        Span<byte> bytes = stackalloc byte[4];
        RandomNumberGenerator.Fill(bytes);
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    /// <summary>Creates a unique short session id.</summary>
    private static string NewSessionId(ChatState chat)
    {
        while (true)
        {
            Span<byte> bytes = stackalloc byte[3];
            RandomNumberGenerator.Fill(bytes);
            string id = Convert.ToHexString(bytes).ToLowerInvariant();
            if (chat.Sessions.All(s => s.Id != id)) return id;
        }
    }

    /// <summary>Truncates a label for a button.</summary>
    private static string ShortName(string text, int max)
        => text.Length <= max ? text : text[..max] + "...";

    /// <summary>Builds an inline keyboard payload.</summary>
    private static object InlineKeyboard(params (string Text, string Data)[][] rows)
        => new
        {
            inline_keyboard = rows
                .Select(r => r.Select(b => new { text = b.Text, callback_data = b.Data }).ToArray())
                .ToArray(),
        };

    /// <summary>Builds the persistent main keyboard.</summary>
    private static object MainKeyboard()
        => new
        {
            keyboard = new[]
            {
                new[] { new { text = ButtonNew }, new { text = ButtonSessions } },
                new[] { new { text = ButtonAttach }, new { text = ButtonStatus } },
                new[] { new { text = ButtonStop }, new { text = ButtonPc } },
                new[] { new { text = ButtonHelp } },
            },
            resize_keyboard = true,
            is_persistent = true,
        };

    /// <summary>Returns the help text.</summary>
    private static string HelpText() =>
        "Tap a button below, or send plain text to give the active session its next instruction.\n\n" +
        "Buttons:\n" +
        "New - start a Claude or Codex session\n" +
        "Sessions - switch between sessions\n" +
        "Attach - resume a saved conversation\n" +
        "Status - show the active session\n" +
        "Stop - stop the current turn\n" +
        "PC - move the active session to a terminal on the PC\n\n" +
        "Commands also work: /new, /attach, /sessions, /use, /status, /stop, /pc, /menu.\n\n" +
        "Moving between devices:\n" +
        "/pc - stop the active session here and open it in a terminal on the PC\n" +
        "Inside a PC Claude Code session, run /to-telegram to hand it back to Telegram.\n" +
        "For a Codex session on the PC, run: PocketPilot.exe handoff --codex --session <thread-id>\n\n" +
        "When a tool needs permission, a message with Approve / Deny buttons appears here. " +
        "If you do not answer before the timeout, the request is denied.";
}
