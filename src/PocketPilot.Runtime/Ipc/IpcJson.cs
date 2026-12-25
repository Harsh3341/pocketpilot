using System.Text.Json;
using System.Text.Json.Serialization;

namespace PocketPilot.Runtime.Ipc;

/// <summary>
/// Shared JSON-RPC serializer options and method names for local IPC.
/// </summary>
public static class IpcJson
{
    /// <summary>
    /// Gets, sets, or exposes the Options member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };
    /// <summary>
    /// Gets, sets, or exposes the RuntimeStatus member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public const string RuntimeStatus = "runtime.status";
    /// <summary>
    /// Gets, sets, or exposes the WorkspacesList member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public const string WorkspacesList = "workspaces.list";
    /// <summary>
    /// Gets, sets, or exposes the WorkspacesEnsure member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public const string WorkspacesEnsure = "workspaces.ensure";
    /// <summary>
    /// Gets, sets, or exposes the SessionsList member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public const string SessionsList = "sessions.list";
    /// <summary>
    /// Gets, sets, or exposes the SessionsGet member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public const string SessionsGet = "sessions.get";
    /// <summary>
    /// Gets, sets, or exposes the SessionsCreate member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public const string SessionsCreate = "sessions.create";
    /// <summary>
    /// Gets, sets, or exposes the SessionsAttach member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public const string SessionsAttach = "sessions.attach";
    /// <summary>
    /// Gets, sets, or exposes the SessionsSaved member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public const string SessionsSaved = "sessions.saved";
    /// <summary>
    /// Gets, sets, or exposes the SessionsDelete member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public const string SessionsDelete = "sessions.delete";
    /// <summary>
    /// Gets, sets, or exposes the SessionsUpdate member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public const string SessionsUpdate = "sessions.update";
    /// <summary>
    /// Gets, sets, or exposes the SessionsSetPermissionMode member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public const string SessionsSetPermissionMode = "sessions.setPermissionMode";
    public const string SessionsSetTaskMode = "sessions.setTaskMode";
    public const string PlansGet = "plans.get";
    public const string PlansSave = "plans.save";
    /// <summary>
    /// Gets, sets, or exposes the SessionsFork member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public const string SessionsFork = "sessions.fork";
    /// <summary>
    /// Gets, sets, or exposes the SessionsClear member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public const string SessionsClear = "sessions.clear";
    /// <summary>
    /// Gets, sets, or exposes the TurnsStart member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public const string TurnsStart = "turns.start";
    /// <summary>
    /// Gets, sets, or exposes the TurnsQueue member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public const string TurnsQueue = "turns.queue";
    /// <summary>
    /// Gets, sets, or exposes the ProviderModels member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public const string ProviderModels = "providers.models";
    /// <summary>
    /// Gets, sets, or exposes the ProviderUsageLimits member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public const string ProviderUsageLimits = "providers.usageLimits";
    /// <summary>
    /// Gets, sets, or exposes the TurnsQueueList member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public const string TurnsQueueList = "turns.queue.list";
    /// <summary>
    /// Gets, sets, or exposes the TurnsQueueCancel member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public const string TurnsQueueCancel = "turns.queue.cancel";
    /// <summary>
    /// Gets, sets, or exposes the TurnsList member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public const string TurnsList = "turns.list";
    /// <summary>
    /// Gets, sets, or exposes the TurnsStop member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public const string TurnsStop = "turns.stop";
    /// <summary>
    /// Gets, sets, or exposes the UsageSession member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public const string UsageSession = "usage.session";
    /// <summary>
    /// Gets, sets, or exposes the UsageWorkspace member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public const string UsageWorkspace = "usage.workspace";
    /// <summary>
    /// Gets, sets, or exposes the FilesTree member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public const string FilesTree = "files.tree";
    /// <summary>
    /// Gets, sets, or exposes the FilesRead member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public const string FilesRead = "files.read";
    /// <summary>
    /// Gets, sets, or exposes the FilesWrite member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public const string FilesWrite = "files.write";
    /// <summary>
    /// Gets, sets, or exposes the GitStatus member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public const string GitStatus = "git.status";
    /// <summary>
    /// Gets, sets, or exposes the GitDiff member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public const string GitDiff = "git.diff";
    /// <summary>
    /// Gets, sets, or exposes the GitCommits member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public const string GitCommits = "git.commits";
    /// <summary>
    /// Gets, sets, or exposes the GitCommitChanges member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public const string GitCommitChanges = "git.commitChanges";
    /// <summary>
    /// Gets, sets, or exposes the GitStage member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public const string GitStage = "git.stage";
    /// <summary>
    /// Gets, sets, or exposes the GitUnstage member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public const string GitUnstage = "git.unstage";
    /// <summary>
    /// Gets, sets, or exposes the GitCommit member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public const string GitCommit = "git.commit";
    /// <summary>
    /// Gets, sets, or exposes the GitPush member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public const string GitPush = "git.push";
    /// <summary>
    /// Gets, sets, or exposes the GitPrCreate member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public const string GitPrCreate = "git.pr.create";
    /// <summary>
    /// Gets, sets, or exposes the GitPrStatus member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public const string GitPrStatus = "git.pr.status";
    public const string GitPrFeedback = "git.pr.feedback";
    /// <summary>
    /// Gets, sets, or exposes the WorktreesList member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public const string WorktreesList = "worktrees.list";
    /// <summary>
    /// Gets, sets, or exposes the WorktreesCreate member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public const string WorktreesCreate = "worktrees.create";
    /// <summary>
    /// Gets, sets, or exposes the WorktreesRemove member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public const string WorktreesRemove = "worktrees.remove";
    public const string CheckpointsCreate = "checkpoints.create";
    public const string CheckpointsList = "checkpoints.list";
    public const string CheckpointsRestore = "checkpoints.restore";
    /// <summary>
    /// Gets, sets, or exposes the DecisionsList member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public const string DecisionsList = "decisions.list";
    /// <summary>
    /// Gets, sets, or exposes the DecisionsResolveApproval member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public const string DecisionsResolveApproval = "decisions.resolveApproval";
    /// <summary>
    /// Gets, sets, or exposes the DecisionsResolveQuestion member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public const string DecisionsResolveQuestion = "decisions.resolveQuestion";
    /// <summary>
    /// Gets, sets, or exposes the ApprovalsRulesList member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public const string ApprovalsRulesList = "approvals.rules.list";
    /// <summary>
    /// Gets, sets, or exposes the ApprovalsRulesDelete member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public const string ApprovalsRulesDelete = "approvals.rules.delete";
    /// <summary>
    /// Gets, sets, or exposes the AwayGet member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public const string AwayGet = "away.get";
    /// <summary>
    /// Gets, sets, or exposes the AwaySet member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public const string AwaySet = "away.set";
    /// <summary>
    /// Gets, sets, or exposes the AwaySummary member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public const string AwaySummary = "away.summary";
    /// <summary>
    /// Gets, sets, or exposes the OrchestrationReview member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public const string OrchestrationReview = "orchestration.review";
    /// <summary>
    /// Gets, sets, or exposes the OrchestrationTeam member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public const string OrchestrationTeam = "orchestration.team";
    /// <summary>
    /// Gets, sets, or exposes the VillageGet member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public const string VillageGet = "village.get";
    /// <summary>
    /// Gets, sets, or exposes the VillageDistrictUpsert member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public const string VillageDistrictUpsert = "village.district.upsert";
    /// <summary>
    /// Gets, sets, or exposes the VillageDistrictDelete member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public const string VillageDistrictDelete = "village.district.delete";
    /// <summary>
    /// Gets, sets, or exposes the VillageRoute member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public const string VillageRoute = "village.route";
    /// <summary>
    /// Gets, sets, or exposes the VillageDispatch member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public const string VillageDispatch = "village.dispatch";
    /// <summary>
    /// Gets, sets, or exposes the CredentialsStatus member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public const string CredentialsStatus = "credentials.status";
    /// <summary>
    /// Gets, sets, or exposes the CredentialsSet member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public const string CredentialsSet = "credentials.set";
    /// <summary>
    /// Gets, sets, or exposes the CredentialsDelete member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public const string CredentialsDelete = "credentials.delete";
    /// <summary>
    /// Gets, sets, or exposes the PluginsList member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public const string PluginsList = "plugins.list";
    /// <summary>
    /// Gets, sets, or exposes the PluginsCatalog member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public const string PluginsCatalog = "plugins.catalog";
    /// <summary>
    /// Gets, sets, or exposes the PluginsInstall member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public const string PluginsInstall = "plugins.install";
    /// <summary>
    /// Gets, sets, or exposes the PluginsSetEnabled member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public const string PluginsSetEnabled = "plugins.setEnabled";
    /// <summary>
    /// Gets, sets, or exposes the PluginsUninstall member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public const string PluginsUninstall = "plugins.uninstall";
    /// <summary>
    /// Gets, sets, or exposes the SkillsList member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public const string SkillsList = "skills.list";
    /// <summary>
    /// Gets, sets, or exposes the SkillsSave member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public const string SkillsSave = "skills.save";
    /// <summary>
    /// Gets, sets, or exposes the WorkflowsList member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public const string WorkflowsList = "workflows.list";
    /// <summary>
    /// Gets, sets, or exposes the WorkflowsSave member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public const string WorkflowsSave = "workflows.save";
    /// <summary>
    /// Gets, sets, or exposes the WorkflowsDelete member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public const string WorkflowsDelete = "workflows.delete";
    /// <summary>
    /// Gets, sets, or exposes the WorkflowsRun member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public const string WorkflowsRun = "workflows.run";
    /// <summary>
    /// Gets, sets, or exposes the WorkflowsRunsList member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public const string WorkflowsRunsList = "workflows.runs.list";
    /// <summary>
    /// Gets, sets, or exposes the WorkflowsResume member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public const string WorkflowsResume = "workflows.resume";
    /// <summary>
    /// Gets, sets, or exposes the WorkflowsCancel member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public const string WorkflowsCancel = "workflows.cancel";
    /// <summary>
    /// Gets, sets, or exposes the EventsSubscribe member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public const string EventsSubscribe = "events.subscribe";
    /// <summary>
    /// Gets, sets, or exposes the EventNotification member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public const string EventNotification = "runtime.event";
}
