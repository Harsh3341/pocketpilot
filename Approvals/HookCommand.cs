using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace PocketPilot.Approvals;

/// <summary>Hook shim that asks the local bridge for a decision.</summary>
public static class HookCommand
{
    /// <summary>Reads hook input, waits for the phone, and prints the hook result.</summary>
    public static async Task<int> RunAsync()
    {
        try
        {
            using StreamReader reader = new StreamReader(Console.OpenStandardInput(), Encoding.UTF8);
            string raw = await reader.ReadToEndAsync();
            if (string.IsNullOrWhiteSpace(raw)) return 0;

            using JsonDocument doc = JsonDocument.Parse(raw);
            JsonElement root = doc.RootElement;
            string cwd = root.TryGetProperty("cwd", out JsonElement c) ? c.GetString() ?? "" : "";
            string toolName = root.TryGetProperty("tool_name", out JsonElement t) ? t.GetString() ?? "" : "";
            string? sessionId = root.TryGetProperty("session_id", out JsonElement s) ? s.GetString() : null;
            JsonElement toolInput = root.TryGetProperty("tool_input", out JsonElement input)
                ? input.Clone()
                : JsonDocument.Parse("{}").RootElement.Clone();

            if (string.Equals(toolName, "AskUserQuestion", StringComparison.Ordinal))
            {
                Console.WriteLine("{\"hookSpecificOutput\":{\"hookEventName\":\"PermissionRequest\",\"decision\":{\"behavior\":\"deny\",\"message\":\"Structured questions are not available in Telegram. Ask in plain text or continue with your best judgment.\"}}}");
                return 0;
            }

            JsonObject payload = new JsonObject
            {
                ["source"] = "claude",
                ["cwd"] = cwd,
                ["tool_name"] = toolName,
                ["tool_input"] = JsonNode.Parse(toolInput.GetRawText()),
                ["session_id"] = sessionId,
            };

            int port = int.TryParse(Environment.GetEnvironmentVariable("APPROVAL_PORT"), out int p) ? p : 8787;
            int timeoutSec = int.TryParse(Environment.GetEnvironmentVariable("APPROVAL_TIMEOUT_SEC"), out int ts) ? ts : 1800;
            using HttpClient http = new HttpClient { Timeout = TimeSpan.FromSeconds(timeoutSec + 120) };
            using StringContent content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json");
            using HttpResponseMessage response = await http.PostAsync($"http://127.0.0.1:{port}/approval", content);
            if (!response.IsSuccessStatusCode) return 0;

            using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            string? decision = body.RootElement.TryGetProperty("decision", out JsonElement d) ? d.GetString() : null;

            if (decision is "allow")
            {
                Console.WriteLine("{\"hookSpecificOutput\":{\"hookEventName\":\"PermissionRequest\",\"decision\":{\"behavior\":\"allow\"}}}");
            }
            else if (decision is "deny")
            {
                Console.WriteLine("{\"hookSpecificOutput\":{\"hookEventName\":\"PermissionRequest\",\"decision\":{\"behavior\":\"deny\",\"message\":\"Denied from Telegram\"}}}");
            }
        }
        catch (Exception ex)
        {
            Log.Debug($"hook failed: {ex.Message}");
        }

        // No output means the normal permission flow continues. In print mode that denies the call.
        return 0;
    }
}
