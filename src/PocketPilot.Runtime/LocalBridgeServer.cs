using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using PocketPilot.Contracts;
using PocketPilot.Core;

namespace PocketPilot.Runtime;

/// <summary>
/// Request body sent by the Claude permission hook shim.
/// Fields mirror the hook payload names and preserve tool input as JSON.
/// </summary>
public sealed class ApprovalPayload
{
    [JsonPropertyName("source")] public string Source { get; set; } = "claude";
    [JsonPropertyName("cwd")] public string Cwd { get; set; } = "";
    [JsonPropertyName("tool_name")] public string ToolName { get; set; } = "";
    [JsonPropertyName("tool_input")] public JsonElement ToolInput { get; set; }
    [JsonPropertyName("session_id")] public string? SessionId { get; set; }
    [JsonPropertyName("session_label")] public string? SessionLabel { get; set; }
}

/// <summary>
/// Loopback HTTP bridge for Claude permission hooks and PC handoffs.
/// The host comes from runtime configuration and should remain a loopback address.
/// Routes coordinate approval decisions through the runtime's shared manager.
/// </summary>
public static class LocalBridgeServer
{
    /// <summary>
    /// Builds and starts the local bridge routes under the supplied cancellation token.
    /// Returns the running application so the caller can own its shutdown lifetime.
    /// </summary>
    public static async Task<WebApplication> StartAsync(
        PocketPilotRuntime runtime,
        CancellationToken ct)
    {
        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls(runtime.Config.ApprovalHost);
        builder.Logging.ClearProviders();

        WebApplication app = builder.Build();

        app.MapGet("/health", () => Results.Json(new { ok = true, version = PocketPilotRuntime.RuntimeVersion }));

        app.MapPost("/approval", async (HttpContext http) =>
        {
            ApprovalPayload? payload;
            try
            {
                payload = await JsonSerializer.DeserializeAsync<ApprovalPayload>(
                    http.Request.Body, cancellationToken: http.RequestAborted);
            }
            catch (JsonException)
            {
                return Results.BadRequest(new { error = "invalid json" });
            }
            if (payload is null || string.IsNullOrWhiteSpace(payload.Cwd) || string.IsNullOrWhiteSpace(payload.ToolName))
                return Results.BadRequest(new { error = "cwd and tool_name are required" });

            (string? sessionId, string? turnId, string? sessionLabel) =
                runtime.CorrelateApproval(payload.SessionId, payload.Cwd);

            ApprovalRequestContext request = new ApprovalRequestContext(
                payload.Source,
                payload.Cwd,
                payload.ToolName,
                payload.ToolInput,
                SessionId: sessionId,
                TurnId: turnId,
                EngineSessionId: payload.SessionId,
                SessionLabel: payload.SessionLabel ?? sessionLabel);

            if (string.Equals(payload.ToolName, "AskUserQuestion", StringComparison.Ordinal))
            {
                List<QuestionItemDto> questions = QuestionParser.Parse(payload.ToolInput);
                if (questions.Count == 0 || questions.Any(q => q.Options.Count > 12))
                    return Results.Json(new { behavior = "deny", message = "Question could not be parsed." });

                bool hasSecret = questions.Any(q => q.IsSecret);
                IReadOnlyList<QuestionAnswerDto>? answers = await runtime.Approvals.AskQuestionsAsync(
                    request, questions, hasSecret, http.RequestAborted);

                return Results.Json(answers is null || answers.Count == 0
                    ? new { behavior = "deny", message = "Question was not answered." }
                    : new
                    {
                        behavior = "answer",
                        answers = answers.Select(a => new { question = a.Question, answer = a.Answer }).ToArray(),
                    });
            }

            ApprovalDecision decision = await runtime.Approvals.RequestApprovalAsync(request, http.RequestAborted);
            return Results.Json(new { decision = decision == ApprovalDecision.Allow ? "allow" : "deny" });
        });

        app.MapPost("/handoff", async (HttpContext http) =>
        {
            HandoffRequestDto? payload;
            try
            {
                payload = await JsonSerializer.DeserializeAsync<HandoffRequestDto>(
                    http.Request.Body,
                    new JsonSerializerOptions { PropertyNameCaseInsensitive = true },
                    http.RequestAborted);
            }
            catch (JsonException)
            {
                return Results.BadRequest(new { ok = false, message = "invalid json" });
            }
            if (payload is null)
                return Results.BadRequest(new { ok = false, message = "request body is required" });

            HandoffResultDto result = await runtime.AcceptPcHandoffAsync(payload, http.RequestAborted);
            return result.Ok
                ? Results.Json(new { ok = true, message = result.Message })
                : Results.Json(new { ok = false, message = result.Message }, statusCode: 409);
        });

        await app.StartAsync(ct);
        return app;
    }
}
