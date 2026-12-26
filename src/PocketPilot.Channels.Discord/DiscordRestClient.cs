using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using PocketPilot.Core;

namespace PocketPilot.Channels.Discord;

/// <summary>
/// Calls Discord REST API v10 for outbound messages and interaction acknowledgements.
/// The configured bot token is sent using Discord's Bot authorization scheme.
/// Message content is split to stay within the per-message text limit.
/// </summary>
public sealed class DiscordRestClient : IDisposable
{
    private const int MaxMessageLength = 1950;
    private readonly HttpClient _http;
    private readonly string _apiBase;
    /// <summary>
    /// Creates an HTTP client for the configured bot and REST API base.
    /// The token is stored in the client's authorization header for requests.
    /// </summary>
    public DiscordRestClient(string botToken, string apiBase = "https://discord.com/api/v10")
    {
        _apiBase = apiBase.TrimEnd('/');
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bot", botToken);
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("PocketPilot/0.3 (+https://github.com/pocketpilot)");
    }
    /// <summary>
    /// Sends message chunks and returns the last created message identifier.
    /// Optional components are attached only to the final chunk.
    /// </summary>
    public async Task<string?> SendMessageAsync(
        string channelId,
        string content,
        object[]? components = null,
        CancellationToken ct = default)
    {
        List<string> chunks = SplitChunks(content, MaxMessageLength);
        string? lastMessageId = null;

        for (int i = 0; i < chunks.Count; i++)
        {
            bool isLast = i == chunks.Count - 1;
            Dictionary<string, object?> body = new()
            {
                ["content"] = chunks[i],
            };
            if (isLast && components is not null)
                body["components"] = components;

            using HttpResponseMessage resp = await PostJsonAsync(
                $"{_apiBase}/channels/{channelId}/messages", body, ct);
            if (!resp.IsSuccessStatusCode)
            {
                string err = await resp.Content.ReadAsStringAsync(ct);
                Log.Debug($"Discord SendMessage failed ({(int)resp.StatusCode}): {err}");
                return lastMessageId;
            }

            string json = await resp.Content.ReadAsStringAsync(ct);
            using JsonDocument doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("id", out JsonElement idEl))
                lastMessageId = idEl.GetString();
        }

        return lastMessageId;
    }
    /// <summary>
    /// Edits a previously sent Discord message with bounded content.
    /// Request failures are logged so the channel event loop can continue.
    /// </summary>
    public async Task EditMessageAsync(
        string channelId,
        string messageId,
        string content,
        object[]? components = null,
        CancellationToken ct = default)
    {
        string trimmed = content.Length > MaxMessageLength
            ? content[..(MaxMessageLength - 1)] + "…"
            : content;

        Dictionary<string, object?> body = new()
        {
            ["content"] = trimmed,
            ["components"] = components ?? Array.Empty<object>(),
        };

        using HttpResponseMessage resp = await SendJsonAsync(
            HttpMethod.Patch,
            $"{_apiBase}/channels/{channelId}/messages/{messageId}",
            body,
            ct);
        if (!resp.IsSuccessStatusCode)
        {
            string err = await resp.Content.ReadAsStringAsync(ct);
            Log.Debug($"Discord EditMessage failed ({(int)resp.StatusCode}): {err}");
        }
    }
    /// <summary>
    /// Acknowledges a Discord interaction with an updated message payload.
    /// It uses the short-lived interaction token supplied by Discord.
    /// </summary>
    public async Task RespondInteractionUpdateAsync(
        string interactionId,
        string interactionToken,
        string content,
        CancellationToken ct = default)
    {
        // Type 7 = UPDATE_MESSAGE
        object payload = new
        {
            type = 7,
            data = new
            {
                content = content.Length > MaxMessageLength ? content[..(MaxMessageLength - 1)] + "…" : content,
                components = Array.Empty<object>(),
            },
        };

        using HttpResponseMessage resp = await PostJsonAsync(
            $"{_apiBase}/interactions/{interactionId}/{interactionToken}/callback",
            payload,
            ct);
        if (!resp.IsSuccessStatusCode)
        {
            string err = await resp.Content.ReadAsStringAsync(ct);
            Log.Debug($"Discord interaction callback failed ({(int)resp.StatusCode}): {err}");
        }
    }
    /// <summary>
    /// Builds approve and deny controls associated with a pending decision.
    /// Each button carries the decision identifier in its custom ID.
    /// The adapter routes the resulting interaction to runtime approval resolution.
    /// </summary>
    public static object[] BuildApprovalButtons(string decisionId) =>
    [
        new
        {
            type = 1, // ACTION_ROW
            components = new object[]
            {
                new
                {
                    type = 2, // BUTTON
                    style = 3, // SUCCESS (green)
                    label = "Approve",
                    custom_id = $"pp:allow:{decisionId}",
                },
                new
                {
                    type = 2, // BUTTON
                    style = 4, // DANGER (red)
                    label = "Deny",
                    custom_id = $"pp:deny:{decisionId}",
                },
            },
        },
    ];

    private Task<HttpResponseMessage> PostJsonAsync(string url, object payload, CancellationToken ct)
        => SendJsonAsync(HttpMethod.Post, url, payload, ct);

    private async Task<HttpResponseMessage> SendJsonAsync(
        HttpMethod method, string url, object payload, CancellationToken ct)
    {
        using HttpRequestMessage req = new(method, url)
        {
            Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json"),
        };
        return await _http.SendAsync(req, ct);
    }

    private static List<string> SplitChunks(string text, int maxLen)
    {
        if (string.IsNullOrEmpty(text)) return ["(empty)"];
        if (text.Length <= maxLen) return [text];

        List<string> result = new();
        int idx = 0;
        while (idx < text.Length)
        {
            int take = Math.Min(maxLen, text.Length - idx);
            if (idx + take < text.Length)
            {
                int nl = text.LastIndexOf('\n', idx + take - 1, take);
                if (nl > idx + maxLen / 2)
                    take = nl - idx + 1;
            }
            result.Add(text.Substring(idx, take));
            idx += take;
        }
        return result;
    }
    /// <summary>
    /// Disposes the HTTP client and its connection pool.
    /// This client cannot be used after disposal.
    /// </summary>
    public void Dispose() => _http.Dispose();
}
