using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Logging;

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
    /// <summary>Starts the local approval endpoint and returns the web app.</summary>
    public static async Task<WebApplication> StartAsync(
        AppConfig config, ApprovalBroker broker, CancellationToken ct)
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

            ApprovalDecision decision = await broker.RequestAsync(request, http.RequestAborted);
            return Results.Json(new { decision = decision == ApprovalDecision.Allow ? "allow" : "deny" });
        });

        await app.StartAsync(ct);
        return app;
    }
}
