using System.Text.Json;
using PocketPilot.Contracts;

namespace PocketPilot.Providers.Acp;

/// <summary>
/// Best-effort parser for optional usage data in ACP session/update notifications.
/// </summary>
public static class AcpUsageParser
{
    /// <summary>
    /// Parses supported numeric usage fields from an ACP usage update.
    /// </summary>
    /// <returns>A normalized usage snapshot, or <see langword="null"/> when no usage data is present.</returns>
    public static TurnUsageDto? TryParse(JsonElement update)
    {
        if (update.ValueKind != JsonValueKind.Object) return null;
        string? kind = Str(update, "sessionUpdate") ?? Str(update, "type");
        if (kind is not ("usage_update" or "usage")) return null;

        bool any = false;
        long input = Num(update, ref any, "inputTokens", "input_tokens");
        long output = Num(update, ref any, "outputTokens", "output_tokens");
        long cacheRead = Num(update, ref any, "cacheReadTokens", "cache_read_input_tokens");
        long cacheWrite = Num(update, ref any, "cacheWriteTokens", "cache_creation_input_tokens");
        long? used = NullableNum(update, ref any, "used");
        long? window = NullableNum(update, ref any, "size", "contextWindow");
        decimal? cost = NullableDecimal(update, ref any, "costUsd", "cost_usd");
        string? model = Str(update, "model");
        if (!string.IsNullOrWhiteSpace(model)) any = true;

        if (!any) return null;
        return new TurnUsageDto(input, output, cacheRead, cacheWrite, cost, model, used, window);
    }

    private static long Num(JsonElement obj, ref bool any, params string[] names)
    {
        long? value = NullableNum(obj, ref any, names);
        return value ?? 0;
    }

    private static long? NullableNum(JsonElement obj, ref bool any, params string[] names)
    {
        foreach (string name in names)
        {
            if (obj.TryGetProperty(name, out JsonElement el) &&
                el.ValueKind == JsonValueKind.Number && el.TryGetInt64(out long value))
            {
                any = true;
                return value;
            }
        }
        return null;
    }

    private static decimal? NullableDecimal(JsonElement obj, ref bool any, params string[] names)
    {
        foreach (string name in names)
        {
            if (obj.TryGetProperty(name, out JsonElement el) &&
                el.ValueKind == JsonValueKind.Number && el.TryGetDecimal(out decimal value))
            {
                any = true;
                return value;
            }
        }
        return null;
    }

    private static string? Str(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out JsonElement el) && el.ValueKind == JsonValueKind.String ? el.GetString() : null;
}
