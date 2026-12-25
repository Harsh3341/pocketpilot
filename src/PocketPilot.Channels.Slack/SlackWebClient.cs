using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using PocketPilot.Core;

namespace PocketPilot.Channels.Slack;

/// <summary>
/// Minimal Slack Web API client for Socket Mode connection opening and messaging.
/// </summary>
public sealed class SlackWebClient : IDisposable
{
    private const int MaxTextLength = 3500;
    private readonly HttpClient _botHttp;
    private readonly HttpClient _appHttp;
    private readonly string _apiBase;
    /// <summary>
    /// Gets, sets, or exposes the apiBase member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public SlackWebClient(string botToken, string appToken, string apiBase = "https://slack.com/api")
    {
        _apiBase = apiBase.TrimEnd('/');

        _botHttp = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        _botHttp.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", botToken);

        _appHttp = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        _appHttp.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", appToken);
    }

    /// <summary>
    /// Calls apps.connections.open with the app-level token (xapp-) to obtain a Socket Mode WSS URL.
    /// </summary>
    public async Task<string> OpenSocketConnectionAsync(CancellationToken ct = default)
    {
        using HttpRequestMessage req = new(HttpMethod.Post, $"{_apiBase}/apps.connections.open");
        using HttpResponseMessage resp = await _appHttp.SendAsync(req, ct);
        string body = await resp.Content.ReadAsStringAsync(ct);

        using JsonDocument doc = JsonDocument.Parse(body);
        JsonElement root = doc.RootElement;
        bool ok = root.TryGetProperty("ok", out JsonElement okEl) && okEl.ValueKind == JsonValueKind.True;
        if (!ok)
        {
            string err = root.TryGetProperty("error", out JsonElement errEl) ? errEl.GetString() ?? "unknown_error" : "unknown_error";
            throw new InvalidOperationException($"Slack apps.connections.open failed: {err}");
        }

        return root.GetProperty("url").GetString()
            ?? throw new InvalidOperationException("Slack apps.connections.open did not return a socket URL.");
    }
    /// <summary>
    /// Performs the PostMessageAsync operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    public async Task<string?> PostMessageAsync(
        string channelId,
        string text,
        object[]? blocks = null,
        CancellationToken ct = default)
    {
        List<string> chunks = SplitChunks(text, MaxTextLength);
        string? lastTs = null;

        for (int i = 0; i < chunks.Count; i++)
        {
            bool isLast = i == chunks.Count - 1;
            Dictionary<string, object?> payload = new()
            {
                ["channel"] = channelId,
                ["text"] = chunks[i],
            };
            if (isLast && blocks is not null)
                payload["blocks"] = blocks;

            using HttpResponseMessage resp = await PostBotJsonAsync($"{_apiBase}/chat.postMessage", payload, ct);
            string json = await resp.Content.ReadAsStringAsync(ct);
            using JsonDocument doc = JsonDocument.Parse(json);
            JsonElement root = doc.RootElement;
            if (root.TryGetProperty("ok", out JsonElement okEl) && okEl.ValueKind == JsonValueKind.True)
            {
                if (root.TryGetProperty("ts", out JsonElement tsEl))
                    lastTs = tsEl.GetString();
            }
            else
            {
                string err = root.TryGetProperty("error", out JsonElement errEl) ? errEl.GetString() ?? "error" : "error";
                Log.Debug($"Slack chat.postMessage failed: {err}");
            }
        }

        return lastTs;
    }
    /// <summary>
    /// Performs the UpdateMessageAsync operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    public async Task UpdateMessageAsync(
        string channelId,
        string ts,
        string text,
        object[]? blocks = null,
        CancellationToken ct = default)
    {
        string trimmed = text.Length > MaxTextLength ? text[..(MaxTextLength - 1)] + "…" : text;
        Dictionary<string, object?> payload = new()
        {
            ["channel"] = channelId,
            ["ts"] = ts,
            ["text"] = trimmed,
            ["blocks"] = blocks ?? Array.Empty<object>(),
        };

        using HttpResponseMessage resp = await PostBotJsonAsync($"{_apiBase}/chat.update", payload, ct);
        string json = await resp.Content.ReadAsStringAsync(ct);
        using JsonDocument doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("ok", out JsonElement okEl) || okEl.ValueKind != JsonValueKind.True)
        {
            string err = doc.RootElement.TryGetProperty("error", out JsonElement errEl) ? errEl.GetString() ?? "error" : "error";
            Log.Debug($"Slack chat.update failed: {err}");
        }
    }
    /// <summary>
    /// Provides the documented public member of this PocketPilot type.
    /// Callers use it as part of the application API.
    /// </summary>
    public static object[] BuildApprovalBlocks(string markdownBody, string decisionId) =>
    [
        new
        {
            type = "section",
            text = new
            {
                type = "mrkdwn",
                text = markdownBody.Length > 2900 ? markdownBody[..2899] + "…" : markdownBody,
            },
        },
        new
        {
            type = "actions",
            elements = new object[]
            {
                new
                {
                    type = "button",
                    style = "primary",
                    text = new { type = "plain_text", text = "Approve" },
                    action_id = "pp_approve",
                    value = decisionId,
                },
                new
                {
                    type = "button",
                    style = "danger",
                    text = new { type = "plain_text", text = "Deny" },
                    action_id = "pp_deny",
                    value = decisionId,
                },
            },
        },
    ];

    private async Task<HttpResponseMessage> PostBotJsonAsync(string url, object payload, CancellationToken ct)
    {
        using HttpRequestMessage req = new(HttpMethod.Post, url)
        {
            Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json"),
        };
        return await _botHttp.SendAsync(req, ct);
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
    /// Performs the Dispose operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    public void Dispose()
    {
        _botHttp.Dispose();
        _appHttp.Dispose();
    }
}
