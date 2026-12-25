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
/// JSON-RPC 2.0 client connecting to PocketPilotRuntime over Named Pipes or Unix Sockets.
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
    /// Performs the ConnectAsync operation.
    /// It exposes this behavior to callers of the containing type.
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
    /// Performs the GetStatusAsync operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    public Task<RuntimeStatusDto> GetStatusAsync(CancellationToken ct = default)
        => CallAsync<RuntimeStatusDto>(IpcJson.RuntimeStatus, null, ct);
    /// <summary>
    /// Gets, sets, or exposes the ct member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public Task<IReadOnlyList<WorkspaceDto>> ListWorkspacesAsync(CancellationToken ct = default)
        => CallAsync<IReadOnlyList<WorkspaceDto>>(IpcJson.WorkspacesList, null, ct);
    /// <summary>
    /// Performs the EnsureWorkspaceAsync operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    public Task<WorkspaceDto> EnsureWorkspaceAsync(string path, CancellationToken ct = default)
        => CallAsync<WorkspaceDto>(IpcJson.WorkspacesEnsure, new { path }, ct);
    /// <summary>
    /// Gets, sets, or exposes the ct member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public Task<IReadOnlyList<SessionDto>> ListSessionsAsync(string? workspaceId = null, CancellationToken ct = default)
        => CallAsync<IReadOnlyList<SessionDto>>(IpcJson.SessionsList, new { workspaceId }, ct);
    /// <summary>
    /// Performs the GetSessionAsync operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    public Task<SessionDto?> GetSessionAsync(string sessionId, CancellationToken ct = default)
        => CallAsync<SessionDto?>(IpcJson.SessionsGet, new { sessionId }, ct);
    /// <summary>
    /// Performs the CreateSessionAsync operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    public Task<SessionDto> CreateSessionAsync(CreateSessionRequest request, CancellationToken ct = default)
        => CallAsync<SessionDto>(IpcJson.SessionsCreate, request, ct);
    /// <summary>
    /// Performs the AttachSessionAsync operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    public Task<SessionDto> AttachSessionAsync(AttachSessionRequest request, CancellationToken ct = default)
        => CallAsync<SessionDto>(IpcJson.SessionsAttach, request, ct);
    /// <summary>
    /// Gets, sets, or exposes the ct member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public Task<IReadOnlyList<SavedSessionInfoDto>> ListSavedSessionsAsync(string? provider = null, int limit = 10, CancellationToken ct = default)
        => CallAsync<IReadOnlyList<SavedSessionInfoDto>>(IpcJson.SessionsSaved, new { provider, limit }, ct);
    /// <summary>
    /// Performs the DeleteSessionAsync operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    public Task<bool> DeleteSessionAsync(string sessionId, CancellationToken ct = default)
        => CallAsync<bool>(IpcJson.SessionsDelete, new { sessionId }, ct);
    /// <summary>
    /// Performs the SetSessionPermissionModeAsync operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    public Task<SessionDto> SetSessionPermissionModeAsync(string sessionId, PermissionMode mode, CancellationToken ct = default)
        => CallAsync<SessionDto>(IpcJson.SessionsSetPermissionMode, new { sessionId, mode = mode.ToString() }, ct);
    /// <summary>
    /// Performs the SetSessionTaskModeAsync operation.
    /// </summary>
    public Task<SessionDto> SetSessionTaskModeAsync(string sessionId, AgentTaskMode mode, CancellationToken ct = default)
        => CallAsync<SessionDto>(IpcJson.SessionsSetTaskMode, new { sessionId, mode = mode.ToString() }, ct);
    /// <summary>
    /// Loads the durable checklist for a session.
    /// </summary>
    public Task<TaskPlanDto> GetTaskPlanAsync(string sessionId, CancellationToken ct = default)
        => CallAsync<TaskPlanDto>(IpcJson.PlansGet, new { sessionId }, ct);
    /// <summary>
    /// Saves the durable checklist for a session.
    /// </summary>
    public Task<TaskPlanDto> SaveTaskPlanAsync(SaveTaskPlanRequest request, CancellationToken ct = default)
        => CallAsync<TaskPlanDto>(IpcJson.PlansSave, request, ct);
    /// <summary>
    /// Performs the ForkSessionAsync operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    public Task<SessionDto> ForkSessionAsync(string sessionId, string? title = null, CancellationToken ct = default)
        => CallAsync<SessionDto>(IpcJson.SessionsFork, new { sessionId, title }, ct);
    /// <summary>
    /// Performs the ClearSessionContextAsync operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    public Task<SessionDto> ClearSessionContextAsync(string sessionId, CancellationToken ct = default)
        => CallAsync<SessionDto>(IpcJson.SessionsClear, new { sessionId }, ct);
    /// <summary>
    /// Performs the StartTurnAsync operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    public Task<TurnDto> StartTurnAsync(StartTurnRequest request, CancellationToken ct = default)
        => CallAsync<TurnDto>(IpcJson.TurnsStart, request, ct);
    /// <summary>
    /// Performs the EnqueueTurnAsync operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    public Task<QueuedTurnDto?> EnqueueTurnAsync(string sessionId, string prompt, FollowUpMode mode = FollowUpMode.Queue,
        CancellationToken ct = default, TurnModelOptionsDto? modelOptions = null)
        => CallAsync<QueuedTurnDto?>(IpcJson.TurnsQueue, new { sessionId, prompt, mode = mode.ToString(), modelOptions }, ct);
    /// <summary>
    /// Gets, sets, or exposes the ct member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public Task<IReadOnlyList<ProviderModelDto>> ListProviderModelsAsync(string provider, CancellationToken ct = default)
        => CallAsync<IReadOnlyList<ProviderModelDto>>(IpcJson.ProviderModels, new { provider }, ct);
    /// <summary>
    /// Gets, sets, or exposes the ct member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public Task<IReadOnlyList<QueuedTurnDto>> ListQueuedTurnsAsync(string sessionId, CancellationToken ct = default)
        => CallAsync<IReadOnlyList<QueuedTurnDto>>(IpcJson.TurnsQueueList, new { sessionId }, ct);
    /// <summary>
    /// Performs the CancelQueuedTurnAsync operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    public Task<bool> CancelQueuedTurnAsync(string sessionId, string queuedTurnId, CancellationToken ct = default)
        => CallAsync<bool>(IpcJson.TurnsQueueCancel, new { sessionId, queuedTurnId }, ct);
    /// <summary>
    /// Gets, sets, or exposes the ct member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public Task<IReadOnlyList<TurnDto>> ListTurnsAsync(string sessionId, int limit = 50, CancellationToken ct = default)
        => CallAsync<IReadOnlyList<TurnDto>>(IpcJson.TurnsList, new { sessionId, limit }, ct);
    /// <summary>
    /// Performs the StopTurnAsync operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    public async Task StopTurnAsync(string sessionId, CancellationToken ct = default)
        => await CallAsync<JsonElement>(IpcJson.TurnsStop, new { sessionId }, ct);
    /// <summary>
    /// Performs the GetSessionUsageAsync operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    public Task<SessionUsageDto?> GetSessionUsageAsync(string sessionId, CancellationToken ct = default)
        => CallAsync<SessionUsageDto?>(IpcJson.UsageSession, new { sessionId }, ct);
    /// <summary>
    /// Performs the GetWorkspaceUsageAsync operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    public Task<WorkspaceUsageDto?> GetWorkspaceUsageAsync(string workspaceId, int days = 14, CancellationToken ct = default)
        => CallAsync<WorkspaceUsageDto?>(IpcJson.UsageWorkspace, new { workspaceId, days }, ct);
    /// <summary>
    /// Gets, sets, or exposes the ct member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public Task<IReadOnlyList<ProviderLimitsDto>> GetProviderUsageLimitsAsync(CancellationToken ct = default)
        => CallAsync<IReadOnlyList<ProviderLimitsDto>>(IpcJson.ProviderUsageLimits, new { }, ct);
    /// <summary>
    /// Gets, sets, or exposes the ct member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public Task<IReadOnlyList<FileEntryDto>> ListFilesAsync(string cwd, string? relativePath = null, CancellationToken ct = default)
        => CallAsync<IReadOnlyList<FileEntryDto>>(IpcJson.FilesTree, new { cwd, relativePath }, ct);
    /// <summary>
    /// Performs the ReadFileAsync operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    public Task<FileContentDto> ReadFileAsync(string cwd, string relativePath, CancellationToken ct = default)
        => CallAsync<FileContentDto>(IpcJson.FilesRead, new { cwd, relativePath }, ct);
    /// <summary>
    /// Performs the WriteFileAsync operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    public async Task WriteFileAsync(string cwd, string relativePath, string content, CancellationToken ct = default)
        => await CallAsync<JsonElement>(IpcJson.FilesWrite, new { cwd, relativePath, content }, ct);
    /// <summary>
    /// Performs the GetGitStatusAsync operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    public Task<GitStatusDto> GetGitStatusAsync(string cwd, CancellationToken ct = default)
        => CallAsync<GitStatusDto>(IpcJson.GitStatus, new { cwd }, ct);
    /// <summary>
    /// Performs the GetGitFileDiffAsync operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    public Task<GitFileDiffDto> GetGitFileDiffAsync(
        string cwd,
        string relativePath,
        string? baseRef = null,
        string? targetRef = null,
        CancellationToken ct = default)
        => CallAsync<GitFileDiffDto>(IpcJson.GitDiff, new { cwd, relativePath, baseRef, targetRef }, ct);
    /// <summary>
    /// Gets, sets, or exposes the ct member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public Task<IReadOnlyList<GitCommitSummaryDto>> ListGitCommitsAsync(string cwd, int limit = 25, CancellationToken ct = default)
        => CallAsync<IReadOnlyList<GitCommitSummaryDto>>(IpcJson.GitCommits, new { cwd, limit }, ct);
    /// <summary>
    /// Performs the StageGitFilesAsync operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    public Task<GitStatusDto> StageGitFilesAsync(string cwd, IReadOnlyList<string>? paths = null, CancellationToken ct = default)
        => CallAsync<GitStatusDto>(IpcJson.GitStage, new { cwd, paths }, ct);
    /// <summary>
    /// Performs the UnstageGitFilesAsync operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    public Task<GitStatusDto> UnstageGitFilesAsync(string cwd, IReadOnlyList<string>? paths = null, CancellationToken ct = default)
        => CallAsync<GitStatusDto>(IpcJson.GitUnstage, new { cwd, paths }, ct);
    /// <summary>
    /// Performs the CommitGitAsync operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    public Task<GitCommitResultDto> CommitGitAsync(string cwd, string message, bool stageAll = false, CancellationToken ct = default)
        => CallAsync<GitCommitResultDto>(IpcJson.GitCommit, new { cwd, message, stageAll }, ct);
    /// <summary>
    /// Performs the PushGitAsync operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    public Task<GitPushResultDto> PushGitAsync(string cwd, bool setUpstream = true, CancellationToken ct = default)
        => CallAsync<GitPushResultDto>(IpcJson.GitPush, new { cwd, setUpstream }, ct);
    /// <summary>
    /// Performs the CreatePullRequestAsync operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    public Task<PullRequestInfoDto> CreatePullRequestAsync(CreatePrRequest request, CancellationToken ct = default)
        => CallAsync<PullRequestInfoDto>(IpcJson.GitPrCreate, request, ct);
    /// <summary>
    /// Performs the GetPullRequestStatusAsync operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    public Task<PullRequestInfoDto> GetPullRequestStatusAsync(string cwd, CancellationToken ct = default)
        => CallAsync<PullRequestInfoDto>(IpcJson.GitPrStatus, new { cwd }, ct);
    /// <summary>
    /// Reads PR reviews and inline comments from the configured GitHub repository.
    /// </summary>
    public Task<PullRequestFeedbackDto> GetPullRequestFeedbackAsync(string cwd, CancellationToken ct = default)
        => CallAsync<PullRequestFeedbackDto>(IpcJson.GitPrFeedback, new { cwd }, ct);
    /// <summary>
    /// Gets, sets, or exposes the ct member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public Task<IReadOnlyList<GitWorktreeDto>> ListWorktreesAsync(string repoPath, CancellationToken ct = default)
        => CallAsync<IReadOnlyList<GitWorktreeDto>>(IpcJson.WorktreesList, new { repoPath }, ct);
    /// <summary>
    /// Performs the CreateWorktreeAsync operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    public Task<GitWorktreeDto> CreateWorktreeAsync(CreateWorktreeRequest request, CancellationToken ct = default)
        => CallAsync<GitWorktreeDto>(IpcJson.WorktreesCreate, request, ct);
    /// <summary>
    /// Performs the RemoveWorktreeAsync operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    public async Task RemoveWorktreeAsync(string repoPath, string worktreePath, bool force = false, CancellationToken ct = default)
        => await CallAsync<JsonElement>(IpcJson.WorktreesRemove, new { repoPath, worktreePath, force }, ct);
    public Task<WorkspaceCheckpointDto> CreateWorkspaceCheckpointAsync(CreateWorkspaceCheckpointRequest request, CancellationToken ct = default)
        => CallAsync<WorkspaceCheckpointDto>(IpcJson.CheckpointsCreate, request, ct);
    public Task<IReadOnlyList<WorkspaceCheckpointDto>> ListWorkspaceCheckpointsAsync(string repoPath, CancellationToken ct = default)
        => CallAsync<IReadOnlyList<WorkspaceCheckpointDto>>(IpcJson.CheckpointsList, new { repoPath }, ct);
    public async Task RestoreWorkspaceCheckpointFilesAsync(RestoreWorkspaceCheckpointRequest request, CancellationToken ct = default)
        => await CallAsync<JsonElement>(IpcJson.CheckpointsRestore, request, ct);
    /// <summary>
    /// Gets, sets, or exposes the ct member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public Task<IReadOnlyList<PendingDecisionDto>> ListPendingDecisionsAsync(CancellationToken ct = default)
        => CallAsync<IReadOnlyList<PendingDecisionDto>>(IpcJson.DecisionsList, null, ct);
    /// <summary>
    /// Performs the ResolveApprovalAsync operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    public Task<DecisionResolutionResult> ResolveApprovalAsync(
        string decisionId, ApprovalDecision decision, string resolvedBy, CancellationToken ct = default)
        => ResolveApprovalAsync(decisionId, decision, resolvedBy, alwaysAllowInProject: false, ct);
    /// <summary>
    /// Performs the ResolveApprovalAsync operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    public Task<DecisionResolutionResult> ResolveApprovalAsync(
        string decisionId, ApprovalDecision decision, string resolvedBy, bool alwaysAllowInProject, CancellationToken ct = default)
        => CallAsync<DecisionResolutionResult>(
            IpcJson.DecisionsResolveApproval,
            new { decisionId, decision = decision.ToString(), resolvedBy, alwaysAllowInProject },
            ct);
    /// <summary>
    /// Gets, sets, or exposes the ct member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public Task<IReadOnlyList<ApprovalRuleDto>> ListApprovalRulesAsync(string? workspacePath = null, CancellationToken ct = default)
        => CallAsync<IReadOnlyList<ApprovalRuleDto>>(IpcJson.ApprovalsRulesList, new { workspacePath }, ct);
    /// <summary>
    /// Performs the DeleteApprovalRuleAsync operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    public Task<bool> DeleteApprovalRuleAsync(string ruleId, CancellationToken ct = default)
        => CallAsync<bool>(IpcJson.ApprovalsRulesDelete, new { ruleId }, ct);
    /// <summary>
    /// Performs the ResolveQuestionAsync operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    public Task<DecisionResolutionResult> ResolveQuestionAsync(
        string decisionId, IReadOnlyList<QuestionAnswerDto>? answers, string resolvedBy, CancellationToken ct = default)
        => CallAsync<DecisionResolutionResult>(
            IpcJson.DecisionsResolveQuestion,
            new { decisionId, answers, resolvedBy },
            ct);
    /// <summary>
    /// Performs the GetAwayModeAsync operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    public Task<AwayModeStateDto> GetAwayModeAsync(CancellationToken ct = default)
        => CallAsync<AwayModeStateDto>(IpcJson.AwayGet, null, ct);
    /// <summary>
    /// Performs the SetAwayModeAsync operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    public Task<AwayModeStateDto> SetAwayModeAsync(bool enabled, CancellationToken ct = default)
        => CallAsync<AwayModeStateDto>(IpcJson.AwaySet, new { enabled }, ct);
    /// <summary>
    /// Performs the GetAwaySummaryAsync operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    public Task<AwaySummaryDto> GetAwaySummaryAsync(bool clear = false, CancellationToken ct = default)
        => CallAsync<AwaySummaryDto>(IpcJson.AwaySummary, new { clear }, ct);
    /// <summary>
    /// Performs the StartCrossAgentReviewAsync operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    public Task<CrossAgentReviewResultDto> StartCrossAgentReviewAsync(CrossAgentReviewRequest request, CancellationToken ct = default)
        => CallAsync<CrossAgentReviewResultDto>(IpcJson.OrchestrationReview, request, ct);
    /// <summary>
    /// Performs the StartAgentTeamAsync operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    public Task<AgentTeamRunDto> StartAgentTeamAsync(StartAgentTeamRequest request, CancellationToken ct = default)
        => CallAsync<AgentTeamRunDto>(IpcJson.OrchestrationTeam, request, ct);
    /// <summary>
    /// Performs the GetVillageAsync operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    public Task<VillageStateDto> GetVillageAsync(string workspacePath, CancellationToken ct = default)
        => CallAsync<VillageStateDto>(IpcJson.VillageGet, new { workspacePath }, ct);
    /// <summary>
    /// Performs the UpsertVillageDistrictAsync operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    public Task<VillageDistrictDto> UpsertVillageDistrictAsync(UpsertVillageDistrictRequest request, CancellationToken ct = default)
        => CallAsync<VillageDistrictDto>(IpcJson.VillageDistrictUpsert, request, ct);
    /// <summary>
    /// Performs the DeleteVillageDistrictAsync operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    public Task<bool> DeleteVillageDistrictAsync(string districtId, CancellationToken ct = default)
        => CallAsync<bool>(IpcJson.VillageDistrictDelete, new { districtId }, ct);
    /// <summary>
    /// Performs the RouteVillageTaskAsync operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    public Task<VillageRouteResultDto> RouteVillageTaskAsync(string workspacePath, string prompt, CancellationToken ct = default)
        => CallAsync<VillageRouteResultDto>(IpcJson.VillageRoute, new { workspacePath, prompt }, ct);
    /// <summary>
    /// Performs the DispatchVillageTaskAsync operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    public Task<VillageDispatchResultDto> DispatchVillageTaskAsync(VillageDispatchRequest request, CancellationToken ct = default)
        => CallAsync<VillageDispatchResultDto>(IpcJson.VillageDispatch, request, ct);
    /// <summary>
    /// Performs the GetCredentialStatusAsync operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    public Task<CredentialStoreStatusDto> GetCredentialStatusAsync(CancellationToken ct = default)
        => CallAsync<CredentialStoreStatusDto>(IpcJson.CredentialsStatus, null, ct);
    /// <summary>
    /// Performs the SetCredentialAsync operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    public async Task SetCredentialAsync(string key, string value, CancellationToken ct = default)
        => await CallAsync<JsonElement>(IpcJson.CredentialsSet, new { key, value }, ct);
    /// <summary>
    /// Performs the DeleteCredentialAsync operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    public Task<bool> DeleteCredentialAsync(string key, CancellationToken ct = default)
        => CallAsync<bool>(IpcJson.CredentialsDelete, new { key }, ct);
    /// <summary>
    /// Provides the documented public member of this PocketPilot type.
    /// Callers use it as part of the application API.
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
            await CallAsync<JsonElement>(IpcJson.EventsSubscribe, new { sessionId }, ct);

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
    /// Performs the DisposeAsync operation.
    /// It exposes this behavior to callers of the containing type.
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
