using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using PocketPilot.Core;

namespace PocketPilot.Channels.Telegram;

/// <summary>
/// Error returned by the Telegram Bot API.
/// </summary>
public sealed class TelegramException(string message, int? code = null) : Exception(message)
{
    /// <summary>
    /// Gets, sets, or exposes the code member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public int? Code { get; } = code;
}
/// <summary>
/// Carries TelegramUser data between PocketPilot components.
/// Its members form a serialized or in-process contract for callers.
/// </summary>
public sealed record TelegramUser(
    [property: JsonPropertyName("id")] long Id,
    [property: JsonPropertyName("username")] string? Username);

/// <summary>
/// Carries TelegramChat data between PocketPilot components.
/// Its members form a serialized or in-process contract for callers.
/// </summary>
public sealed record TelegramChat(
    [property: JsonPropertyName("id")] long Id,
    [property: JsonPropertyName("type")] string? Type);

/// <summary>
/// Carries TelegramPhotoSize data between PocketPilot components.
/// Its members form a serialized or in-process contract for callers.
/// </summary>
public sealed record TelegramPhotoSize(
    [property: JsonPropertyName("file_id")] string FileId,
    [property: JsonPropertyName("file_size")] long? FileSize,
    [property: JsonPropertyName("width")] int Width,
    [property: JsonPropertyName("height")] int Height);

/// <summary>
/// Carries TelegramDocument data between PocketPilot components.
/// Its members form a serialized or in-process contract for callers.
/// </summary>
public sealed record TelegramDocument(
    [property: JsonPropertyName("file_id")] string FileId,
    [property: JsonPropertyName("file_name")] string? FileName,
    [property: JsonPropertyName("mime_type")] string? MimeType,
    [property: JsonPropertyName("file_size")] long? FileSize);

/// <summary>
/// Carries TelegramMessage data between PocketPilot components.
/// Its members form a serialized or in-process contract for callers.
/// </summary>
public sealed record TelegramMessage(
    [property: JsonPropertyName("message_id")] long MessageId,
    [property: JsonPropertyName("from")] TelegramUser? From,
    [property: JsonPropertyName("chat")] TelegramChat Chat,
    [property: JsonPropertyName("text")] string? Text,
    [property: JsonPropertyName("caption")] string? Caption = null,
    [property: JsonPropertyName("photo")] IReadOnlyList<TelegramPhotoSize>? Photo = null,
    [property: JsonPropertyName("document")] TelegramDocument? Document = null);

/// <summary>
/// Carries TelegramFile data between PocketPilot components.
/// Its members form a serialized or in-process contract for callers.
/// </summary>
public sealed record TelegramFile(string FilePath, long FileSize);
/// <summary>
/// Represents the TelegramCallbackQuery type in PocketPilot.
/// It groups related behavior and data used by the application.
/// </summary>
public sealed class TelegramCallbackQuery
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("from")] public TelegramUser? From { get; set; }
    [JsonPropertyName("message")] public TelegramMessage? Message { get; set; }
    [JsonPropertyName("data")] public string? Data { get; set; }
}
/// <summary>
/// Represents the TelegramUpdate type in PocketPilot.
/// It groups related behavior and data used by the application.
/// </summary>
public sealed class TelegramUpdate
{
    [JsonPropertyName("update_id")] public long UpdateId { get; set; }
    [JsonPropertyName("message")] public TelegramMessage? Message { get; set; }
    [JsonPropertyName("callback_query")] public TelegramCallbackQuery? CallbackQuery { get; set; }
}
/// <summary>
/// Carries TelegramSentMessage data between PocketPilot components.
/// Its members form a serialized or in-process contract for callers.
/// </summary>
public sealed record TelegramSentMessage(
    [property: JsonPropertyName("message_id")] long MessageId);

/// <summary>
/// Minimal Telegram Bot API client with per-chat throttling.
/// </summary>
public sealed class TelegramClient
{
    private readonly HttpClient _http;
    private readonly string _baseUrl;
    private readonly string _token;
    private readonly ConcurrentDictionary<string, RateGate> _gates = new();
    private static readonly TimeSpan MinMessageInterval = TimeSpan.FromMilliseconds(1100);

    private sealed class RateGate
    {
        /// <summary>
        /// Gets, sets, or exposes the get member value.
        /// Callers use this member to access the containing type state.
        /// </summary>
        public SemaphoreSlim Lock { get; } = new(1, 1);
        /// <summary>
        /// Gets, sets, or exposes the MinValue member value.
        /// Callers use this member to access the containing type state.
        /// </summary>
        public DateTimeOffset Last { get; set; } = DateTimeOffset.MinValue;
    }
    /// <summary>
    /// Gets, sets, or exposes the http member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public TelegramClient(string token, string apiBase = "https://api.telegram.org", HttpClient? http = null)
    {
        _token = token;
        _baseUrl = apiBase.TrimEnd('/');
        _http = http ?? new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
    }
    /// <summary>
    /// Performs the GetMeAsync operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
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
    /// <summary>
    /// Performs the DeleteWebhookAsync operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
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
    /// <summary>
    /// Provides the documented public member of this PocketPilot type.
    /// Callers use it as part of the application API.
    /// </summary>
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
    /// <summary>
    /// Performs the SendMessageAsync operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    public async Task<TelegramSentMessage> SendMessageAsync(
        string chatId,
        string text,
        string? parseMode = null,
        object? replyMarkup = null,
        CancellationToken ct = default)
    {
        await ThrottleAsync(chatId, ct);
        Dictionary<string, object?> payload = new()
        {
            ["chat_id"] = chatId,
            ["text"] = text,
            ["disable_web_page_preview"] = true,
        };
        if (parseMode is not null) payload["parse_mode"] = parseMode;
        if (replyMarkup is not null) payload["reply_markup"] = replyMarkup;
        return await CallAsync<TelegramSentMessage>("sendMessage", payload, ct, TimeSpan.FromSeconds(20));
    }
    /// <summary>
    /// Performs the EditMessageTextAsync operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    public async Task EditMessageTextAsync(
        string chatId,
        long messageId,
        string text,
        string? parseMode = null,
        object? replyMarkup = null,
        CancellationToken ct = default)
    {
        await ThrottleAsync(chatId, ct);
        Dictionary<string, object?> payload = new()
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
        }
    }
    /// <summary>
    /// Performs the AnswerCallbackQueryAsync operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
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
        catch (TelegramException) { }
    }
    /// <summary>
    /// Performs the GetFileAsync operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    public async Task<TelegramFile> GetFileAsync(string fileId, CancellationToken ct = default)
    {
        JsonElement result = await CallAsync<JsonElement>("getFile", new { file_id = fileId }, ct, TimeSpan.FromSeconds(20));
        string? path = result.TryGetProperty("file_path", out JsonElement p) ? p.GetString() : null;
        if (string.IsNullOrWhiteSpace(path))
            throw new TelegramException("Telegram getFile returned no file_path.");
        long size = result.TryGetProperty("file_size", out JsonElement s) && s.TryGetInt64(out long n) ? n : 0;
        return new TelegramFile(path, size);
    }
    /// <summary>
    /// Performs the DownloadFileAsync operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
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
