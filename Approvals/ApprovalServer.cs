using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Logging;
using PocketPilot.Handoff;

namespace PocketPilot.Approvals;

/// <summary>Request body sent by the Claude hook.</summary>
public sealed class ApprovalPayload
{
    [JsonPropertyName("source")] public string Source { get; set; } = "claude";
    [JsonPropertyName("cwd")] public string Cwd { get; set; } = "";
    [JsonPropertyName("tool_name")] public string ToolName { get; set; } = "";
    [JsonPropertyName("tool_input")] public JsonElement ToolInput { get; set; }
    [JsonPropertyName("session_id")] public string? SessionId { get; set; }
    [JsonPropertyName("session_label")] public string? SessionLabel { get; set; }
}

/// <summary>Loopback HTTP server used by the Claude permission hook.</summary>
public static class ApprovalServer
{
    /// <summary>Starts the local approval and handoff endpoints and returns the web app.</summary>
    public static async Task<WebApplication> StartAsync(
        AppConfig config,
        ApprovalBroker broker,
        Func<HandoffRequest, Task<HandoffResult>> onHandoff,
        CancellationToken ct)
    {
        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls(config.ApprovalHost);
        builder.Logging.ClearProviders();

        WebApplication app = builder.Build();

        app.MapGet("/health", () => Results.Json(new { ok = true }));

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

            ApprovalRequest request = new ApprovalRequest(
                payload.Source, payload.Cwd, payload.ToolName, payload.ToolInput, payload.SessionLabel);

            if (string.Equals(payload.ToolName, "AskUserQuestion", StringComparison.Ordinal))
            {
                QuestionOutcome? outcome = await broker.AskQuestionsAsync(request, http.RequestAborted);
                return Results.Json(outcome is null
                    ? new { behavior = "deny", message = "Question was not answered in Telegram." }
                    : new
                    {
                        behavior = "answer",
                        answers = outcome.Answers.Select(a => new { question = a.Question, answer = a.Answer }).ToArray(),
                    });
            }

            ApprovalDecision decision = await broker.RequestAsync(request, http.RequestAborted);
            return Results.Json(new { decision = decision == ApprovalDecision.Allow ? "allow" : "deny" });
        });

        app.MapPost("/handoff", async (HttpContext http) =>
        {
            HandoffRequest? payload;
            try
            {
                payload = await JsonSerializer.DeserializeAsync<HandoffRequest>(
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

            HandoffResult result = await onHandoff(payload);
            return result.Ok
                ? Results.Json(new { ok = true, message = result.Message })
                : Results.Json(new { ok = false, message = result.Message }, statusCode: 409);
        });

        await app.StartAsync(ct);
        return app;
    }
}
