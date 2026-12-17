using System.Diagnostics;
using PocketPilot.State;

namespace PocketPilot;

/// <summary>Holds live state for one session while the bot is running.</summary>
public sealed class SessionRuntime(SessionRecord record, Action save)
{
    public SessionRecord Record { get; } = record;
    public bool Busy { get; set; }
    public bool StopRequested { get; set; }
    public Process? ClaudeProcess { get; set; }
    public string? CurrentTurnId { get; set; }
    public object Sync { get; } = new();

    public string Label
    {
        get
        {
            string folder = Path.GetFileName(Record.Cwd.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            return $"{Record.Engine}:{folder} #{Record.Id}";
        }
    }

    /// <summary>Stores the Claude or Codex conversation id and saves it.</summary>
    public void SetEngineSessionId(string id)
    {
        if (string.Equals(Record.EngineSessionId, id, StringComparison.Ordinal)) return;
        lock (Sync) Record.EngineSessionId = id;
        save();
    }
}
