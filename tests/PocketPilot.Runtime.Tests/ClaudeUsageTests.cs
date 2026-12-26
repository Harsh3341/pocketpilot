using System.Text.Json;
using PocketPilot.Contracts;
using PocketPilot.Providers.Claude;
using Xunit;

namespace PocketPilot.Runtime.Tests;
/// <summary>
/// Validates usage extraction from Claude result and assistant messages.
/// The cases cover flat and per-model totals, live context estimates, final-result precedence, and malformed payloads.
/// This protects billing and context displays from provider payload variation.
/// </summary>
public sealed class ClaudeUsageTests
{
    private static JsonElement Json(string s) => JsonDocument.Parse(s).RootElement.Clone();
    /// <summary>
    /// Verifies ObserveResult ParsesFlatUsageAndCost.
    /// </summary>
    [Fact]
    public void ObserveResult_ParsesFlatUsageAndCost()
    {
        ClaudeUsageAccumulator acc = new();
        TurnUsageDto? usage = acc.ObserveResult(Json("""
        {"type":"result","total_cost_usd":0.42,
         "usage":{"input_tokens":1200,"output_tokens":300,
                  "cache_read_input_tokens":4000,"cache_creation_input_tokens":50}}
        """));
        Assert.NotNull(usage);
        Assert.Equal(1200, usage!.InputTokens);
        Assert.Equal(300, usage.OutputTokens);
        Assert.Equal(4000, usage.CacheReadTokens);
        Assert.Equal(50, usage.CacheWriteTokens);
        Assert.Equal(0.42m, usage.CostUsd);
        Assert.Equal(5250, usage.ContextUsedTokens);
        Assert.Null(usage.ContextWindowTokens);
    }
    /// <summary>
    /// Verifies ObserveResult SumsModelUsageAndPicksLargestInputModelForContext.
    /// </summary>
    [Fact]
    public void ObserveResult_SumsModelUsageAndPicksLargestInputModelForContext()
    {
        ClaudeUsageAccumulator acc = new();
        TurnUsageDto? usage = acc.ObserveResult(Json("""
        {"type":"result","total_cost_usd":0.30,
         "modelUsage":{
           "claude-haiku-5-5":{"inputTokens":900,"outputTokens":50,"cacheReadInputTokens":0,"cacheCreationInputTokens":0,"costUSD":0.10,"contextWindow":200000},
           "claude-opus-5-5":{"inputTokens":100,"outputTokens":200,"cacheReadInputTokens":500,"cacheCreationInputTokens":10,"costUSD":0.20,"contextWindow":1000000}}}
        """));
        Assert.NotNull(usage);
        Assert.Equal(1000, usage!.InputTokens);
        Assert.Equal(250, usage.OutputTokens);
        Assert.Equal(500, usage.CacheReadTokens);
        Assert.Equal(10, usage.CacheWriteTokens);
        Assert.Equal(0.30m, usage.CostUsd);
        Assert.Equal("claude-haiku-5-5", usage.Model);
        Assert.Equal(200000, usage.ContextWindowTokens);
        Assert.Equal(2, usage.Models!.Count);
    }
    /// <summary>
    /// Verifies ObserveAssistant ProvidesLiveContextUsedAndResultPrefersIt.
    /// </summary>
    [Fact]
    public void ObserveAssistant_ProvidesLiveContextUsedAndResultPrefersIt()
    {
        ClaudeUsageAccumulator acc = new();
        TurnUsageDto? live = acc.ObserveAssistant(Json("""
        {"type":"assistant","message":{"model":"claude-opus-5-5",
         "usage":{"input_tokens":10,"output_tokens":5,"cache_read_input_tokens":90,"cache_creation_input_tokens":0}}}
        """));
        Assert.NotNull(live);
        Assert.Equal(100, live!.ContextUsedTokens);

        TurnUsageDto? final = acc.ObserveResult(Json("""
        {"type":"result","modelUsage":{
           "claude-opus-5-5":{"inputTokens":10,"outputTokens":5,"cacheReadInputTokens":90,"cacheCreationInputTokens":0,"costUSD":0.01,"contextWindow":200000}}}
        """));
        Assert.Equal(100, final!.ContextUsedTokens);
        Assert.Equal("claude-opus-5-5", final.Model);
        Assert.Equal(200000, final.ContextWindowTokens);
    }
    /// <summary>
    /// Verifies MalformedOrMissingUsage ReturnsNullWithoutThrowing.
    /// </summary>
    [Fact]
    public void MalformedOrMissingUsage_ReturnsNullWithoutThrowing()
    {
        ClaudeUsageAccumulator acc = new();
        Assert.Null(acc.ObserveResult(Json("""{"type":"result","usage":"nope","modelUsage":42}""")));
        Assert.Null(acc.ObserveAssistant(Json("""{"type":"assistant","message":{}}""")));
        Assert.Null(acc.ObserveResult(Json("""{"type":"result"}""")));
    }
}
