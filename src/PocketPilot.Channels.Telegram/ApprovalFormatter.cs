using System.Net;
using System.Text.Json;

namespace PocketPilot.Channels.Telegram;

/// <summary>
/// Formats approval requests for Telegram HTML messages.
/// </summary>
public static class ApprovalFormatter
{
    private const int MaxSummary = 2600;
    /// <summary>
    /// Builds the approval heading with source, project, optional session, and tool information.
    /// Dynamic text is HTML-escaped before being placed in Telegram markup.
    /// The tool-input preview is bounded to fit the message body.
    /// </summary>
    public static string BuildHtml(
        string source, string cwd, string toolName, JsonElement input, string? sessionLabel)
    {
        string sourceName = source.Equals("claude", StringComparison.OrdinalIgnoreCase)
            ? "Claude Code"
            : "Codex";
        string project = Path.GetFileName(cwd.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (string.IsNullOrEmpty(project)) project = cwd;

        List<string> lines = new()
        {
            $"<b>Approval needed</b> · {Html(sourceName)}",
            $"<b>Project:</b> <code>{Html(project)}</code>" +
                (string.IsNullOrWhiteSpace(sessionLabel) ? "" : $" · <code>{Html(sessionLabel)}</code>"),
            $"<b>Tool:</b> <code>{Html(toolName)}</code>",
            "",
            $"<pre>{Html(Summary(toolName, input))}</pre>",
        };
        return string.Join('\n', lines);
    }
    /// <summary>
    /// Appends decision status to the original approval card.
    /// The caller supplies already-formatted status markup.
    /// The base card is preserved byte-for-byte before the separator.
    /// </summary>
    public static string WithDecision(string baseHtml, string statusHtml)
        => $"{baseHtml}\n\n{statusHtml}";
    /// <summary>
    /// Extracts a compact preview from command, file, change, and question inputs.
    /// Unrecognized input falls back to formatted JSON when possible.
    /// Preview text is capped at the Telegram-safe summary length.
    /// </summary>
    public static string Summary(string toolName, JsonElement input)
    {
        try
        {
            if (input.ValueKind == JsonValueKind.Object)
            {
                string? command = FirstString(input, "command", "cmd", "script", "code");
                if (command is not null && IsShellTool(toolName))
                    return Truncate(command.Trim(), MaxSummary);

                if (input.TryGetProperty("changes", out JsonElement changes) && changes.ValueKind == JsonValueKind.Array)
                    return Truncate(DescribeChanges(changes), MaxSummary);

                if (input.TryGetProperty("questions", out JsonElement questions) && questions.ValueKind == JsonValueKind.Array)
                    return Truncate(DescribeQuestions(questions), MaxSummary);

                string? path = FirstString(input, "file_path", "path", "notebook_path", "target_file");
                if (path is not null)
                {
                    string? detail = FirstString(input, "new_string", "content", "patch", "old_string");
                    string head = $"{path}\n";
                    return Truncate(detail is null ? head.TrimEnd() : head + detail.Trim(), MaxSummary);
                }

                if (command is not null)
                    return Truncate(command.Trim(), MaxSummary);
            }

            string json = input.ValueKind == JsonValueKind.Undefined
                ? "(no input)"
                : JsonSerializer.Serialize(input, new JsonSerializerOptions { WriteIndented = true });
            return Truncate(json, MaxSummary);
        }
        catch
        {
            return "(could not display tool input)";
        }
    }

    private static bool IsShellTool(string toolName)
        => toolName.Contains("bash", StringComparison.OrdinalIgnoreCase)
           || toolName.Contains("shell", StringComparison.OrdinalIgnoreCase)
           || toolName.Contains("command", StringComparison.OrdinalIgnoreCase)
           || toolName.Contains("powershell", StringComparison.OrdinalIgnoreCase)
           || toolName.Contains("exec", StringComparison.OrdinalIgnoreCase);

    private static string? FirstString(JsonElement obj, params string[] names)
    {
        foreach (string name in names)
        {
            if (obj.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String)
                return value.GetString();
        }
        return null;
    }

    private static string DescribeChanges(JsonElement changes)
    {
        List<string> parts = new();
        foreach (JsonElement change in changes.EnumerateArray())
        {
            if (change.ValueKind != JsonValueKind.Object) continue;
            string path = FirstString(change, "path", "file_path") ?? "(unknown file)";
            string? diff = FirstString(change, "diff", "patch");
            parts.Add(diff is null ? path : $"{path}\n{diff}");
            if (parts.Count >= 6) break;
        }
        return string.Join("\n\n", parts);
    }

    private static string DescribeQuestions(JsonElement questions)
    {
        List<string> parts = new();
        foreach (JsonElement q in questions.EnumerateArray())
        {
            if (q.ValueKind != JsonValueKind.Object) continue;
            string header = FirstString(q, "header", "question") ?? "Question";
            string? body = FirstString(q, "question", "text");
            List<string> options = new();
            if (q.TryGetProperty("options", out JsonElement opts) && opts.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement opt in opts.EnumerateArray())
                {
                    if (opt.ValueKind == JsonValueKind.String) options.Add(opt.GetString()!);
                    else if (opt.ValueKind == JsonValueKind.Object)
                    {
                        string? label = FirstString(opt, "label", "text");
                        if (label is not null) options.Add(label);
                    }
                }
            }
            parts.Add(body is null || body == header
                ? header
                : $"{header}\n{body}" + (options.Count > 0 ? "\nOptions: " + string.Join(", ", options) : ""));
        }
        return parts.Count == 0 ? "(questions)" : string.Join("\n\n", parts);
    }

    private static string Html(string text) => WebUtility.HtmlEncode(text);

    private static string Truncate(string text, int max)
    {
        if (text.Length <= max) return text;
        int cut = max;
        if (cut > 0 && char.IsHighSurrogate(text[cut - 1])) cut--;
        return text[..cut] + "\n... (truncated)";
    }
}
