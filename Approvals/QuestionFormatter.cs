using System.Net;
using System.Text;
using System.Text.Json;

namespace PocketPilot.Approvals;

/// <summary>One selectable option of a structured question.</summary>
public sealed record QuestionOption(string Label, string Description);

/// <summary>One structured question asked by a tool.</summary>
public sealed record QuestionItem(string Question, string Header, bool MultiSelect, IReadOnlyList<QuestionOption> Options);

/// <summary>Parses and renders structured questions for Telegram.</summary>
public static class QuestionFormatter
{
    /// <summary>Reads the questions array from AskUserQuestion tool input.</summary>
    public static List<QuestionItem> Parse(JsonElement toolInput)
    {
        List<QuestionItem> questions = new();
        if (toolInput.ValueKind != JsonValueKind.Object ||
            !toolInput.TryGetProperty("questions", out JsonElement array) ||
            array.ValueKind != JsonValueKind.Array)
            return questions;

        foreach (JsonElement q in array.EnumerateArray())
        {
            if (q.ValueKind != JsonValueKind.Object) continue;

            string text = FirstString(q, "question") ?? "";
            string header = FirstString(q, "header") ?? "";
            if (header.Length == 0) header = "Question";
            if (text.Length == 0) text = header;
            bool multi = q.TryGetProperty("multiSelect", out JsonElement ms) && ms.ValueKind == JsonValueKind.True;

            List<QuestionOption> options = new();
            if (q.TryGetProperty("options", out JsonElement opts) && opts.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement opt in opts.EnumerateArray())
                {
                    if (opt.ValueKind == JsonValueKind.String)
                    {
                        string label = opt.GetString() ?? "";
                        if (label.Length > 0) options.Add(new QuestionOption(label, ""));
                    }
                    else if (opt.ValueKind == JsonValueKind.Object)
                    {
                        string label = FirstString(opt, "label", "text") ?? "";
                        if (label.Length == 0) continue;
                        options.Add(new QuestionOption(label, FirstString(opt, "description", "detail") ?? ""));
                    }
                }
            }

            questions.Add(new QuestionItem(text, header, multi, options));
        }
        return questions;
    }

    /// <summary>Builds the shared project header for question messages.</summary>
    public static string BuildHeader(string source, string cwd, string? sessionLabel)
    {
        string sourceName = source.Equals("claude", StringComparison.OrdinalIgnoreCase)
            ? "Claude Code"
            : "Codex";
        string project = Path.GetFileName(cwd.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (string.IsNullOrEmpty(project)) project = cwd;

        string projectLine = $"<b>Project:</b> <code>{Html(project)}</code>" +
            (string.IsNullOrWhiteSpace(sessionLabel) ? "" : $" · <code>{Html(sessionLabel)}</code>");
        return $"<b>Question from {Html(sourceName)}</b>\n{projectLine}";
    }

    /// <summary>Renders one question and its options as Telegram HTML.</summary>
    public static string RenderPrompt(
        string headerHtml, QuestionItem question, int index, int total, IReadOnlyCollection<int> picked)
    {
        StringBuilder sb = new();
        sb.Append(headerHtml).Append('\n');
        sb.Append('\n');
        sb.Append($"<b>Question {index + 1} of {total}</b> · <b>{Html(question.Header)}</b>\n");
        if (!string.Equals(question.Question, question.Header, StringComparison.Ordinal))
            sb.Append(Html(question.Question)).Append('\n');

        if (question.Options.Count > 0)
        {
            sb.Append('\n');
            for (int i = 0; i < question.Options.Count; i++)
            {
                QuestionOption opt = question.Options[i];
                string marker = question.MultiSelect && picked.Contains(i) ? "✓ " : "";
                sb.Append($"{marker}{i + 1}. <b>{Html(opt.Label)}</b>");
                if (!string.IsNullOrWhiteSpace(opt.Description))
                    sb.Append($" — {Html(opt.Description)}");
                sb.Append('\n');
            }
        }

        if (question.MultiSelect)
            sb.Append("\nSelect one or more, then tap Done.");

        return sb.ToString().TrimEnd();
    }

    /// <summary>Renders the final message with the chosen answers and status.</summary>
    public static string RenderFinal(
        string headerHtml,
        IReadOnlyList<QuestionItem> questions,
        IReadOnlyList<string?> answers,
        string statusHtml)
    {
        StringBuilder sb = new();
        sb.Append(headerHtml).Append('\n').Append('\n');
        for (int i = 0; i < questions.Count; i++)
        {
            string value = string.IsNullOrWhiteSpace(answers[i]) ? "—" : answers[i]!;
            sb.Append($"<b>{Html(questions[i].Header)}:</b> {Html(value)}\n");
        }
        sb.Append('\n').Append(statusHtml);
        return sb.ToString();
    }

    /// <summary>Returns the first string field found.</summary>
    private static string? FirstString(JsonElement obj, params string[] names)
    {
        foreach (string name in names)
        {
            if (obj.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String)
                return value.GetString();
        }
        return null;
    }

    /// <summary>Escapes text for Telegram HTML mode.</summary>
    private static string Html(string text) => WebUtility.HtmlEncode(text);
}
