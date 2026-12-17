using System.Text.Json;
using System.Text.Json.Serialization;

namespace PocketPilot.State;

/// <summary>A session known to the bot.</summary>
public sealed class SessionRecord
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("engine")] public string Engine { get; set; } = "claude";
    [JsonPropertyName("cwd")] public string Cwd { get; set; } = "";
    [JsonPropertyName("engineSessionId")] public string? EngineSessionId { get; set; }
    [JsonPropertyName("title")] public string Title { get; set; } = "";
    [JsonPropertyName("createdAt")] public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>Sessions and active selection for one chat.</summary>
public sealed class ChatState
{
    [JsonPropertyName("activeId")] public string? ActiveId { get; set; }
    [JsonPropertyName("sessions")] public List<SessionRecord> Sessions { get; set; } = [];
}

/// <summary>Top-level persisted state.</summary>
public sealed class BotState
{
    [JsonPropertyName("chats")] public Dictionary<string, ChatState> Chats { get; set; } = new();
}

/// <summary>Persists bot sessions and the active session per chat.</summary>
public sealed class SessionStore
{
    private readonly string _path;
    private readonly object _lock = new();
    private BotState _state = new();

    public SessionStore(string dataDir)
    {
        Directory.CreateDirectory(dataDir);
        _path = Path.Combine(dataDir, "state.json");
        Load();
    }

    /// <summary>Returns the state for a chat, creating it if needed.</summary>
    public ChatState ForChat(string chatId)
    {
        lock (_lock)
        {
            if (!_state.Chats.TryGetValue(chatId, out ChatState? chat))
            {
                chat = new ChatState();
                _state.Chats[chatId] = chat;
            }
            return chat;
        }
    }

    /// <summary>Writes the current state to disk atomically.</summary>
    public void Save()
    {
        string json;
        lock (_lock) json = JsonSerializer.Serialize(_state, new JsonSerializerOptions { WriteIndented = true });

        string temp = _path + ".tmp";
        File.WriteAllText(temp, json);
        File.Move(temp, _path, overwrite: true);
    }

    /// <summary>Loads persisted state and backs up a corrupt file.</summary>
    private void Load()
    {
        if (!File.Exists(_path)) return;
        try
        {
            BotState? loaded = JsonSerializer.Deserialize<BotState>(File.ReadAllText(_path));
            if (loaded is not null) _state = loaded;
        }
        catch (Exception ex)
        {
            Log.Error($"Could not read state file {_path}: {ex.Message}. Starting with empty state.");
            string backup = _path + ".corrupt-" + DateTimeOffset.Now.ToUnixTimeSeconds();
            try { File.Move(_path, backup); } catch { /* best effort */ }
        }
    }
}
