using System.Text;
using PocketPilot.Core;

namespace PocketPilot.Channels.Telegram;

/// <summary>
/// One rolling terminal activity message per turn.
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
    /// <summary>
    /// Appends a completed activity line to the persistent portion of the message.
    /// Repeated appends are coalesced by the background pump.
    /// Adds are ignored after the feed has finished.
    /// </summary>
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
    /// <summary>
    /// Replaces the transient output shown beneath the accumulated activity log.
    /// This value is not appended to the completed activity history.
    /// Updates are coalesced before the next Telegram edit.
    /// </summary>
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
    /// <summary>
    /// Removes transient output while retaining completed activity lines.
    /// An empty live buffer causes no message update.
    /// The next pump flush reflects the cleared live section.
    /// </summary>
    public void ClearLiveOutput()
    {
        lock (_lock)
        {
            if (_live.Length == 0) return;
            _live.Clear();
            _dirty = true;
        }
    }
    /// <summary>
    /// Stops accepting updates and drains the background pump.
    /// Any dirty rendered state is flushed before completion.
    /// Telegram failures are logged and do not escape this finalization method.
    /// </summary>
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

    private void StartPump()
    {
        lock (_lock)
        {
            if (_pump is not null) return;
            _pump = Task.Run(PumpAsync);
        }
    }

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

    private static string Tail(string text, int max)
    {
        if (text.Length <= max) return text;
        int start = text.Length - max;
        if (char.IsLowSurrogate(text[start])) start++;
        return text[start..];
    }
}
