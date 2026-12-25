using System.Text.Json;
using PocketPilot.Contracts;
using PocketPilot.Providers.Codex;
using Xunit;

namespace PocketPilot.Runtime.Tests;
/// <summary>
/// Represents the CodexUsageTests type in PocketPilot.
/// It groups related behavior and data used by the application.
/// </summary>
public sealed class CodexUsageTests
{
    private static JsonElement Json(string s) => JsonDocument.Parse(s).RootElement.Clone();
    /// <summary>
    /// Performs the Observe_AccumulatesDeltasAcrossNotificationsAndNormalizesCachedInput operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    [Fact]
    public void Observe_AccumulatesDeltasAcrossNotificationsAndNormalizesCachedInput()
    {
        CodexUsageTracker tracker = new();
        TurnUsageDto? first = tracker.Observe(Json("""
        {"threadId":"t","tokenUsage":{
          "total":{"inputTokens":1000,"cachedInputTokens":400,"outputTokens":100,"reasoningOutputTokens":20},
          "last":{"inputTokens":1000,"cachedInputTokens":400,"outputTokens":100,"reasoningOutputTokens":20},
          "modelContextWindow":128000}}
        """), "gpt-5-codex");
        Assert.NotNull(first);
        Assert.Equal(600, first!.InputTokens);
        Assert.Equal(400, first.CacheReadTokens);
        Assert.Equal(100, first.OutputTokens);
        Assert.Equal(1000, first.ContextUsedTokens);
        Assert.Equal(128000, first.ContextWindowTokens);
        Assert.Null(first.CostUsd);

        TurnUsageDto? second = tracker.Observe(Json("""
        {"threadId":"t","tokenUsage":{
          "total":{"inputTokens":1500,"cachedInputTokens":600,"outputTokens":250,"reasoningOutputTokens":50},
          "last":{"inputTokens":500,"cachedInputTokens":200,"outputTokens":150,"reasoningOutputTokens":30},
          "modelContextWindow":128000}}
        """), "gpt-5-codex");
        Assert.Equal(900, second!.InputTokens);
        Assert.Equal(600, second.CacheReadTokens);
        Assert.Equal(250, second.OutputTokens);
        Assert.Equal(500, second.ContextUsedTokens);
        Assert.Equal("gpt-5-codex", second.Model);
    }
    /// <summary>
    /// Performs the Observe_ResumedThreadSeedsFromLastAndOnlyAddsNewDeltas operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    [Fact]
    public void Observe_ResumedThreadSeedsFromLastAndOnlyAddsNewDeltas()
    {
        CodexUsageTracker tracker = new(resumedThread: true);
        TurnUsageDto? first = tracker.Observe(Json("""
        {"tokenUsage":{"total":{"inputTokens":1500,"cachedInputTokens":600,"outputTokens":250},
                       "last":{"inputTokens":500,"cachedInputTokens":200,"outputTokens":150}}}
        """), null);
        Assert.NotNull(first);
        Assert.Equal(300, first.InputTokens);
        Assert.Equal(200, first.CacheReadTokens);
        Assert.Equal(150, first.OutputTokens);

        TurnUsageDto? second = tracker.Observe(Json("""
        {"tokenUsage":{"total":{"inputTokens":1800,"cachedInputTokens":700,"outputTokens":270},
                       "last":{"inputTokens":300,"cachedInputTokens":100,"outputTokens":20}}}
        """), null);
        Assert.NotNull(second);
        Assert.Equal(500, second.InputTokens);
        Assert.Equal(300, second.CacheReadTokens);
        Assert.Equal(170, second.OutputTokens);
    }
    /// <summary>
    /// Performs the Observe_SupportsLegacyTokenCountShape operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    [Fact]
    public void Observe_SupportsLegacyTokenCountShape()
    {
        CodexUsageTracker tracker = new();
        TurnUsageDto? usage = tracker.Observe(Json("""
        {"info":{
          "total_token_usage":{"input_tokens":500,"cached_input_tokens":100,"output_tokens":40,"reasoning_output_tokens":10},
          "last_token_usage":{"input_tokens":500,"cached_input_tokens":100,"output_tokens":40,"reasoning_output_tokens":10},
          "model_context_window":256000}}
        """), null);
        Assert.NotNull(usage);
        Assert.Equal(400, usage!.InputTokens);
        Assert.Equal(100, usage.CacheReadTokens);
        Assert.Equal(40, usage.OutputTokens);
        Assert.Equal(500, usage.ContextUsedTokens);
        Assert.Equal(256000, usage.ContextWindowTokens);
    }
    /// <summary>
    /// Performs the Observe_MalformedOrEmpty_ReturnsNull operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    [Fact]
    public void Observe_MalformedOrEmpty_ReturnsNull()
    {
        CodexUsageTracker tracker = new();
        Assert.Null(tracker.Observe(Json("{}"), "m"));
        Assert.Null(tracker.Observe(Json("""{"tokenUsage":{}}"""), "m"));
        Assert.Null(tracker.Observe(Json("""{"tokenUsage":{"total":{"inputTokens":"x"}}}"""), "m"));
    }
}
