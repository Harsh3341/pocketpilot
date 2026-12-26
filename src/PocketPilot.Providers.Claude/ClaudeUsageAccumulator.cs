using System.Text.Json;
using PocketPilot.Contracts;

namespace PocketPilot.Providers.Claude;

/// <summary>
/// Tracks normalized token usage across Claude CLI stream-json events for one turn.
/// </summary>
public sealed class ClaudeUsageAccumulator
{
    private long _input;
    private long _output;
    private long _cacheRead;
    private long _cacheWrite;
    private string? _model;
    private long? _contextUsed;
    private long? _contextWindow;
    /// <summary>
    /// Latest normalized usage snapshot assembled from assistant and result events.
    /// </summary>
    public TurnUsageDto? Latest { get; private set; }
    /// <summary>
    /// Accumulates usage from one assistant stream event and publishes a cumulative snapshot.
    /// </summary>
    /// <returns>The latest normalized usage when numeric token data is present, otherwise <see langword="null"/>.</returns>
    public TurnUsageDto? ObserveAssistant(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object) return null;
        if (!root.TryGetProperty("message", out JsonElement message) || message.ValueKind != JsonValueKind.Object)
            return null;
        if (!message.TryGetProperty("usage", out JsonElement usage) || usage.ValueKind != JsonValueKind.Object)
            return null;

        long input = Long(usage, "input_tokens");
        long output = Long(usage, "output_tokens");
        long cacheRead = Long(usage, "cache_read_input_tokens");
        long cacheWrite = Long(usage, "cache_creation_input_tokens");
        if (!HasNumeric(usage, "input_tokens") && !HasNumeric(usage, "output_tokens") &&
            !HasNumeric(usage, "cache_read_input_tokens") && !HasNumeric(usage, "cache_creation_input_tokens"))
            return null;

        _input += input;
        _output += output;
        _cacheRead += cacheRead;
        _cacheWrite += cacheWrite;
        _contextUsed = input + cacheRead + cacheWrite;

        if (message.TryGetProperty("model", out JsonElement modelEl) && modelEl.ValueKind == JsonValueKind.String)
        {
            string? model = modelEl.GetString();
            if (!string.IsNullOrWhiteSpace(model)) _model = model;
        }

        Latest = Build(null);
        return Latest;
    }
    /// <summary>
    /// Reads final result usage, preferring per-model totals when the CLI provides them.
    /// </summary>
    /// <returns>The latest normalized usage when the result contains numeric usage data, otherwise <see langword="null"/>.</returns>
    public TurnUsageDto? ObserveResult(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object) return null;

        if (root.TryGetProperty("modelUsage", out JsonElement modelUsage) &&
            modelUsage.ValueKind == JsonValueKind.Object)
        {
            List<ModelUsageDto> entries = new();
            decimal? summedCost = null;
            foreach (JsonProperty entry in modelUsage.EnumerateObject())
            {
                if (entry.Value.ValueKind != JsonValueKind.Object) continue;
                JsonElement value = entry.Value;
                bool any = HasNumeric(value, "inputTokens") || HasNumeric(value, "outputTokens") ||
                           HasNumeric(value, "cacheReadInputTokens") || HasNumeric(value, "cacheCreationInputTokens");
                if (!any) continue;

                decimal? cost = Decimal(value, "costUSD");
                if (cost is not null) summedCost = (summedCost ?? 0m) + cost.Value;
                entries.Add(new ModelUsageDto(
                    entry.Name,
                    Long(value, "inputTokens"),
                    Long(value, "outputTokens"),
                    Long(value, "cacheReadInputTokens"),
                    Long(value, "cacheCreationInputTokens"),
                    cost,
                    NullableLong(value, "contextWindow")));
            }

            if (entries.Count > 0)
            {
                _input = entries.Sum(e => e.InputTokens);
                _output = entries.Sum(e => e.OutputTokens);
                _cacheRead = entries.Sum(e => e.CacheReadTokens);
                _cacheWrite = entries.Sum(e => e.CacheWriteTokens);

                ModelUsageDto primary = entries.OrderByDescending(e => e.InputTokens).First();
                _model = primary.Model;
                _contextWindow = primary.ContextWindowTokens;
                decimal? totalCost = Decimal(root, "total_cost_usd") ?? summedCost;
                if (_contextUsed is null && root.TryGetProperty("usage", out JsonElement flatUsage) &&
                    flatUsage.ValueKind == JsonValueKind.Object)
                {
                    _contextUsed = PromptSide(flatUsage);
                }
                if (_contextUsed is null)
                {
                    _contextUsed = primary.InputTokens + primary.CacheReadTokens + primary.CacheWriteTokens;
                }

                Latest = Build(entries, totalCost);
                return Latest;
            }
        }

        if (root.TryGetProperty("usage", out JsonElement usageEl) && usageEl.ValueKind == JsonValueKind.Object)
        {
            bool any = HasNumeric(usageEl, "input_tokens") || HasNumeric(usageEl, "output_tokens") ||
                       HasNumeric(usageEl, "cache_read_input_tokens") || HasNumeric(usageEl, "cache_creation_input_tokens");
            if (!any) return null;

            _input = Long(usageEl, "input_tokens");
            _output = Long(usageEl, "output_tokens");
            _cacheRead = Long(usageEl, "cache_read_input_tokens");
            _cacheWrite = Long(usageEl, "cache_creation_input_tokens");
            if (_model is null && root.TryGetProperty("model", out JsonElement modelEl) && modelEl.ValueKind == JsonValueKind.String)
                _model = modelEl.GetString();
            _contextUsed ??= _input + _cacheRead + _cacheWrite;
            Latest = Build(null, Decimal(root, "total_cost_usd"));
            return Latest;
        }

        return null;
    }

    private TurnUsageDto Build(IReadOnlyList<ModelUsageDto>? models, decimal? costOverride = null) =>
        new(_input, _output, _cacheRead, _cacheWrite, costOverride, _model, _contextUsed, _contextWindow, models);

    private static long? PromptSide(JsonElement usage)
    {
        bool any = HasNumeric(usage, "input_tokens") || HasNumeric(usage, "cache_read_input_tokens") ||
                   HasNumeric(usage, "cache_creation_input_tokens");
        if (!any) return null;
        return Long(usage, "input_tokens") + Long(usage, "cache_read_input_tokens") + Long(usage, "cache_creation_input_tokens");
    }

    private static bool HasNumeric(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out JsonElement el) && el.ValueKind == JsonValueKind.Number;

    private static long Long(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out JsonElement el) && el.ValueKind == JsonValueKind.Number && el.TryGetInt64(out long v) ? v : 0;

    private static long? NullableLong(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out JsonElement el) && el.ValueKind == JsonValueKind.Number && el.TryGetInt64(out long v) ? v : null;

    private static decimal? Decimal(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out JsonElement el) && el.ValueKind == JsonValueKind.Number && el.TryGetDecimal(out decimal v) ? v : null;
}
