using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using PocketPilot.Contracts;

namespace PocketPilot.Runtime.Ipc;

/// <summary>
/// JSON-RPC 2.0 client connecting to PocketPilotRuntime over Named Pipes or Unix sockets.
/// Request responses share one reader loop while writes are serialized on the connection.
/// Event subscriptions fan out locally and apply each caller's session filter independently.
/// </summary>
public sealed class RuntimeIpcClient(string endpoint) : IRuntimeClient, IAsyncDisposable
{
    private readonly SemaphoreSlim _connectLock = new(1, 1);
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly ConcurrentDictionary<int, TaskCompletionSource<JsonElement>> _pending = new();
    private readonly object _subLock = new();
    private readonly List<Channel<RuntimeEvent>> _eventChannels = new();
    private readonly CancellationTokenSource _disposeCts = new();
    private Stream? _stream;
    private StreamWriter? _writer;
    private Task? _readLoop;
    private int _nextId;
    private bool _subscribed;
    /// <summary>
    /// Opens the platform-local IPC endpoint once and starts the response reader. Concurrent callers share the same connection attempt.
    /// </summary>
    public async Task ConnectAsync(CancellationToken ct = default)
    {
        if (_stream is not null) return;
        await _connectLock.WaitAsync(ct);
        try
        {
            if (_stream is not null) return;
            Stream stream;
            if (OperatingSystem.IsWindows())
            {
                NamedPipeClientStream pipe = new NamedPipeClientStream(".", endpoint, PipeDirection.InOut, PipeOptions.Asynchronous);
                await pipe.ConnectAsync(5000, ct);
                stream = pipe;
            }
            else
            {
                Socket socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                await socket.ConnectAsync(new UnixDomainSocketEndPoint(endpoint), ct);
                stream = new NetworkStream(socket, ownsSocket: true);
            }

            _stream = stream;
            _writer = new StreamWriter(stream, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
            _readLoop = Task.Run(() => ReadLoopAsync(stream, _disposeCts.Token), CancellationToken.None);
        }
        finally
        {
            _connectLock.Release();
        }
    }
    /// <summary>
    /// Requests the runtime status snapshot over local IPC.
    /// </summary>
    public Task<RuntimeStatusDto> GetStatusAsync(CancellationToken ct = default)
        => CallAsync<RuntimeStatusDto>(IpcJson.RuntimeStatus, null, ct);
    /// <summary>
    /// Lists workspaces persisted by the runtime.
    /// </summary>
    public Task<IReadOnlyList<WorkspaceDto>> ListWorkspacesAsync(CancellationToken ct = default)
        => CallAsync<IReadOnlyList<WorkspaceDto>>(IpcJson.WorkspacesList, null, ct);
    /// <summary>
    /// Resolves and registers the requested workspace path with the runtime.
    /// </summary>
    public Task<WorkspaceDto> EnsureWorkspaceAsync(string path, CancellationToken ct = default)
        => CallAsync<WorkspaceDto>(IpcJson.WorkspacesEnsure, new { path }, ct);
    public Task<MissionDto> CreateMissionAsync(CreateMissionRequest request, CancellationToken ct = default)
        => CallAsync<MissionDto>(IpcJson.MissionsCreate, request, ct);
    public Task<MissionDto> WrapSessionAsync(WrapSessionMissionRequest request, CancellationToken ct = default)
        => CallAsync<MissionDto>(IpcJson.MissionsWrapSession, request, ct);
    public Task<IReadOnlyList<MissionDto>> ListMissionsAsync(string? workspacePath = null, CancellationToken ct = default)
        => CallAsync<IReadOnlyList<MissionDto>>(IpcJson.MissionsList, new { workspacePath }, ct);
    public Task<MissionDto?> GetMissionAsync(string missionId, CancellationToken ct = default)
        => CallAsync<MissionDto?>(IpcJson.MissionsGet, new { missionId }, ct);
    public Task<bool> RequestMissionCandidateApprovalAsync(RequestMissionCandidateApproval request, CancellationToken ct = default)
        => CallAsync<bool>(IpcJson.MissionsCandidateApproval, request, ct);
    public Task<bool> ApplyMissionCandidateAsync(ApplyMissionCandidateRequest request, CancellationToken ct = default)
        => CallAsync<bool>(IpcJson.MissionsCandidateApply, request, ct);
    public Task<IReadOnlyList<MissionContextEntry>> InspectMissionContextAsync(string missionId, CancellationToken ct = default)
        => CallAsync<IReadOnlyList<MissionContextEntry>>(IpcJson.MissionsContextInspect, new { missionId }, ct);
    public Task<MissionContextEntry> AddMissionContextAsync(AddMissionContextRequest request, CancellationToken ct = default)
        => CallAsync<MissionContextEntry>(IpcJson.MissionsContextAdd, request, ct);
    public Task<bool> CorrectMissionContextAsync(CorrectMissionContextRequest request, CancellationToken ct = default)
        => CallAsync<bool>(IpcJson.MissionsContextCorrect, request, ct);
    public Task<bool> RemoveMissionContextAsync(RemoveMissionContextRequest request, CancellationToken ct = default)
        => CallAsync<bool>(IpcJson.MissionsContextRemove, request, ct);
    public Task<MissionEventBatchDto> GetMissionEventsAfterAsync(string missionId, long afterSequence, CancellationToken ct = default)
        => CallAsync<MissionEventBatchDto>(IpcJson.MissionsEvents, new { missionId, afterSequence }, ct);
    public Task<MissionCandidateDto?> GetMissionCandidateAsync(string missionId, CancellationToken ct = default)
        => CallAsync<MissionCandidateDto?>(IpcJson.MissionsCandidate, new { missionId }, ct);
    public Task<MissionIntegrationCandidateDto> CreateMissionIntegrationCandidateAsync(string missionId, CancellationToken ct = default)
        => CallAsync<MissionIntegrationCandidateDto>(IpcJson.MissionsIntegrationCreate, new { missionId }, ct);
    public Task<MissionVerificationCheckDto> RecordMissionVerificationCheckAsync(RecordMissionVerificationCheckRequest request, CancellationToken ct = default)
        => CallAsync<MissionVerificationCheckDto>(IpcJson.MissionsVerificationRecord, request, ct);
    public Task<MissionVerificationCheckDto> RunMissionVerificationCheckAsync(RunMissionVerificationCheckRequest request, CancellationToken ct = default)
        => CallAsync<MissionVerificationCheckDto>(IpcJson.MissionsVerificationRun, request, ct);
    public Task<bool> CancelMissionVerificationAsync(CancelMissionVerificationRequest request, CancellationToken ct = default)
        => CallAsync<bool>(IpcJson.MissionsVerificationCancel, request, ct);
    public Task<MissionTaskDto> AddMissionTaskAsync(AddMissionTaskRequest request, CancellationToken ct = default)
        => CallAsync<MissionTaskDto>(IpcJson.MissionsTasksAdd, request, ct);
    public Task<MissionAttemptDto> StartMissionTaskAsync(StartMissionTaskRequest request, CancellationToken ct = default)
        => CallAsync<MissionAttemptDto>(IpcJson.MissionsTasksStart, request, ct);
    public Task<bool> CancelMissionTaskAsync(CancelMissionTaskRequest request, CancellationToken ct = default)
        => CallAsync<bool>(IpcJson.MissionsTasksCancel, request, ct);
    public Task<string> GetMissionDiffAsync(string missionId, CancellationToken ct = default)
        => CallAsync<string>(IpcJson.MissionsDiff, new { missionId }, ct);
    public Task<MissionDto> PauseMissionAsync(MissionControlRequest request, CancellationToken ct = default)
        => CallAsync<MissionDto>(IpcJson.MissionsPause, request, ct);
    public Task<MissionDto> ResumeMissionAsync(MissionControlRequest request, CancellationToken ct = default)
        => CallAsync<MissionDto>(IpcJson.MissionsResume, request, ct);
    /// <summary>
    /// Lists sessions, optionally restricted to one workspace.
    /// </summary>
    public Task<IReadOnlyList<SessionDto>> ListSessionsAsync(string? workspaceId = null, CancellationToken ct = default)
        => CallAsync<IReadOnlyList<SessionDto>>(IpcJson.SessionsList, new { workspaceId }, ct);
    /// <summary>
    /// Looks up a session by its identifier.
    /// </summary>
    public Task<SessionDto?> GetSessionAsync(string sessionId, CancellationToken ct = default)
        => CallAsync<SessionDto?>(IpcJson.SessionsGet, new { sessionId }, ct);
    /// <summary>
    /// Creates a new runtime session from the supplied provider and workspace settings.
    /// </summary>
    public Task<SessionDto> CreateSessionAsync(CreateSessionRequest request, CancellationToken ct = default)
        => CallAsync<SessionDto>(IpcJson.SessionsCreate, request, ct);
    /// <summary>
    /// Attaches to an existing provider session and returns its runtime session record.
    /// </summary>
    public Task<SessionDto> AttachSessionAsync(AttachSessionRequest request, CancellationToken ct = default)
        => CallAsync<SessionDto>(IpcJson.SessionsAttach, request, ct);
    /// <summary>
    /// Lists provider-saved sessions, with optional provider and result limit filters.
    /// </summary>
    public Task<IReadOnlyList<SavedSessionInfoDto>> ListSavedSessionsAsync(string? provider = null, int limit = 10, CancellationToken ct = default)
        => CallAsync<IReadOnlyList<SavedSessionInfoDto>>(IpcJson.SessionsSaved, new { provider, limit }, ct);
    /// <summary>
    /// Deletes a runtime session and returns whether it existed.
    /// </summary>
    public Task<bool> DeleteSessionAsync(string sessionId, CancellationToken ct = default)
        => CallAsync<bool>(IpcJson.SessionsDelete, new { sessionId }, ct);
    /// <summary>
    /// Changes the approval policy mode for a session.
    /// </summary>
    public Task<SessionDto> SetSessionPermissionModeAsync(string sessionId, PermissionMode mode, CancellationToken ct = default)
        => CallAsync<SessionDto>(IpcJson.SessionsSetPermissionMode, new { sessionId, mode = mode.ToString() }, ct);
    /// <summary>
    /// Changes the task execution mode for a session.
    /// </summary>
    public Task<SessionDto> SetSessionTaskModeAsync(string sessionId, AgentTaskMode mode, CancellationToken ct = default)
        => CallAsync<SessionDto>(IpcJson.SessionsSetTaskMode, new { sessionId, mode = mode.ToString() }, ct);
    /// <summary>
    /// Loads the durable checklist for a session and returns its persisted DTO.
    /// </summary>
    public Task<TaskPlanDto> GetTaskPlanAsync(string sessionId, CancellationToken ct = default)
        => CallAsync<TaskPlanDto>(IpcJson.PlansGet, new { sessionId }, ct);
    /// <summary>
    /// Saves the durable checklist using the session and plan contents in the request.
    /// </summary>
    public Task<TaskPlanDto> SaveTaskPlanAsync(SaveTaskPlanRequest request, CancellationToken ct = default)
        => CallAsync<TaskPlanDto>(IpcJson.PlansSave, request, ct);
    /// <summary>
    /// Creates a new session from the selected session provider and workspace.
    /// </summary>
    public Task<SessionDto> ForkSessionAsync(string sessionId, string? title = null, CancellationToken ct = default)
        => CallAsync<SessionDto>(IpcJson.SessionsFork, new { sessionId, title }, ct);
    /// <summary>
    /// Clears provider context while retaining the runtime session record.
    /// </summary>
    public Task<SessionDto> ClearSessionContextAsync(string sessionId, CancellationToken ct = default)
        => CallAsync<SessionDto>(IpcJson.SessionsClear, new { sessionId }, ct);
    /// <summary>
    /// Starts a provider turn in the requested session.
    /// </summary>
    public Task<TurnDto> StartTurnAsync(StartTurnRequest request, CancellationToken ct = default)
        => CallAsync<TurnDto>(IpcJson.TurnsStart, request, ct);
    /// <summary>
    /// Queues a follow-up prompt and optional model settings for a session.
    /// </summary>
    public Task<QueuedTurnDto?> EnqueueTurnAsync(string sessionId, string prompt, FollowUpMode mode = FollowUpMode.Queue,
        CancellationToken ct = default, TurnModelOptionsDto? modelOptions = null)
        => CallAsync<QueuedTurnDto?>(IpcJson.TurnsQueue, new { sessionId, prompt, mode = mode.ToString(), modelOptions }, ct);
    /// <summary>
    /// Lists model choices exposed by the named provider.
    /// </summary>
    public Task<IReadOnlyList<ProviderModelDto>> ListProviderModelsAsync(string provider, CancellationToken ct = default)
        => CallAsync<IReadOnlyList<ProviderModelDto>>(IpcJson.ProviderModels, new { provider }, ct);
    /// <summary>
    /// Lists queued follow-up turns for a session.
    /// </summary>
    public Task<IReadOnlyList<QueuedTurnDto>> ListQueuedTurnsAsync(string sessionId, CancellationToken ct = default)
        => CallAsync<IReadOnlyList<QueuedTurnDto>>(IpcJson.TurnsQueueList, new { sessionId }, ct);
    /// <summary>
    /// Removes a queued follow-up turn and returns whether it was found.
    /// </summary>
    public Task<bool> CancelQueuedTurnAsync(string sessionId, string queuedTurnId, CancellationToken ct = default)
        => CallAsync<bool>(IpcJson.TurnsQueueCancel, new { sessionId, queuedTurnId }, ct);
    /// <summary>
    /// Lists recent turns in a session, capped by the requested limit.
    /// </summary>
    public Task<IReadOnlyList<TurnDto>> ListTurnsAsync(string sessionId, int limit = 50, CancellationToken ct = default)
        => CallAsync<IReadOnlyList<TurnDto>>(IpcJson.TurnsList, new { sessionId, limit }, ct);
    /// <summary>
    /// Requests cancellation of the session active turn.
    /// </summary>
    public async Task StopTurnAsync(string sessionId, CancellationToken ct = default)
        => await CallAsync<JsonElement>(IpcJson.TurnsStop, new { sessionId }, ct);
    /// <summary>
    /// Returns aggregated token usage for one session when usage is available.
    /// </summary>
    public Task<SessionUsageDto?> GetSessionUsageAsync(string sessionId, CancellationToken ct = default)
        => CallAsync<SessionUsageDto?>(IpcJson.UsageSession, new { sessionId }, ct);
    /// <summary>
    /// Returns usage totals for a workspace over the requested recent-day window.
    /// </summary>
    public Task<WorkspaceUsageDto?> GetWorkspaceUsageAsync(string workspaceId, int days = 14, CancellationToken ct = default)
        => CallAsync<WorkspaceUsageDto?>(IpcJson.UsageWorkspace, new { workspaceId, days }, ct);
    /// <summary>
    /// Lists provider-reported usage limits without exposing credential values.
    /// </summary>
    public Task<IReadOnlyList<ProviderLimitsDto>> GetProviderUsageLimitsAsync(CancellationToken ct = default)
        => CallAsync<IReadOnlyList<ProviderLimitsDto>>(IpcJson.ProviderUsageLimits, new { }, ct);
    /// <summary>
    /// Lists files and directories beneath a workspace-relative path.
    /// </summary>
    public Task<IReadOnlyList<FileEntryDto>> ListFilesAsync(string cwd, string? relativePath = null, CancellationToken ct = default)
        => CallAsync<IReadOnlyList<FileEntryDto>>(IpcJson.FilesTree, new { cwd, relativePath }, ct);
    /// <summary>
    /// Reads a text file through the runtime workspace containment checks.
    /// </summary>
    public Task<FileContentDto> ReadFileAsync(string cwd, string relativePath, CancellationToken ct = default)
        => CallAsync<FileContentDto>(IpcJson.FilesRead, new { cwd, relativePath }, ct);
    /// <summary>
    /// Writes text to a file through the runtime workspace containment checks.
    /// </summary>
    public async Task WriteFileAsync(string cwd, string relativePath, string content, CancellationToken ct = default)
        => await CallAsync<JsonElement>(IpcJson.FilesWrite, new { cwd, relativePath, content }, ct);
    /// <summary>
    /// Returns Git status and change statistics for the requested workspace.
    /// </summary>
    public Task<GitStatusDto> GetGitStatusAsync(string cwd, CancellationToken ct = default)
        => CallAsync<GitStatusDto>(IpcJson.GitStatus, new { cwd }, ct);
    /// <summary>
    /// Reads a Git diff for one workspace-relative file and optional refs.
    /// </summary>
    public Task<GitFileDiffDto> GetGitFileDiffAsync(
        string cwd,
        string relativePath,
        string? baseRef = null,
        string? targetRef = null,
        CancellationToken ct = default)
        => CallAsync<GitFileDiffDto>(IpcJson.GitDiff, new { cwd, relativePath, baseRef, targetRef }, ct);
    /// <summary>
    /// Lists recent commits visible from the workspace repository.
    /// </summary>
    public Task<IReadOnlyList<GitCommitSummaryDto>> ListGitCommitsAsync(string cwd, int limit = 25, CancellationToken ct = default)
        => CallAsync<IReadOnlyList<GitCommitSummaryDto>>(IpcJson.GitCommits, new { cwd, limit }, ct);
    /// <summary>
    /// Stages selected paths, or all eligible changes when paths are omitted.
    /// </summary>
    public Task<GitStatusDto> StageGitFilesAsync(string cwd, IReadOnlyList<string>? paths = null, CancellationToken ct = default)
        => CallAsync<GitStatusDto>(IpcJson.GitStage, new { cwd, paths }, ct);
    /// <summary>
    /// Removes selected paths from the Git index without changing working files.
    /// </summary>
    public Task<GitStatusDto> UnstageGitFilesAsync(string cwd, IReadOnlyList<string>? paths = null, CancellationToken ct = default)
        => CallAsync<GitStatusDto>(IpcJson.GitUnstage, new { cwd, paths }, ct);
    /// <summary>
    /// Creates a Git commit with the supplied message and staging policy.
    /// </summary>
    public Task<GitCommitResultDto> CommitGitAsync(string cwd, string message, bool stageAll = false, CancellationToken ct = default)
        => CallAsync<GitCommitResultDto>(IpcJson.GitCommit, new { cwd, message, stageAll }, ct);
    /// <summary>
    /// Pushes the current branch and optionally configures its upstream.
    /// </summary>
    public Task<GitPushResultDto> PushGitAsync(string cwd, bool setUpstream = true, CancellationToken ct = default)
        => CallAsync<GitPushResultDto>(IpcJson.GitPush, new { cwd, setUpstream }, ct);
    /// <summary>
    /// Creates a pull request using the supplied repository and title details.
    /// </summary>
    public Task<PullRequestInfoDto> CreatePullRequestAsync(CreatePrRequest request, CancellationToken ct = default)
        => CallAsync<PullRequestInfoDto>(IpcJson.GitPrCreate, request, ct);
    /// <summary>
    /// Reads pull request status for the repository associated with the workspace.
    /// </summary>
    public Task<PullRequestInfoDto> GetPullRequestStatusAsync(string cwd, CancellationToken ct = default)
        => CallAsync<PullRequestInfoDto>(IpcJson.GitPrStatus, new { cwd }, ct);
    /// <summary>
    /// Returns review feedback for the workspace pull request.
    /// </summary>
    public Task<PullRequestFeedbackDto> GetPullRequestFeedbackAsync(string cwd, CancellationToken ct = default)
        => CallAsync<PullRequestFeedbackDto>(IpcJson.GitPrFeedback, new { cwd }, ct);
    /// <summary>
    /// Lists Git worktrees registered for a repository.
    /// </summary>
    public Task<IReadOnlyList<GitWorktreeDto>> ListWorktreesAsync(string repoPath, CancellationToken ct = default)
        => CallAsync<IReadOnlyList<GitWorktreeDto>>(IpcJson.WorktreesList, new { repoPath }, ct);
    /// <summary>
    /// Creates a Git worktree from supplied branch and repository options.
    /// </summary>
    public Task<GitWorktreeDto> CreateWorktreeAsync(CreateWorktreeRequest request, CancellationToken ct = default)
        => CallAsync<GitWorktreeDto>(IpcJson.WorktreesCreate, request, ct);
    /// <summary>
    /// Removes a registered worktree and optionally forces removal of local changes.
    /// </summary>
    public async Task RemoveWorktreeAsync(string repoPath, string worktreePath, bool force = false, CancellationToken ct = default)
        => await CallAsync<JsonElement>(IpcJson.WorktreesRemove, new { repoPath, worktreePath, force }, ct);
    /// <summary>
    /// Captures a checkpoint of selected workspace files.
    /// </summary>
    public Task<WorkspaceCheckpointDto> CreateWorkspaceCheckpointAsync(CreateWorkspaceCheckpointRequest request, CancellationToken ct = default)
        => CallAsync<WorkspaceCheckpointDto>(IpcJson.CheckpointsCreate, request, ct);
    /// <summary>
    /// Lists checkpoints recorded for the repository.
    /// </summary>
    public Task<IReadOnlyList<WorkspaceCheckpointDto>> ListWorkspaceCheckpointsAsync(string repoPath, CancellationToken ct = default)
        => CallAsync<IReadOnlyList<WorkspaceCheckpointDto>>(IpcJson.CheckpointsList, new { repoPath }, ct);
    /// <summary>
    /// Restores checkpoint files using the supplied selection and conflict policy.
    /// </summary>
    public async Task RestoreWorkspaceCheckpointFilesAsync(RestoreWorkspaceCheckpointRequest request, CancellationToken ct = default)
        => await CallAsync<JsonElement>(IpcJson.CheckpointsRestore, request, ct);
    /// <summary>
    /// Lists unresolved approvals and questions across connected surfaces.
    /// </summary>
    public Task<IReadOnlyList<PendingDecisionDto>> ListPendingDecisionsAsync(CancellationToken ct = default)
        => CallAsync<IReadOnlyList<PendingDecisionDto>>(IpcJson.DecisionsList, null, ct);
    /// <summary>
    /// Resolves an approval, with the overload optionally remembering the allow decision for its project.
    /// </summary>
    public Task<DecisionResolutionResult> ResolveApprovalAsync(
        string decisionId, ApprovalDecision decision, string resolvedBy, CancellationToken ct = default)
        => ResolveApprovalAsync(decisionId, decision, resolvedBy, alwaysAllowInProject: false, ct);
    /// <summary>
    /// Resolves an approval, with the overload optionally remembering the allow decision for its project.
    /// </summary>
    public Task<DecisionResolutionResult> ResolveApprovalAsync(
        string decisionId, ApprovalDecision decision, string resolvedBy, bool alwaysAllowInProject, CancellationToken ct = default)
        => CallAsync<DecisionResolutionResult>(
            IpcJson.DecisionsResolveApproval,
            new { decisionId, decision = decision.ToString(), resolvedBy, alwaysAllowInProject },
            ct);
    /// <summary>
    /// Lists approval rules, optionally scoped to one workspace path.
    /// </summary>
    public Task<IReadOnlyList<ApprovalRuleDto>> ListApprovalRulesAsync(string? workspacePath = null, CancellationToken ct = default)
        => CallAsync<IReadOnlyList<ApprovalRuleDto>>(IpcJson.ApprovalsRulesList, new { workspacePath }, ct);
    /// <summary>
    /// Deletes an approval rule and reports whether it existed.
    /// </summary>
    public Task<bool> DeleteApprovalRuleAsync(string ruleId, CancellationToken ct = default)
        => CallAsync<bool>(IpcJson.ApprovalsRulesDelete, new { ruleId }, ct);
    /// <summary>
    /// Submits answer values for a pending structured question.
    /// </summary>
    public Task<DecisionResolutionResult> ResolveQuestionAsync(
        string decisionId, IReadOnlyList<QuestionAnswerDto>? answers, string resolvedBy, CancellationToken ct = default)
        => CallAsync<DecisionResolutionResult>(
            IpcJson.DecisionsResolveQuestion,
            new { decisionId, answers, resolvedBy },
            ct);
    /// <summary>
    /// Returns Away Mode state and queued summary count.
    /// </summary>
    public Task<AwayModeStateDto> GetAwayModeAsync(CancellationToken ct = default)
        => CallAsync<AwayModeStateDto>(IpcJson.AwayGet, null, ct);
    /// <summary>
    /// Enables or disables Away Mode in the runtime.
    /// </summary>
    public Task<AwayModeStateDto> SetAwayModeAsync(bool enabled, CancellationToken ct = default)
        => CallAsync<AwayModeStateDto>(IpcJson.AwaySet, new { enabled }, ct);
    /// <summary>
    /// Reads the queued Away Mode summary and optionally clears it.
    /// </summary>
    public Task<AwaySummaryDto> GetAwaySummaryAsync(bool clear = false, CancellationToken ct = default)
        => CallAsync<AwaySummaryDto>(IpcJson.AwaySummary, new { clear }, ct);
    /// <summary>
    /// Starts an independent cross-provider review of the selected session changes.
    /// </summary>
    public Task<CrossAgentReviewResultDto> StartCrossAgentReviewAsync(CrossAgentReviewRequest request, CancellationToken ct = default)
        => CallAsync<CrossAgentReviewResultDto>(IpcJson.OrchestrationReview, request, ct);
    /// <summary>
    /// Starts the requested agent team and returns its session and turn records.
    /// </summary>
    public Task<AgentTeamRunDto> StartAgentTeamAsync(StartAgentTeamRequest request, CancellationToken ct = default)
        => CallAsync<AgentTeamRunDto>(IpcJson.OrchestrationTeam, request, ct);
    /// <summary>
    /// Returns persisted village and district state for a workspace.
    /// </summary>
    public Task<VillageStateDto> GetVillageAsync(string workspacePath, CancellationToken ct = default)
        => CallAsync<VillageStateDto>(IpcJson.VillageGet, new { workspacePath }, ct);
    /// <summary>
    /// Creates or updates a village district definition.
    /// </summary>
    public Task<VillageDistrictDto> UpsertVillageDistrictAsync(UpsertVillageDistrictRequest request, CancellationToken ct = default)
        => CallAsync<VillageDistrictDto>(IpcJson.VillageDistrictUpsert, request, ct);
    /// <summary>
    /// Deletes a village district by identifier.
    /// </summary>
    public Task<bool> DeleteVillageDistrictAsync(string districtId, CancellationToken ct = default)
        => CallAsync<bool>(IpcJson.VillageDistrictDelete, new { districtId }, ct);
    /// <summary>
    /// Returns the district selected by village task routing.
    /// </summary>
    public Task<VillageRouteResultDto> RouteVillageTaskAsync(string workspacePath, string prompt, CancellationToken ct = default)
        => CallAsync<VillageRouteResultDto>(IpcJson.VillageRoute, new { workspacePath, prompt }, ct);
    /// <summary>
    /// Dispatches work to a selected or automatically routed village district.
    /// </summary>
    public Task<VillageDispatchResultDto> DispatchVillageTaskAsync(VillageDispatchRequest request, CancellationToken ct = default)
        => CallAsync<VillageDispatchResultDto>(IpcJson.VillageDispatch, request, ct);
    /// <summary>
    /// Returns credential backend and configured key names without secret values.
    /// </summary>
    public Task<CredentialStoreStatusDto> GetCredentialStatusAsync(CancellationToken ct = default)
        => CallAsync<CredentialStoreStatusDto>(IpcJson.CredentialsStatus, null, ct);
    /// <summary>
    /// Stores a credential value in the operating-system credential backend.
    /// </summary>
    public async Task SetCredentialAsync(string key, string value, CancellationToken ct = default)
        => await CallAsync<JsonElement>(IpcJson.CredentialsSet, new { key, value }, ct);
    /// <summary>
    /// Deletes a credential key and reports whether it existed.
    /// </summary>
    public Task<bool> DeleteCredentialAsync(string key, CancellationToken ct = default)
        => CallAsync<bool>(IpcJson.CredentialsDelete, new { key }, ct);
    /// <summary>
    /// Streams runtime events and applies the optional session filter locally for each subscriber.
    /// </summary>
    public async IAsyncEnumerable<RuntimeEvent> SubscribeEventsAsync(
        string? sessionId = null,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        await ConnectAsync(ct);

        Channel<RuntimeEvent> channel = Channel.CreateBounded<RuntimeEvent>(new BoundedChannelOptions(512)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.DropOldest,
        });

        bool shouldSendSubscribe;
        lock (_subLock)
        {
            _eventChannels.Add(channel);
            shouldSendSubscribe = !_subscribed;
            _subscribed = true;
        }

        if (shouldSendSubscribe)
            await CallAsync<JsonElement>(IpcJson.EventsSubscribe, new { sessionId = (string?)null }, ct);

        try
        {
            await foreach (RuntimeEvent ev in channel.Reader.ReadAllAsync(ct))
            {
                if (sessionId is null || ev.SessionId is null || string.Equals(sessionId, ev.SessionId, StringComparison.Ordinal))
                    yield return ev;
            }
        }
        finally
        {
            lock (_subLock) _eventChannels.Remove(channel);
            channel.Writer.TryComplete();
        }
    }

