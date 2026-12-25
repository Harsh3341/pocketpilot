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
    public const string SessionsUpdate = "sessions.update";
    public const string SessionsSetPermissionMode = "sessions.setPermissionMode";
    public const string SessionsFork = "sessions.fork";
    public const string SessionsClear = "sessions.clear";
    public const string TurnsStart = "turns.start";
    public const string TurnsQueue = "turns.queue";
    public const string ProviderModels = "providers.models";
    public const string ProviderUsageLimits = "providers.usageLimits";
    public const string TurnsQueueList = "turns.queue.list";
    public const string TurnsQueueCancel = "turns.queue.cancel";
    public const string TurnsList = "turns.list";
    public const string TurnsStop = "turns.stop";
    public const string UsageSession = "usage.session";
    public const string UsageWorkspace = "usage.workspace";
    public const string FilesTree = "files.tree";
    public const string FilesRead = "files.read";
    public const string FilesWrite = "files.write";
    public const string GitStatus = "git.status";
    public const string GitDiff = "git.diff";
    public const string GitCommits = "git.commits";
    public const string GitCommitChanges = "git.commitChanges";
    public const string GitStage = "git.stage";
    public const string GitUnstage = "git.unstage";
    public const string GitCommit = "git.commit";
    public const string GitPush = "git.push";
    public const string GitPrCreate = "git.pr.create";
    public const string GitPrStatus = "git.pr.status";
    public const string WorktreesList = "worktrees.list";
    public const string WorktreesCreate = "worktrees.create";
    public const string WorktreesRemove = "worktrees.remove";
    public const string DecisionsList = "decisions.list";
    public const string DecisionsResolveApproval = "decisions.resolveApproval";
    public const string DecisionsResolveQuestion = "decisions.resolveQuestion";
    public const string ApprovalsRulesList = "approvals.rules.list";
    public const string ApprovalsRulesDelete = "approvals.rules.delete";
    public const string AwayGet = "away.get";
    public const string AwaySet = "away.set";
    public const string AwaySummary = "away.summary";
    public const string OrchestrationReview = "orchestration.review";
    public const string OrchestrationTeam = "orchestration.team";
    public const string VillageGet = "village.get";
    public const string VillageDistrictUpsert = "village.district.upsert";
    public const string VillageDistrictDelete = "village.district.delete";
    public const string VillageRoute = "village.route";
    public const string VillageDispatch = "village.dispatch";
    public const string CredentialsStatus = "credentials.status";
    public const string CredentialsSet = "credentials.set";
    public const string CredentialsDelete = "credentials.delete";
    public const string PluginsList = "plugins.list";
    public const string PluginsCatalog = "plugins.catalog";
    public const string PluginsInstall = "plugins.install";
    public const string PluginsSetEnabled = "plugins.setEnabled";
    public const string PluginsUninstall = "plugins.uninstall";
    public const string SkillsList = "skills.list";
    public const string SkillsSave = "skills.save";
    public const string WorkflowsList = "workflows.list";
    public const string WorkflowsSave = "workflows.save";
    public const string WorkflowsDelete = "workflows.delete";
    public const string WorkflowsRun = "workflows.run";
    public const string WorkflowsRunsList = "workflows.runs.list";
    public const string WorkflowsResume = "workflows.resume";
    public const string WorkflowsCancel = "workflows.cancel";
    public const string EventsSubscribe = "events.subscribe";
    public const string EventNotification = "runtime.event";
}
