using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PocketPilot.Telegram;

/// <summary>Error returned by the Telegram Bot API.</summary>
public sealed class TelegramException(string message, int? code = null) : Exception(message)
{
    public int? Code { get; } = code;
}

/// <summary>Telegram user information.</summary>
public sealed record TelegramUser(
    [property: JsonPropertyName("id")] long Id,
    [property: JsonPropertyName("username")] string? Username);

/// <summary>Telegram chat information.</summary>
public sealed record TelegramChat(
    [property: JsonPropertyName("id")] long Id,
    [property: JsonPropertyName("type")] string? Type);

/// <summary>Telegram message information.</summary>
/// <summary>One size of a Telegram photo or an attached document.</summary>
public sealed record TelegramPhotoSize(
    [property: JsonPropertyName("file_id")] string FileId,
    [property: JsonPropertyName("file_size")] long? FileSize,
    [property: JsonPropertyName("width")] int Width,
    [property: JsonPropertyName("height")] int Height);

public sealed record TelegramDocument(
    [property: JsonPropertyName("file_id")] string FileId,
    [property: JsonPropertyName("file_name")] string? FileName,
    [property: JsonPropertyName("mime_type")] string? MimeType,
    [property: JsonPropertyName("file_size")] long? FileSize);

public sealed record TelegramMessage(
    [property: JsonPropertyName("message_id")] long MessageId,
    [property: JsonPropertyName("from")] TelegramUser? From,
    [property: JsonPropertyName("chat")] TelegramChat Chat,
    [property: JsonPropertyName("text")] string? Text,
    [property: JsonPropertyName("caption")] string? Caption = null,
    [property: JsonPropertyName("photo")] IReadOnlyList<TelegramPhotoSize>? Photo = null,
    [property: JsonPropertyName("document")] TelegramDocument? Document = null);

/// <summary>A downloaded Telegram file.</summary>
public sealed record TelegramFile(string FilePath, long FileSize);

public sealed class TelegramCallbackQuery
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("from")] public TelegramUser? From { get; set; }
    [JsonPropertyName("message")] public TelegramMessage? Message { get; set; }
    [JsonPropertyName("data")] public string? Data { get; set; }
}

public sealed class TelegramUpdate
{
    [JsonPropertyName("update_id")] public long UpdateId { get; set; }
    [JsonPropertyName("message")] public TelegramMessage? Message { get; set; }
    [JsonPropertyName("callback_query")] public TelegramCallbackQuery? CallbackQuery { get; set; }
}

/// <summary>Result of sending a Telegram message.</summary>
public sealed record TelegramSentMessage(
    [property: JsonPropertyName("message_id")] long MessageId);

/// <summary>Minimal Telegram Bot API client with per-chat throttling.</summary>
public sealed class TelegramClient
{
    private readonly HttpClient _http;
    private readonly string _baseUrl;
    private readonly string _token;
    private readonly ConcurrentDictionary<string, RateGate> _gates = new();
    private static readonly TimeSpan MinMessageInterval = TimeSpan.FromMilliseconds(1100);

    private sealed class RateGate
    {
        public SemaphoreSlim Lock { get; } = new(1, 1);
        public DateTimeOffset Last { get; set; } = DateTimeOffset.MinValue;
    }

    public TelegramClient(string token, string apiBase = "https://api.telegram.org", HttpClient? http = null)
    {
        _token = token;
        _baseUrl = apiBase.TrimEnd('/');
        _http = http ?? new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
    }

