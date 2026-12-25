using System.Text.Json;
using System.Text.Json.Serialization;
using PocketPilot.Contracts;
using PocketPilot.Core;

namespace PocketPilot.Runtime.Persistence;

/// <summary>
/// Idempotently migrates legacy .data/state.json records into SQLite with backup.
/// </summary>
public static class LegacyJsonMigrator
{
    private const string MigrationKey = "legacy_state_json_v1";

    private sealed class LegacySessionRecord
    {
        [JsonPropertyName("id")] public string Id { get; set; } = "";
        [JsonPropertyName("engine")] public string Engine { get; set; } = "claude";
        [JsonPropertyName("cwd")] public string Cwd { get; set; } = "";
        [JsonPropertyName("engineSessionId")] public string? EngineSessionId { get; set; }
        [JsonPropertyName("title")] public string Title { get; set; } = "";
        [JsonPropertyName("createdAt")] public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    }

    private sealed class LegacyChatState
    {
        [JsonPropertyName("activeId")] public string? ActiveId { get; set; }
        [JsonPropertyName("sessions")] public List<LegacySessionRecord> Sessions { get; set; } = [];
    }

    private sealed class LegacyBotState
    {
        [JsonPropertyName("chats")] public Dictionary<string, LegacyChatState> Chats { get; set; } = new();
    }
    /// <summary>
    /// Carries MigrationResult data between PocketPilot components.
    /// Its members form a serialized or in-process contract for callers.
    /// </summary>
    public sealed record MigrationResult(bool Migrated, int ImportedSessions, string? BackupPath);

    /// <summary>
    /// Migrates state.json into SQLite once, creating a backup before importing.
    /// </summary>
    public static MigrationResult MigrateIfNeeded(string dataDir, SqliteSessionStore store)
    {
        if (store.GetMetadata(MigrationKey) is not null)
            return new MigrationResult(false, 0, null);

        string jsonPath = Path.Combine(Path.GetFullPath(dataDir), "state.json");
        if (!File.Exists(jsonPath))
        {
            store.SetMetadata(MigrationKey, "no-legacy-file");
            return new MigrationResult(false, 0, null);
        }

        string backupPath = jsonPath + ".bak";
        if (File.Exists(backupPath))
            backupPath = $"{jsonPath}.bak-{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}";
        File.Copy(jsonPath, backupPath, overwrite: false);

        LegacyBotState? state;
        try
        {
            state = JsonSerializer.Deserialize<LegacyBotState>(File.ReadAllText(jsonPath));
        }
        catch (Exception ex)
        {
            Log.Error($"Could not parse legacy state file {jsonPath}: {ex.Message}. Backup saved at {backupPath}.");
            store.SetMetadata(MigrationKey, "corrupt:" + DateTimeOffset.UtcNow.ToString("O"));
            return new MigrationResult(false, 0, backupPath);
        }

        if (state is null || state.Chats.Count == 0)
        {
            store.SetMetadata(MigrationKey, "empty:" + DateTimeOffset.UtcNow.ToString("O"));
            return new MigrationResult(true, 0, backupPath);
        }

        int imported = 0;
        foreach ((string chatId, LegacyChatState chat) in state.Chats)
        {
            foreach (LegacySessionRecord legacy in chat.Sessions)
            {
                if (string.IsNullOrWhiteSpace(legacy.Cwd)) continue;
                string provider = string.IsNullOrWhiteSpace(legacy.Engine) ? "claude" : legacy.Engine.Trim().ToLowerInvariant();

                SessionDto? existing = null;
                if (!string.IsNullOrWhiteSpace(legacy.EngineSessionId))
                    existing = store.FindSessionByEngineId(provider, legacy.EngineSessionId);
                if (existing is null && !string.IsNullOrWhiteSpace(legacy.Id))
                    existing = store.GetSession(legacy.Id);

                SessionDto session;
                if (existing is not null)
                {
                    session = existing;
                }
                else
                {
                    WorkspaceDto workspace = store.EnsureWorkspace(legacy.Cwd);
                    session = store.CreateSession(
                        workspace.Id,
                        provider,
                        legacy.Cwd,
                        legacy.EngineSessionId,
                        legacy.Title,
                        preferredShortId: legacy.Id,
                        createdAt: legacy.CreatedAt);
                    imported++;
                }

                bool isActive = !string.IsNullOrWhiteSpace(chat.ActiveId) &&
                    string.Equals(chat.ActiveId, legacy.Id, StringComparison.OrdinalIgnoreCase);
                store.BindChannelSession("telegram", chatId, session.Id, setActive: isActive);
            }
        }

        store.SetMetadata(MigrationKey, $"migrated:{imported}:{DateTimeOffset.UtcNow:O}");
        Log.Info($"Migrated {imported} legacy session(s) from state.json to SQLite (backup: {backupPath}).");
        return new MigrationResult(true, imported, backupPath);
    }
}
