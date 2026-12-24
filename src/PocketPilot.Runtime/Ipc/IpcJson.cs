using System.Text.Json;
using System.Text.Json.Serialization;

namespace PocketPilot.Runtime.Ipc;

/// <summary>Shared JSON-RPC serializer options and method names for local IPC.</summary>
public static class IpcJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public const string RuntimeStatus = "runtime.status";
    public const string WorkspacesList = "workspaces.list";
    public const string WorkspacesEnsure = "workspaces.ensure";
    public const string SessionsList = "sessions.list";
    public const string SessionsGet = "sessions.get";
    public const string SessionsCreate = "sessions.create";
    public const string SessionsAttach = "sessions.attach";
    public const string SessionsSaved = "sessions.saved";
    public const string SessionsDelete = "sessions.delete";
    public const string TurnsStart = "turns.start";
    public const string TurnsStop = "turns.stop";
    public const string DecisionsList = "decisions.list";
    public const string DecisionsResolveApproval = "decisions.resolveApproval";
    public const string DecisionsResolveQuestion = "decisions.resolveQuestion";
    public const string EventsSubscribe = "events.subscribe";
    public const string EventNotification = "runtime.event";
}