    private async Task<T> CallAsync<T>(string method, object? @params, CancellationToken ct)
    {
        await ConnectAsync(ct);

        int id = Interlocked.Increment(ref _nextId);
        TaskCompletionSource<JsonElement> tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = tcs;

        string json = JsonSerializer.Serialize(new { jsonrpc = "2.0", id, method, @params }, IpcJson.Options);
        await _writeLock.WaitAsync(ct);
        try
        {
            await _writer!.WriteLineAsync(json);
        }
        finally
        {
            _writeLock.Release();
        }

        using CancellationTokenRegistration reg = ct.Register(() =>
        {
            if (_pending.TryRemove(id, out TaskCompletionSource<JsonElement>? p))
                p.TrySetCanceled(ct);
        });

        JsonElement result = await tcs.Task;
        if (typeof(T) == typeof(JsonElement))
            return (T)(object)result;
        if (result.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
            return default!;
        return result.Deserialize<T>(IpcJson.Options)!;
    }

    private async Task ReadLoopAsync(Stream stream, CancellationToken ct)
    {
        try
        {
            using StreamReader reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
            while (!ct.IsCancellationRequested)
            {
                string? line = await reader.ReadLineAsync(ct);
                if (line is null) break;
                if (string.IsNullOrWhiteSpace(line)) continue;

                using JsonDocument doc = JsonDocument.Parse(line);
                JsonElement root = doc.RootElement;

                if (root.TryGetProperty("id", out JsonElement idProp) && idProp.TryGetInt32(out int id))
                {
                    if (_pending.TryRemove(id, out TaskCompletionSource<JsonElement>? tcs))
                    {
                        if (root.TryGetProperty("error", out JsonElement err))
                        {
                            string msg = err.TryGetProperty("message", out JsonElement m) ? m.GetString() ?? "IPC error" : "IPC error";
                            tcs.TrySetException(new InvalidOperationException(msg));
                        }
                        else if (root.TryGetProperty("result", out JsonElement res))
                        {
                            tcs.TrySetResult(res.Clone());
                        }
                        else
                        {
                            tcs.TrySetResult(default);
                        }
                    }
                    continue;
                }

                if (root.TryGetProperty("method", out JsonElement methodProp) &&
                    string.Equals(methodProp.GetString(), IpcJson.EventNotification, StringComparison.Ordinal) &&
                    root.TryGetProperty("params", out JsonElement evProp))
                {
                    RuntimeEvent? ev = evProp.Deserialize<RuntimeEvent>(IpcJson.Options);
                    if (ev is not null)
                    {
                        List<Channel<RuntimeEvent>> targets;
                        lock (_subLock) targets = _eventChannels.ToList();
                        foreach (Channel<RuntimeEvent> ch in targets)
                            ch.Writer.TryWrite(ev);
                    }
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (IOException) { }
        finally
        {
            foreach (int key in _pending.Keys)
            {
                if (_pending.TryRemove(key, out TaskCompletionSource<JsonElement>? tcs))
                    tcs.TrySetException(new IOException("Disconnected from PocketPilot runtime."));
            }
            lock (_subLock)
            {
                foreach (Channel<RuntimeEvent> ch in _eventChannels)
                    ch.Writer.TryComplete();
            }
        }
    }
    /// <summary>
    /// Cancels the reader loop, closes the IPC stream, and releases synchronization resources.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        _disposeCts.Cancel();
        if (_writer is not null) await _writer.DisposeAsync();
        if (_stream is not null) await _stream.DisposeAsync();
        if (_readLoop is not null)
        {
            try { await _readLoop.WaitAsync(TimeSpan.FromSeconds(2)); } catch { }
        }
        _connectLock.Dispose();
        _writeLock.Dispose();
        _disposeCts.Dispose();
    }
}
