using PocketPilot.Core;

namespace PocketPilot.Channels.Telegram;

/// <summary>
/// Streams assistant text into Telegram messages.
/// </summary>
public sealed class TelegramStreamer(TelegramClient telegram, string chatId)
{
    private const int MaxMessage = 3800;
    private readonly object _lock = new();
    private string _buffer = "";
    private string _current = "";
    private long? _messageId;
    private bool _finished;
    private Task? _pump;
    /// <summary>
    /// Adds assistant text to the pending buffer for a later Telegram update.
    /// Appends are coalesced by the background pump before network calls.
    /// Input is ignored after finalization begins.
    /// </summary>
    public void Append(string? text)
    {
        if (string.IsNullOrEmpty(text)) return;
        lock (_lock)
        {
            if (_finished) return;
            _buffer += text;
        }
        StartPump();
    }
    /// <summary>
    /// Stops accepting text and waits for the background pump to finish.
    /// Remaining buffered text is sent before this method returns.
    /// Telegram send failures are logged and clear the pending buffer.
    /// </summary>
    public async Task FinishAsync()
    {
        lock (_lock) _finished = true;
        Task? pump = _pump;
        if (pump is null) return;

        try { await pump; } catch (Exception ex) { Log.Debug($"stream pump: {ex.Message}"); }

        while (true)
        {
            string chunk;
            lock (_lock)
            {
                chunk = _buffer;
                _buffer = "";
            }
            if (chunk.Length == 0) break;
            await SendChunkAsync(chunk);
        }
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
            await Task.Delay(1200);
            string chunk;
            bool done;
            lock (_lock)
            {
                chunk = _buffer;
                _buffer = "";
                done = _finished && chunk.Length == 0;
            }
            if (chunk.Length > 0) await SendChunkAsync(chunk);
            if (done) return;
        }
    }

    private async Task SendChunkAsync(string chunk)
    {
        try
        {
            while (chunk.Length > 0)
            {
                if (_messageId is null)
                {
                    int take = SafeTake(chunk, Math.Min(MaxMessage, chunk.Length));
                    string part = chunk[..take];
                    chunk = chunk[take..];
                    if (part.Length == 0) break;
                    TelegramSentMessage sent = await telegram.SendMessageAsync(chatId, part);
                    _messageId = sent.MessageId;
                    _current = part;
                    continue;
                }

                int room = MaxMessage - _current.Length;
                if (room <= 0)
                {
                    _messageId = null;
                    _current = "";
                    continue;
                }

                int n = SafeTake(chunk, Math.Min(room, chunk.Length));
                string addition = chunk[..n];
                chunk = chunk[n..];
                string next = _current + addition;
                await telegram.EditMessageTextAsync(chatId, _messageId.Value, next);
                _current = next;
            }
        }
        catch (Exception ex)
        {
            Log.Error($"Telegram stream send failed: {ex.Message}");
            _buffer = "";
        }
    }

    private static int SafeTake(string text, int take)
    {
        if (take > 0 && take < text.Length && char.IsHighSurrogate(text[take - 1])) take--;
        return take > 0 ? take : Math.Min(1, text.Length);
    }
}
