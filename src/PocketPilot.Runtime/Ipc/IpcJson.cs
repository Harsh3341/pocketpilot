using System.Text.Json;
using System.Text.Json.Serialization;

namespace PocketPilot.Runtime.Ipc;

/// <summary>
/// Shared JSON-RPC serializer settings and method names for local IPC.
/// Keeping identifiers here ensures both ends use the same wire contract.
/// DTO properties use camel-case names and null values are omitted when writing.
/// </summary>
public static class IpcJson
{
    /// <summary>
    /// Defines serializer settings shared by both IPC endpoints.
    /// </summary>
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };
    /// <summary>
    /// Defines the JSON-RPC method identifier 'runtime.status' for runtime status requests.
    /// </summary>
    public const string RuntimeStatus = "runtime.status";
    /// <summary>
    /// Defines the JSON-RPC method identifier 'workspaces.list' for workspaces list requests.
    /// </summary>
    public const string WorkspacesList = "workspaces.list";
    /// <summary>
    /// Defines the JSON-RPC method identifier 'workspaces.ensure' for workspaces ensure requests.
    /// </summary>
    public const string WorkspacesEnsure = "workspaces.ensure";
    public const string MissionsCreate = "missions.create";
    public const string MissionsWrapSession = "missions.wrapSession";
    public const string MissionsList = "missions.list";
    public const string MissionsGet = "missions.get";
    public const string MissionsEvents = "missions.events";
    public const string MissionsCandidate = "missions.candidate";
    public const string MissionsIntegrationCreate = "missions.integration.create";
    public const string MissionsVerificationRecord = "missions.verification.record";
    public const string MissionsVerificationRun = "missions.verification.run";
    public const string MissionsVerificationCancel = "missions.verification.cancel";
    public const string MissionsCandidateApproval = "missions.candidate.approval";
    public const string MissionsCandidateApply = "missions.candidate.apply";
    public const string MissionsFindingList = "missions.findings.list";
    public const string MissionsFindingAdd = "missions.findings.add";
    public const string MissionsFindingRemove = "missions.findings.remove";
    public const string MissionsTasksAdd = "missions.tasks.add";
    public const string MissionsContextInspect = "missions.context.inspect";
    public const string MissionsContextAdd = "missions.context.add";
    public const string MissionsContextCorrect = "missions.context.correct";
    public const string MissionsContextRemove = "missions.context.remove";
    public const string MissionsPlanValidate = "missions.plan.validate";
    public const string MissionsPlanPropose = "missions.plan.propose";
    public const string MissionsPlanApply = "missions.plan.apply";
    public const string MissionsTasksStart = "missions.tasks.start";
    public const string MissionsTasksCancel = "missions.tasks.cancel";
    public const string MissionsDiff = "missions.diff";
    public const string MissionsPause = "missions.pause";
    public const string MissionsResume = "missions.resume";
    /// <summary>
    /// Defines the JSON-RPC method identifier 'sessions.list' for sessions list requests.
    /// </summary>
    public const string SessionsList = "sessions.list";
    /// <summary>
    /// Defines the JSON-RPC method identifier 'sessions.get' for sessions get requests.
    /// </summary>
    public const string SessionsGet = "sessions.get";
    /// <summary>
    /// Defines the JSON-RPC method identifier 'sessions.create' for sessions create requests.
    /// </summary>
    public const string SessionsCreate = "sessions.create";
    /// <summary>
    /// Defines the JSON-RPC method identifier 'sessions.attach' for sessions attach requests.
    /// </summary>
    public const string SessionsAttach = "sessions.attach";
    /// <summary>
    /// Defines the JSON-RPC method identifier 'sessions.saved' for sessions saved requests.
    /// </summary>
    public const string SessionsSaved = "sessions.saved";
    /// <summary>
    /// Defines the JSON-RPC method identifier 'sessions.delete' for sessions delete requests.
    /// </summary>
    public const string SessionsDelete = "sessions.delete";
    /// <summary>
    /// Defines the JSON-RPC method identifier 'sessions.update' for sessions update requests.
    /// </summary>
    public const string SessionsUpdate = "sessions.update";
    /// <summary>
    /// Defines the JSON-RPC method identifier 'sessions.setPermissionMode' for sessions setPermissionMode requests.
    /// </summary>
    public const string SessionsSetPermissionMode = "sessions.setPermissionMode";
    public const string SessionsSetTaskMode = "sessions.setTaskMode";
    public const string PlansGet = "plans.get";
    public const string PlansSave = "plans.save";
    /// <summary>
    /// Defines the JSON-RPC method identifier 'sessions.fork' for sessions fork requests.
    /// </summary>
    public const string SessionsFork = "sessions.fork";
    /// <summary>
    /// Defines the JSON-RPC method identifier 'sessions.clear' for sessions clear requests.
    /// </summary>
    public const string SessionsClear = "sessions.clear";
    /// <summary>
    /// Defines the JSON-RPC method identifier 'turns.start' for turns start requests.
    /// </summary>
    public const string TurnsStart = "turns.start";
    /// <summary>
    /// Defines the JSON-RPC method identifier 'turns.queue' for turns queue requests.
    /// </summary>
    public const string TurnsQueue = "turns.queue";
    /// <summary>
    /// Defines the JSON-RPC method identifier 'providers.models' for providers models requests.
    /// </summary>
    public const string ProviderModels = "providers.models";
    /// <summary>
    /// Defines the JSON-RPC method identifier 'providers.usageLimits' for providers usageLimits requests.
    /// </summary>
    public const string ProviderUsageLimits = "providers.usageLimits";
    /// <summary>
    /// Defines the JSON-RPC method identifier 'turns.queue.list' for turns queue list requests.
    /// </summary>
    public const string TurnsQueueList = "turns.queue.list";
    /// <summary>
    /// Defines the JSON-RPC method identifier 'turns.queue.cancel' for turns queue cancel requests.
    /// </summary>
    public const string TurnsQueueCancel = "turns.queue.cancel";
    /// <summary>
    /// Defines the JSON-RPC method identifier 'turns.list' for turns list requests.
    /// </summary>
    public const string TurnsList = "turns.list";
    /// <summary>
    /// Defines the JSON-RPC method identifier 'turns.stop' for turns stop requests.
    /// </summary>
    public const string TurnsStop = "turns.stop";
    /// <summary>
    /// Defines the JSON-RPC method identifier 'usage.session' for usage session requests.
    /// </summary>
    public const string UsageSession = "usage.session";
    /// <summary>
    /// Defines the JSON-RPC method identifier 'usage.workspace' for usage workspace requests.
    /// </summary>
    public const string UsageWorkspace = "usage.workspace";
    /// <summary>
    /// Defines the JSON-RPC method identifier 'files.tree' for files tree requests.
    /// </summary>
    public const string FilesTree = "files.tree";
    /// <summary>
    /// Defines the JSON-RPC method identifier 'files.read' for files read requests.
    /// </summary>
    public const string FilesRead = "files.read";
    /// <summary>
    /// Defines the JSON-RPC method identifier 'files.write' for files write requests.
    /// </summary>
    public const string FilesWrite = "files.write";
    /// <summary>
    /// Defines the JSON-RPC method identifier 'git.status' for git status requests.
    /// </summary>
    public const string GitStatus = "git.status";
    /// <summary>
    /// Defines the JSON-RPC method identifier 'git.diff' for git diff requests.
    /// </summary>
    public const string GitDiff = "git.diff";
    /// <summary>
    /// Defines the JSON-RPC method identifier 'git.commits' for git commits requests.
    /// </summary>
    public const string GitCommits = "git.commits";
    /// <summary>
    /// Defines the JSON-RPC method identifier 'git.commitChanges' for git commitChanges requests.
    /// </summary>
    public const string GitCommitChanges = "git.commitChanges";
    /// <summary>
    /// Defines the JSON-RPC method identifier 'git.stage' for git stage requests.
    /// </summary>
    public const string GitStage = "git.stage";
    /// <summary>
    /// Defines the JSON-RPC method identifier 'git.unstage' for git unstage requests.
    /// </summary>
    public const string GitUnstage = "git.unstage";
    /// <summary>
    /// Defines the JSON-RPC method identifier 'git.commit' for git commit requests.
    /// </summary>
    public const string GitCommit = "git.commit";
    /// <summary>
    /// Defines the JSON-RPC method identifier 'git.push' for git push requests.
    /// </summary>
    public const string GitPush = "git.push";
    /// <summary>
    /// Defines the JSON-RPC method identifier 'git.pr.create' for git pr create requests.
    /// </summary>
    public const string GitPrCreate = "git.pr.create";
    /// <summary>
    /// Defines the JSON-RPC method identifier 'git.pr.status' for git pr status requests.
    /// </summary>
    public const string GitPrStatus = "git.pr.status";
    public const string GitPrFeedback = "git.pr.feedback";
    /// <summary>
    /// Defines the JSON-RPC method identifier 'worktrees.list' for worktrees list requests.
    /// </summary>
    public const string WorktreesList = "worktrees.list";
    /// <summary>
    /// Defines the JSON-RPC method identifier 'worktrees.create' for worktrees create requests.
    /// </summary>
    public const string WorktreesCreate = "worktrees.create";
    /// <summary>
    /// Defines the JSON-RPC method identifier 'worktrees.remove' for worktrees remove requests.
    /// </summary>
    public const string WorktreesRemove = "worktrees.remove";
    public const string CheckpointsCreate = "checkpoints.create";
    public const string CheckpointsList = "checkpoints.list";
    public const string CheckpointsRestore = "checkpoints.restore";
    /// <summary>
    /// Defines the JSON-RPC method identifier 'decisions.list' for decisions list requests.
    /// </summary>
    public const string DecisionsList = "decisions.list";
    /// <summary>
    /// Defines the JSON-RPC method identifier 'decisions.resolveApproval' for decisions resolveApproval requests.
    /// </summary>
    public const string DecisionsResolveApproval = "decisions.resolveApproval";
    /// <summary>
    /// Defines the JSON-RPC method identifier 'decisions.resolveQuestion' for decisions resolveQuestion requests.
    /// </summary>
    public const string DecisionsResolveQuestion = "decisions.resolveQuestion";
    /// <summary>
    /// Defines the JSON-RPC method identifier 'approvals.rules.list' for approvals rules list requests.
    /// </summary>
    public const string ApprovalsRulesList = "approvals.rules.list";
    /// <summary>
    /// Defines the JSON-RPC method identifier 'approvals.rules.delete' for approvals rules delete requests.
    /// </summary>
    public const string ApprovalsRulesDelete = "approvals.rules.delete";
    /// <summary>
    /// Defines the JSON-RPC method identifier 'away.get' for away get requests.
    /// </summary>
    public const string AwayGet = "away.get";
    /// <summary>
    /// Defines the JSON-RPC method identifier 'away.set' for away set requests.
    /// </summary>
    public const string AwaySet = "away.set";
    /// <summary>
    /// Defines the JSON-RPC method identifier 'away.summary' for away summary requests.
    /// </summary>
    public const string AwaySummary = "away.summary";
    /// <summary>
    /// Defines the JSON-RPC method identifier 'orchestration.review' for orchestration review requests.
    /// </summary>
    public const string OrchestrationReview = "orchestration.review";
    /// <summary>
    /// Defines the JSON-RPC method identifier 'orchestration.team' for orchestration team requests.
    /// </summary>
    public const string OrchestrationTeam = "orchestration.team";
    /// <summary>
    /// Defines the JSON-RPC method identifier 'village.get' for village get requests.
    /// </summary>
    public const string VillageGet = "village.get";
    /// <summary>
    /// Defines the JSON-RPC method identifier 'village.district.upsert' for village district upsert requests.
    /// </summary>
    public const string VillageDistrictUpsert = "village.district.upsert";
    /// <summary>
    /// Defines the JSON-RPC method identifier 'village.district.delete' for village district delete requests.
    /// </summary>
    public const string VillageDistrictDelete = "village.district.delete";
    /// <summary>
    /// Defines the JSON-RPC method identifier 'village.route' for village route requests.
    /// </summary>
    public const string VillageRoute = "village.route";
    /// <summary>
    /// Defines the JSON-RPC method identifier 'village.dispatch' for village dispatch requests.
    /// </summary>
    public const string VillageDispatch = "village.dispatch";
    /// <summary>
    /// Defines the JSON-RPC method identifier 'credentials.status' for credentials status requests.
    /// </summary>
    public const string CredentialsStatus = "credentials.status";
    /// <summary>
    /// Defines the JSON-RPC method identifier 'credentials.set' for credentials set requests.
    /// </summary>
    public const string CredentialsSet = "credentials.set";
    /// <summary>
    /// Defines the JSON-RPC method identifier 'credentials.delete' for credentials delete requests.
    /// </summary>
    public const string CredentialsDelete = "credentials.delete";
    /// <summary>
    /// Defines the JSON-RPC method identifier 'plugins.list' for plugins list requests.
    /// </summary>
    public const string PluginsList = "plugins.list";
    /// <summary>
    /// Defines the JSON-RPC method identifier 'plugins.catalog' for plugins catalog requests.
    /// </summary>
    public const string PluginsCatalog = "plugins.catalog";
    /// <summary>
    /// Defines the JSON-RPC method identifier 'plugins.install' for plugins install requests.
    /// </summary>
    public const string PluginsInstall = "plugins.install";
    /// <summary>
    /// Defines the JSON-RPC method identifier 'plugins.setEnabled' for plugins setEnabled requests.
    /// </summary>
    public const string PluginsSetEnabled = "plugins.setEnabled";
    /// <summary>
    /// Defines the JSON-RPC method identifier 'plugins.uninstall' for plugins uninstall requests.
    /// </summary>
    public const string PluginsUninstall = "plugins.uninstall";
    /// <summary>
    /// Defines the JSON-RPC method identifier 'skills.list' for skills list requests.
    /// </summary>
    public const string SkillsList = "skills.list";
    /// <summary>
    /// Defines the JSON-RPC method identifier 'skills.save' for skills save requests.
    /// </summary>
    public const string SkillsSave = "skills.save";
    /// <summary>
    /// Defines the JSON-RPC method identifier 'workflows.list' for workflows list requests.
    /// </summary>
    public const string WorkflowsList = "workflows.list";
    /// <summary>
    /// Defines the JSON-RPC method identifier 'workflows.save' for workflows save requests.
    /// </summary>
    public const string WorkflowsSave = "workflows.save";
    /// <summary>
    /// Defines the JSON-RPC method identifier 'workflows.delete' for workflows delete requests.
    /// </summary>
    public const string WorkflowsDelete = "workflows.delete";
    /// <summary>
    /// Defines the JSON-RPC method identifier 'workflows.run' for workflows run requests.
    /// </summary>
    public const string WorkflowsRun = "workflows.run";
    /// <summary>
    /// Defines the JSON-RPC method identifier 'workflows.runs.list' for workflows runs list requests.
    /// </summary>
    public const string WorkflowsRunsList = "workflows.runs.list";
    /// <summary>
    /// Defines the JSON-RPC method identifier 'workflows.resume' for workflows resume requests.
    /// </summary>
    public const string WorkflowsResume = "workflows.resume";
    /// <summary>
    /// Defines the JSON-RPC method identifier 'workflows.cancel' for workflows cancel requests.
    /// </summary>
    public const string WorkflowsCancel = "workflows.cancel";
    /// <summary>
    /// Defines the JSON-RPC method identifier 'events.subscribe' for events subscribe requests.
    /// </summary>
    public const string EventsSubscribe = "events.subscribe";
    /// <summary>
    /// Defines the JSON-RPC method identifier 'runtime.event' for runtime event requests.
    /// </summary>
    public const string EventNotification = "runtime.event";
}
