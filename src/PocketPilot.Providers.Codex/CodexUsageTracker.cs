using System.Text.Json;
using PocketPilot.Contracts;

namespace PocketPilot.Providers.Codex;

/// <summary>
/// Tracks normalized per-turn token usage from Codex token-usage notifications.
/// </summary>
public sealed class CodexUsageTracker
{
    private long _turnInput;
    private long _turnCached;
    private long _turnOutput;
    private long _turnReasoning;
    private bool _hasTotal;
    private readonly bool _resumedThread;
    private long _prevInput;
    private long _prevCached;
    private long _prevOutput;
    private long _prevReasoning;
    private long? _contextUsed;
    private long? _contextWindow;
    private string? _model;
    /// <summary>
    /// Most recent cumulative usage snapshot produced by <see cref="Observe"/>.
    /// </summary>
    public TurnUsageDto? Latest { get; private set; }
    /// <summary>
    /// Creates a tracker and marks whether the first total notification belongs to earlier turns.
    /// </summary>
    /// <param name="resumedThread">When true, the first cumulative total is excluded and the per-turn delta is used.</param>
    public CodexUsageTracker(bool resumedThread = false) => _resumedThread = resumedThread;
    /// <summary>
    /// Accumulates usage from Codex notifications in either camel-case or snake-case form.
    /// </summary>
    /// <remarks>Cumulative totals are converted to non-negative deltas; resumed threads use last-turn values until a delta is available.</remarks>
    /// <returns>A normalized cumulative snapshot when numeric usage is present, otherwise <see langword="null"/>.</returns>
    public TurnUsageDto? Observe(JsonElement notificationParams, string? model)
    {
        if (notificationParams.ValueKind != JsonValueKind.Object) return null;

        JsonElement usageObj = notificationParams;
        if (notificationParams.TryGetProperty("tokenUsage", out JsonElement tokenUsage) &&
            tokenUsage.ValueKind == JsonValueKind.Object)
        {
            usageObj = tokenUsage;
        }
        else if (notificationParams.TryGetProperty("info", out JsonElement info) &&
                 info.ValueKind == JsonValueKind.Object)
        {
            usageObj = info;
        }

        bool any = false;
        bool hadTotalNumeric = false;
        bool needsLast = !_hasTotal && _resumedThread;
        JsonElement total = default;
        bool hasTotalObj =
            (usageObj.TryGetProperty("total", out total) || usageObj.TryGetProperty("total_token_usage", out total)) &&
            total.ValueKind == JsonValueKind.Object;
        if (hasTotalObj)
        {
            (long inputTok, long cachedTok, long outputTok, long reasoningTok, bool hasNumeric) = ParseTokens(total);
            if (hasNumeric)
            {
                any = true;
                hadTotalNumeric = true;
                if (_hasTotal)
                {
                    _turnInput += Math.Max(0, inputTok - _prevInput);
                    _turnCached += Math.Max(0, cachedTok - _prevCached);
                    _turnOutput += Math.Max(0, outputTok - _prevOutput);
                    _turnReasoning += Math.Max(0, reasoningTok - _prevReasoning);
                }
                else if (!needsLast)
                {
                    _turnInput += inputTok;
                    _turnCached += cachedTok;
                    _turnOutput += outputTok;
                    _turnReasoning += reasoningTok;
                }
                _hasTotal = true;
                _prevInput = inputTok;
                _prevCached = cachedTok;
                _prevOutput = outputTok;
                _prevReasoning = reasoningTok;
            }
        }

        JsonElement last = default;
        bool hasLastObj =
            (usageObj.TryGetProperty("last", out last) || usageObj.TryGetProperty("last_token_usage", out last)) &&
            last.ValueKind == JsonValueKind.Object;
        if (hasLastObj)
        {
            (long inputTok, long cachedTok, long outputTok, long reasoningTok, bool hasNumeric) = ParseTokens(last);
            if (hasNumeric)
            {
                any = true;
                if (!hadTotalNumeric || needsLast)
                {
                    _turnInput += inputTok;
                    _turnCached += cachedTok;
                    _turnOutput += outputTok;
                    _turnReasoning += reasoningTok;
                }
                _contextUsed = inputTok;
            }
        }

        if (usageObj.TryGetProperty("modelContextWindow", out JsonElement windowCamel) &&
            windowCamel.ValueKind == JsonValueKind.Number && windowCamel.TryGetInt64(out long wc))
            _contextWindow = wc;
        else if (usageObj.TryGetProperty("model_context_window", out JsonElement windowSnake) &&
                 windowSnake.ValueKind == JsonValueKind.Number && windowSnake.TryGetInt64(out long ws))
            _contextWindow = ws;

        if (usageObj.TryGetProperty("model", out JsonElement modelEl) && modelEl.ValueKind == JsonValueKind.String &&
            !string.IsNullOrWhiteSpace(modelEl.GetString()))
            _model = modelEl.GetString();
        else if (!string.IsNullOrWhiteSpace(model))
            _model = model;

        if (!any) return null;

        long uncachedInput = Math.Max(0, _turnInput - _turnCached);
        long normalizedOutput = Math.Max(_turnOutput, _turnReasoning);

        Latest = new TurnUsageDto(
            uncachedInput,
            normalizedOutput,
            _turnCached,
            0,
            null,
            _model,
            _contextUsed,
            _contextWindow);
        return Latest;
    }

    private static (long Input, long Cached, long Output, long Reasoning, bool HasNumeric) ParseTokens(JsonElement obj)
    {
        (long input, bool hi) = ReadLong(obj, "inputTokens", "input_tokens");
        (long cached, bool hc) = ReadLong(obj, "cachedInputTokens", "cached_input_tokens");
        (long output, bool ho) = ReadLong(obj, "outputTokens", "output_tokens");
        (long reasoning, bool hr) = ReadLong(obj, "reasoningOutputTokens", "reasoning_output_tokens");
        return (input, cached, output, reasoning, hi || hc || ho || hr);
    }

    private static (long Value, bool Has) ReadLong(JsonElement obj, string camel, string snake)
    {
        JsonElement el;
        if (!obj.TryGetProperty(camel, out el) && !obj.TryGetProperty(snake, out el))
            return (0, false);
        if (el.ValueKind != JsonValueKind.Number || !el.TryGetInt64(out long value))
            return (0, false);
        return (value, true);
    }
}
