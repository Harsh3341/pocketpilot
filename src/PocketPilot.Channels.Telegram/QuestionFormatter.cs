using System.Net;
using System.Text;
using PocketPilot.Contracts;

namespace PocketPilot.Channels.Telegram;

/// <summary>
/// Renders structured questions as Telegram HTML.
/// </summary>
public static class QuestionFormatter
{
    /// <summary>
    /// Performs the BuildHeader operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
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
    /// <summary>
    /// Performs the RenderPrompt operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    public static string RenderPrompt(
        string headerHtml, QuestionItemDto question, int index, int total, IReadOnlyCollection<int> picked)
    {
        StringBuilder sb = new();
        sb.Append(headerHtml).Append('\n').Append('\n');
        sb.Append($"<b>Question {index + 1} of {total}</b> · <b>{Html(question.Header)}</b>\n");
        if (!string.Equals(question.Question, question.Header, StringComparison.Ordinal))
            sb.Append(Html(question.Question)).Append('\n');

        if (question.Options.Count > 0)
        {
            sb.Append('\n');
            for (int i = 0; i < question.Options.Count; i++)
            {
                QuestionOptionDto opt = question.Options[i];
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
    /// <summary>
    /// Performs the RenderFinal operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    public static string RenderFinal(
        string headerHtml,
        IReadOnlyList<QuestionItemDto> questions,
        IReadOnlyList<QuestionAnswerDto>? answers,
        string statusHtml)
    {
        Dictionary<string, string> map = new(StringComparer.Ordinal);
        if (answers is not null)
        {
            foreach (QuestionAnswerDto a in answers)
                map[a.Question] = a.Answer;
        }

        StringBuilder sb = new();
        sb.Append(headerHtml).Append('\n').Append('\n');
        foreach (QuestionItemDto q in questions)
        {
            string value = map.TryGetValue(q.Question, out string? ans) && !string.IsNullOrWhiteSpace(ans) ? ans : "—";
            sb.Append($"<b>{Html(q.Header)}:</b> {Html(value)}\n");
        }
        sb.Append('\n').Append(statusHtml);
        return sb.ToString();
    }

    private static string Html(string text) => WebUtility.HtmlEncode(text);
}
