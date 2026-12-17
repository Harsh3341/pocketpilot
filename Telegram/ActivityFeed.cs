using System.Text;

namespace PocketPilot.Telegram;

/// <summary>
/// One rolling "terminal activity" message per turn. It is edited at a slow,
/// fixed cadence and keeps only the tail so it never exceeds Telegram's limit.
/// </summary>
public sealed class ActivityFeed(TelegramClient telegram, string chatId)
{
    private const int MaxLength = 3600;
    private const int HeaderReserve = 32;

    private readonly object _lock = new();
    private readonly StringBuilder _log = new();
    private readonly StringBuilder _live = new();
    private long? _messageId;
    private bool _dirty;
    private bool _finished;
    private Task? _pump;

    /// <summary>Appends one activity line.</summary>
    public void Add(string line)
    {
        if (string.IsNullOrWhiteSpace(line)) return;
        lock (_lock)
        {
            if (_finished) return;
            _log.Append(line.TrimEnd()).Append('\n');
            _dirty = true;
        }
        StartPump();
    }

    /// <summary>Shows the tail of currently running command output.</summary>
    public void SetLiveOutput(string text)
    {
        lock (_lock)
        {
            if (_finished) return;
            _live.Clear();
            _live.Append(text);
            _dirty = true;
        }
        StartPump();
    }

    /// <summary>Removes live command output when the command ends.</summary>
    public void ClearLiveOutput()
    {
        lock (_lock)
        {
            if (_live.Length == 0) return;
            _live.Clear();
            _dirty = true;
        }
    }

    /// <summary>Flushes the final activity view.</summary>
    public async Task FinishAsync()
    {
        lock (_lock) _finished = true;
        Task? pump = _pump;
        if (pump is null) return;

        try { await pump; } catch (Exception ex) { Log.Debug($"activity pump: {ex.Message}"); }

        string? final = null;
        lock (_lock)
        {
            if (_dirty)
            {
                final = Render();
                _dirty = false;
            }
        }
        if (final is not null) await FlushAsync(final);
    }

    /// <summary>Starts the background edit loop once.</summary>
    private void StartPump()
    {
        lock (_lock)
        {
            if (_pump is not null) return;
            _pump = Task.Run(PumpAsync);
        }
    }

    /// <summary>Periodically edits the activity message.</summary>
    private async Task PumpAsync()
    {
        while (true)
        {
            await Task.Delay(2500);
            string? text = null;
            bool done;
            lock (_lock)
            {
                done = _finished;
                if (_dirty)
                {
                    text = Render();
                    _dirty = false;
                }
            }
            if (text is not null) await FlushAsync(text);
            if (done) return;
        }
    }

    /// <summary>Builds the bounded activity text.</summary>
    private string Render()
    {
        string body = _log.ToString();
        if (_live.Length > 0)
        {
            if (body.Length > 0 && body[^1] != '\n') body += '\n';
            body += _live.ToString();
        }
        if (body.Length == 0) return "";

        int budget = MaxLength - HeaderReserve;
        if (body.Length > budget)
            body = "...\n" + Tail(body, budget);
        return "Activity\n" + body.TrimEnd();
    }

    /// <summary>Sends or edits the activity message.</summary>
    private async Task FlushAsync(string text)
    {
        if (text.Length == 0) return;
        try
        {
            if (_messageId is null)
            {
                TelegramSentMessage sent = await telegram.SendMessageAsync(chatId, text);
                _messageId = sent.MessageId;
            }
            else
            {
                await telegram.EditMessageTextAsync(chatId, _messageId.Value, text);
            }
        }
        catch (Exception ex)
        {
            Log.Debug($"activity flush failed: {ex.Message}");
        }
    }

    /// <summary>Returns the end of a string without splitting a surrogate pair.</summary>
    private static string Tail(string text, int max)
    {
        if (text.Length <= max) return text;
        int start = text.Length - max;
        if (char.IsLowSurrogate(text[start])) start++;
        return text[start..];
    }
}
