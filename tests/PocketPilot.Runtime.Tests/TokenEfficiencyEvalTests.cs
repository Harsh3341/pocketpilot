using System.Text.Json;
using PocketPilot.Contracts;
using PocketPilot.Providers.Claude;
using PocketPilot.Providers.Codex;
using Xunit;

namespace PocketPilot.Runtime.Tests;

/// <summary>
/// Offline evals for provider-reported token accounting. These cases are designed to
/// catch regressions in input/cache/output normalization without making live model calls.
/// </summary>
public sealed class TokenEfficiencyEvalTests
{
    private static JsonElement Json(string value) => JsonDocument.Parse(value).RootElement.Clone();
    /// <summary>
    /// Performs the ClaudeUsage_MatchesTokenEfficiencyScorecard operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    [Theory]
    [InlineData("claude-cached-turn", 1200, 300, 4000, 50, 5250, 76.190476)]
    [InlineData("claude-uncached-turn", 5200, 700, 0, 0, 5200, 0)]
    public void ClaudeUsage_MatchesTokenEfficiencyScorecard(
        string caseName,
        long input,
        long output,
        long cacheRead,
        long cacheWrite,
        long promptTokens,
        double expectedCacheReadPercent)
    {
        ClaudeUsageAccumulator accumulator = new();
        TurnUsageDto usage = Assert.IsType<TurnUsageDto>(accumulator.ObserveResult(Json($$$"""
        {"type":"result","usage":{
          "input_tokens":{{{input}}},"output_tokens":{{{output}}},
          "cache_read_input_tokens":{{{cacheRead}}},"cache_creation_input_tokens":{{{cacheWrite}}}}}
        """)));

        Assert.True(usage.InputTokens == input, $"{caseName}: uncached input differs");
        Assert.Equal(output, usage.OutputTokens);
        Assert.Equal(cacheRead, usage.CacheReadTokens);
        Assert.Equal(cacheWrite, usage.CacheWriteTokens);
        Assert.Equal(promptTokens, PromptTokens(usage));
        Assert.Equal(expectedCacheReadPercent, CacheReadPercent(usage)!.Value, precision: 4);
        Assert.Equal(promptTokens + output, TotalProcessedTokens(usage));
    }
    /// <summary>
    /// Performs the CodexCumulativeNotifications_AreScoredAsOneTurnNotRepeatedTotals operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    [Fact]
    public void CodexCumulativeNotifications_AreScoredAsOneTurnNotRepeatedTotals()
    {
        CodexUsageTracker tracker = new();
        _ = tracker.Observe(Json("""
        {"tokenUsage":{"total":{"inputTokens":1000,"cachedInputTokens":400,"outputTokens":100},
                       "last":{"inputTokens":1000,"cachedInputTokens":400,"outputTokens":100}}}
        """), "codex-eval-model");
        TurnUsageDto usage = Assert.IsType<TurnUsageDto>(tracker.Observe(Json("""
        {"tokenUsage":{"total":{"inputTokens":1500,"cachedInputTokens":600,"outputTokens":250},
                       "last":{"inputTokens":500,"cachedInputTokens":200,"outputTokens":150}}}
        """), "codex-eval-model"));

        Assert.Equal(900, usage.InputTokens);
        Assert.Equal(600, usage.CacheReadTokens);
        Assert.Equal(250, usage.OutputTokens);
        Assert.Equal(1500, PromptTokens(usage));
        Assert.Equal(40, CacheReadPercent(usage)!.Value, precision: 4);
        Assert.Equal(1750, TotalProcessedTokens(usage));
    }
    /// <summary>
    /// Performs the ZeroPromptTokens_HasUndefinedCacheAndContextPercentages operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    [Fact]
    public void ZeroPromptTokens_HasUndefinedCacheAndContextPercentages()
    {
        TurnUsageDto? usage = new(0, 0, 0, 0, null, "acp-model", null, null);

        Assert.Null(ContextUtilizationPercent(usage));
        Assert.Null(CacheReadPercent(usage));
        Assert.Null(ReportedCost(usage));
    }
    /// <summary>
    /// Performs the ContextUtilization_UsesContextTokensAndWindowSeparatelyFromBillablePrompt operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    [Fact]
    public void ContextUtilization_UsesContextTokensAndWindowSeparatelyFromBillablePrompt()
    {
        TurnUsageDto usage = new(100, 20, 800, 10, null, "eval-model", 900, 1000);

        Assert.Equal(910, PromptTokens(usage));
        Assert.Equal(87.9121, CacheReadPercent(usage)!.Value, precision: 4);
        Assert.Equal(90, ContextUtilizationPercent(usage)!.Value, precision: 4);
    }

    private static long PromptTokens(TurnUsageDto usage) =>
        usage.InputTokens + usage.CacheReadTokens + usage.CacheWriteTokens;

    private static long TotalProcessedTokens(TurnUsageDto usage) => PromptTokens(usage) + usage.OutputTokens;

    private static double? CacheReadPercent(TurnUsageDto usage)
    {
        long promptTokens = PromptTokens(usage);
        return promptTokens > 0 ? usage.CacheReadTokens * 100d / promptTokens : null;
    }

    private static double? ContextUtilizationPercent(TurnUsageDto usage) =>
        usage.ContextUsedTokens is > 0 && usage.ContextWindowTokens is > 0
            ? usage.ContextUsedTokens.Value * 100d / usage.ContextWindowTokens.Value
            : null;

    private static decimal? ReportedCost(TurnUsageDto usage) => usage.CostUsd;
}
