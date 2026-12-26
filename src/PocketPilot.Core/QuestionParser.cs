using System.Text.Json;
using PocketPilot.Contracts;

namespace PocketPilot.Core;

/// <summary>
/// Parses structured questions from Claude AskUserQuestion and Codex request_user_input payloads.
/// </summary>
public static class QuestionParser
{
    /// <summary>
    /// Reads supported question and option fields from a provider tool-input object.
    /// Handles the question shapes used by Claude and Codex and normalizes them to shared DTOs.
    /// Missing or malformed question arrays produce an empty result, and secret metadata is preserved.
    /// </summary>
    /// <param name="toolInput">The JSON tool input containing an optional <c>questions</c> array.</param>
    /// <returns>Questions normalized for the shared runtime contract.</returns>
    public static List<QuestionItemDto> Parse(JsonElement toolInput)
    {
        List<QuestionItemDto> questions = new();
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
            bool isSecret = q.TryGetProperty("isSecret", out JsonElement sec) && sec.ValueKind == JsonValueKind.True;

            List<QuestionOptionDto> options = new();
            if (q.TryGetProperty("options", out JsonElement opts) && opts.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement opt in opts.EnumerateArray())
                {
                    if (opt.ValueKind == JsonValueKind.String)
                    {
                        string label = opt.GetString() ?? "";
                        if (label.Length > 0) options.Add(new QuestionOptionDto(label, ""));
                    }
                    else if (opt.ValueKind == JsonValueKind.Object)
                    {
                        string label = FirstString(opt, "label", "text") ?? "";
                        if (label.Length == 0) continue;
                        options.Add(new QuestionOptionDto(label, FirstString(opt, "description", "detail") ?? ""));
                    }
                }
            }

            questions.Add(new QuestionItemDto(text, header, multi, options, isSecret));
        }
        return questions;
    }

    private static string? FirstString(JsonElement obj, params string[] names)
    {
        foreach (string name in names)
        {
            if (obj.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String)
                return value.GetString();
        }
        return null;
    }
}
