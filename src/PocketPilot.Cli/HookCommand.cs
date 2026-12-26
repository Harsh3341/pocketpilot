using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using PocketPilot.Core;

namespace PocketPilot.Cli;

/// <summary>
/// Hook shim that asks the local PocketPilot bridge for a permission decision.
/// </summary>
public static class HookCommand
{
    /// <summary>
    /// Reads a Claude hook request from standard input and asks the local bridge for its decision.
    /// Question hooks can return answers through the bridge, while other hooks return approval status.
    /// The command emits the hook response on standard output for Claude Code to consume.
    /// </summary>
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
                string? questionSessionId = sessionId ?? Environment.GetEnvironmentVariable("CLAUDE_CODE_SESSION_ID");
                return await AnswerQuestionsAsync(cwd, questionSessionId, toolInput);
            }

            JsonObject payload = new()
            {
                ["source"] = "claude",
                ["cwd"] = cwd,
                ["tool_name"] = toolName,
                ["tool_input"] = JsonNode.Parse(toolInput.GetRawText()),
                ["session_id"] = sessionId,
            };

            int port = int.TryParse(Environment.GetEnvironmentVariable("APPROVAL_PORT"), out int p) ? p : 8787;
            int timeoutSec = int.TryParse(Environment.GetEnvironmentVariable("APPROVAL_TIMEOUT_SEC"), out int ts) ? ts : 1800;
            using HttpClient http = new() { Timeout = TimeSpan.FromSeconds(timeoutSec + 120) };
            using StringContent content = new(payload.ToJsonString(), Encoding.UTF8, "application/json");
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
                Console.WriteLine("{\"hookSpecificOutput\":{\"hookEventName\":\"PermissionRequest\",\"decision\":{\"behavior\":\"deny\",\"message\":\"Denied in PocketPilot\"}}}");
            }
        }
        catch (Exception ex)
        {
            Log.Debug($"hook failed: {ex.Message}");
        }

        return 0;
    }

    private static async Task<int> AnswerQuestionsAsync(string cwd, string? sessionId, JsonElement toolInput)
    {
        JsonObject payload = new()
        {
            ["source"] = "claude",
            ["cwd"] = cwd,
            ["tool_name"] = "AskUserQuestion",
            ["tool_input"] = JsonNode.Parse(toolInput.GetRawText()),
            ["session_id"] = sessionId,
        };

        int port = int.TryParse(Environment.GetEnvironmentVariable("APPROVAL_PORT"), out int p) ? p : 8787;
        int timeoutSec = int.TryParse(Environment.GetEnvironmentVariable("APPROVAL_TIMEOUT_SEC"), out int ts) ? ts : 1800;
        using HttpClient http = new() { Timeout = TimeSpan.FromSeconds(timeoutSec + 120) };
        using StringContent content = new(payload.ToJsonString(), Encoding.UTF8, "application/json");
        using HttpResponseMessage response = await http.PostAsync($"http://127.0.0.1:{port}/approval", content);
        if (!response.IsSuccessStatusCode) return 0;

        using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        JsonElement root = body.RootElement;
        string? behavior = root.TryGetProperty("behavior", out JsonElement b) ? b.GetString() : null;

        if (behavior == "answer" && root.TryGetProperty("answers", out JsonElement answers) &&
            answers.ValueKind == JsonValueKind.Array)
        {
            JsonObject answerMap = new();
            foreach (JsonElement pair in answers.EnumerateArray())
            {
                if (pair.ValueKind != JsonValueKind.Object) continue;
                string? question = pair.TryGetProperty("question", out JsonElement q) ? q.GetString() : null;
                string? answer = pair.TryGetProperty("answer", out JsonElement a) ? a.GetString() : null;
                if (!string.IsNullOrEmpty(question) && answer is not null)
                    answerMap[question] = answer;
            }

            JsonObject updatedInput = new()
            {
                ["questions"] = JsonNode.Parse(toolInput.GetRawText())?["questions"]?.DeepClone(),
                ["answers"] = answerMap,
            };

            JsonObject output = new()
            {
                ["hookSpecificOutput"] = new JsonObject
                {
                    ["hookEventName"] = "PermissionRequest",
                    ["decision"] = new JsonObject
                    {
                        ["behavior"] = "allow",
                        ["updatedInput"] = updatedInput,
                    },
                },
            };
            Console.WriteLine(output.ToJsonString());
            return 0;
        }

        string message = behavior == "deny" && root.TryGetProperty("message", out JsonElement m)
            ? m.GetString() ?? "Question was not answered."
            : "Question was not answered. Ask in plain text or continue with your best judgment.";
        JsonObject denied = new()
        {
            ["hookSpecificOutput"] = new JsonObject
            {
                ["hookEventName"] = "PermissionRequest",
                ["decision"] = new JsonObject
                {
                    ["behavior"] = "deny",
                    ["message"] = message,
                },
            },
        };
        Console.WriteLine(denied.ToJsonString());
        return 0;
    }
}