    /// <summary>Returns the bot account and retries transient failures.</summary>
    public async Task<TelegramUser> GetMeAsync(CancellationToken ct = default)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                return await CallAsync<TelegramUser>("getMe", new { }, ct, TimeSpan.FromSeconds(30));
            }
            catch (TelegramException ex) when (!ct.IsCancellationRequested && ex.Code != 401 && attempt < 2)
            {
                Log.Debug($"getMe attempt {attempt + 1} failed: {ex.Message}; retrying");
                await Task.Delay(TimeSpan.FromSeconds(2 * (attempt + 1)), ct);
            }
        }
    }

    /// <summary>Removes any webhook so long polling can receive updates.</summary>
    public async Task DeleteWebhookAsync(CancellationToken ct = default)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                await CallAsync<JsonElement>("deleteWebhook", new { drop_pending_updates = false }, ct, TimeSpan.FromSeconds(30));
                return;
            }
            catch (TelegramException ex) when (!ct.IsCancellationRequested && ex.Code != 401 && attempt < 2)
            {
                Log.Debug($"deleteWebhook attempt {attempt + 1} failed: {ex.Message}; retrying");
                await Task.Delay(TimeSpan.FromSeconds(2 * (attempt + 1)), ct);
            }
        }
    }

    /// <summary>Long-polls for new messages and callback queries.</summary>
    public async Task<IReadOnlyList<TelegramUpdate>> GetUpdatesAsync(
        long offset, int timeoutSec, CancellationToken ct = default)
    {
        object payload = new
        {
            offset,
            timeout = timeoutSec,
            allowed_updates = new[] { "message", "callback_query" },
        };
        JsonElement result = await CallAsync<JsonElement>(
            "getUpdates", payload, ct, TimeSpan.FromSeconds(timeoutSec + 15));
        if (result.ValueKind != JsonValueKind.Array) return [];
        return result.Deserialize<List<TelegramUpdate>>(JsonOpts) ?? [];
    }

    /// <summary>Sends a text message to a chat.</summary>
    public async Task<TelegramSentMessage> SendMessageAsync(
        string chatId,
        string text,
        string? parseMode = null,
        object? replyMarkup = null,
        CancellationToken ct = default)
    {
        await ThrottleAsync(chatId, ct);
        Dictionary<string, object?> payload = new Dictionary<string, object?>
        {
            ["chat_id"] = chatId,
            ["text"] = text,
            ["disable_web_page_preview"] = true,
        };
        if (parseMode is not null) payload["parse_mode"] = parseMode;
        if (replyMarkup is not null) payload["reply_markup"] = replyMarkup;
        return await CallAsync<TelegramSentMessage>("sendMessage", payload, ct, TimeSpan.FromSeconds(20));
    }

    /// <summary>Edits an existing message text or keyboard.</summary>
    public async Task EditMessageTextAsync(
        string chatId,
        long messageId,
        string text,
        string? parseMode = null,
        object? replyMarkup = null,
        CancellationToken ct = default)
    {
        await ThrottleAsync(chatId, ct);
        Dictionary<string, object?> payload = new Dictionary<string, object?>
        {
            ["chat_id"] = chatId,
            ["message_id"] = messageId,
            ["text"] = text,
            ["disable_web_page_preview"] = true,
        };
        if (parseMode is not null) payload["parse_mode"] = parseMode;
        if (replyMarkup is not null) payload["reply_markup"] = replyMarkup;
        try
        {
            await CallAsync<JsonElement>("editMessageText", payload, ct, TimeSpan.FromSeconds(20));
        }
        catch (TelegramException ex) when (ex.Message.Contains("message is not modified", StringComparison.OrdinalIgnoreCase))
        {
            // Repeated flush with identical text: nothing to do.
        }
    }

    /// <summary>Acknowledges a button press.</summary>
    public async Task AnswerCallbackQueryAsync(
        string callbackQueryId, string? text = null, CancellationToken ct = default)
    {
        try
        {
            await CallAsync<JsonElement>(
                "answerCallbackQuery",
                new { callback_query_id = callbackQueryId, text },
                ct,
                TimeSpan.FromSeconds(10));
        }
        catch (TelegramException)
        {
            // The callback may be too old to answer; the decision itself was already applied.
        }
    }

    /// <summary>Resolves the server-side path and size of a file by id.</summary>
    public async Task<TelegramFile> GetFileAsync(string fileId, CancellationToken ct = default)
    {
        JsonElement result = await CallAsync<JsonElement>("getFile", new { file_id = fileId }, ct, TimeSpan.FromSeconds(20));
        string? path = result.TryGetProperty("file_path", out JsonElement p) ? p.GetString() : null;
        if (string.IsNullOrWhiteSpace(path))
            throw new TelegramException("Telegram getFile returned no file_path.");
        long size = result.TryGetProperty("file_size", out JsonElement s) && s.TryGetInt64(out long n) ? n : 0;
        return new TelegramFile(path, size);
    }

    /// <summary>Downloads a Telegram file to a stream, failing if it exceeds the size limit.</summary>
    public async Task DownloadFileAsync(string filePath, Stream destination, long maxBytes, CancellationToken ct = default)
    {
        using CancellationTokenSource timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromMinutes(2));

        string url = $"{_baseUrl}/file/bot{_token}/{filePath.TrimStart('/')}";
        using HttpResponseMessage response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token);
        if (!response.IsSuccessStatusCode)
            throw new TelegramException($"Telegram file download failed ({response.StatusCode}).");

        if (response.Content.Headers.ContentLength is { } length && length > maxBytes)
            throw new TelegramException($"File is larger than {maxBytes / (1024 * 1024)} MB.");

        await using Stream source = await response.Content.ReadAsStreamAsync(timeoutCts.Token);
        byte[] buffer = new byte[81920];
        long total = 0;
        while (true)
        {
            int read = await source.ReadAsync(buffer, timeoutCts.Token);
            if (read == 0) break;
            total += read;
            if (total > maxBytes)
                throw new TelegramException($"File is larger than {maxBytes / (1024 * 1024)} MB.");
            await destination.WriteAsync(buffer.AsMemory(0, read), timeoutCts.Token);
        }
    }

    /// <summary>Spaces message sends and edits for one chat.</summary>
    private async Task ThrottleAsync(string chatId, CancellationToken ct)
    {
        RateGate gate = _gates.GetOrAdd(chatId, _ => new RateGate());
        await gate.Lock.WaitAsync(ct);
        try
        {
            TimeSpan wait = MinMessageInterval - (DateTimeOffset.UtcNow - gate.Last);
            if (wait > TimeSpan.Zero) await Task.Delay(wait, ct);
            gate.Last = DateTimeOffset.UtcNow;
        }
        finally
        {
            gate.Lock.Release();
        }
    }

    private async Task<T> CallAsync<T>(string method, object payload, CancellationToken ct, TimeSpan timeout)
    {
        using CancellationTokenSource timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(timeout);

        using HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, $"{_baseUrl}/bot{_token}/{method}")
        {
            Content = new StringContent(JsonSerializer.Serialize(payload, JsonOpts), Encoding.UTF8, "application/json"),
        };

        HttpResponseMessage response;
        try
        {
            response = await _http.SendAsync(request, timeoutCts.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TelegramException($"Telegram request {method} timed out.");
        }
        catch (HttpRequestException ex)
        {
            throw new TelegramException($"Telegram request {method} failed: {ex.Message}");
        }

        using (response)
        {
            string body = await response.Content.ReadAsStringAsync(timeoutCts.Token);
            JsonElement root;
            try
            {
                root = JsonSerializer.Deserialize<JsonElement>(body);
            }
            catch (JsonException)
            {
                throw new TelegramException($"Telegram returned a non-JSON response for {method} ({response.StatusCode}).");
            }

            if (!root.TryGetProperty("ok", out JsonElement ok) || !ok.GetBoolean())
            {
                string? description = root.TryGetProperty("description", out JsonElement d) ? d.GetString() : null;
                int? code = root.TryGetProperty("error_code", out JsonElement c) && c.TryGetInt32(out int n) ? n : null;
                throw new TelegramException($"Telegram {method} failed: {description ?? response.ReasonPhrase}", code);
            }

            if (!root.TryGetProperty("result", out JsonElement result))
                return default!;
            return result.Deserialize<T>(JsonOpts)!;
        }
    }

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };
}
