namespace PocketPilot.Contracts;

/// <summary>
/// Client contract for driving the local PocketPilot runtime over IPC or in-process.
/// </summary>
public interface IRuntimeClient
{
    Task<RuntimeStatusDto> GetStatusAsync(CancellationToken ct = default);
    Task<IReadOnlyList<WorkspaceDto>> ListWorkspacesAsync(CancellationToken ct = default);
    Task<WorkspaceDto> EnsureWorkspaceAsync(string path, CancellationToken ct = default);

    Task<MissionDto> CreateMissionAsync(CreateMissionRequest request, CancellationToken ct = default);
    Task<MissionDto> WrapSessionAsync(WrapSessionMissionRequest request, CancellationToken ct = default);
    Task<IReadOnlyList<MissionDto>> ListMissionsAsync(string? workspacePath = null, CancellationToken ct = default);
    Task<MissionDto?> GetMissionAsync(string missionId, CancellationToken ct = default);
    Task<bool> RequestMissionCandidateApprovalAsync(RequestMissionCandidateApproval request, CancellationToken ct = default);
    Task<bool> ApplyMissionCandidateAsync(ApplyMissionCandidateRequest request, CancellationToken ct = default);
    Task<IReadOnlyList<MissionContextEntry>> InspectMissionContextAsync(string missionId, CancellationToken ct = default);
    Task<MissionContextEntry> AddMissionContextAsync(AddMissionContextRequest request, CancellationToken ct = default);
    Task<bool> CorrectMissionContextAsync(CorrectMissionContextRequest request, CancellationToken ct = default);
    Task<bool> RemoveMissionContextAsync(RemoveMissionContextRequest request, CancellationToken ct = default);
    Task<MissionEventBatchDto> GetMissionEventsAfterAsync(string missionId, long afterSequence, CancellationToken ct = default);
    Task<MissionCandidateDto?> GetMissionCandidateAsync(string missionId, CancellationToken ct = default);
    Task<MissionIntegrationCandidateDto> CreateMissionIntegrationCandidateAsync(string missionId, CancellationToken ct = default);
    Task<MissionVerificationCheckDto> RecordMissionVerificationCheckAsync(RecordMissionVerificationCheckRequest request, CancellationToken ct = default);
    Task<MissionVerificationCheckDto> RunMissionVerificationCheckAsync(RunMissionVerificationCheckRequest request, CancellationToken ct = default);
    Task<bool> CancelMissionVerificationAsync(CancelMissionVerificationRequest request, CancellationToken ct = default);
    Task<MissionTaskDto> AddMissionTaskAsync(AddMissionTaskRequest request, CancellationToken ct = default);
    Task<MissionAttemptDto> StartMissionTaskAsync(StartMissionTaskRequest request, CancellationToken ct = default);
    Task<bool> CancelMissionTaskAsync(CancelMissionTaskRequest request, CancellationToken ct = default);
    Task<string> GetMissionDiffAsync(string missionId, CancellationToken ct = default);
    Task<MissionDto> PauseMissionAsync(MissionControlRequest request, CancellationToken ct = default);
    Task<MissionDto> ResumeMissionAsync(MissionControlRequest request, CancellationToken ct = default);

    Task<IReadOnlyList<SessionDto>> ListSessionsAsync(string? workspaceId = null, CancellationToken ct = default);
    Task<SessionDto?> GetSessionAsync(string sessionId, CancellationToken ct = default);
    Task<SessionDto> CreateSessionAsync(CreateSessionRequest request, CancellationToken ct = default);
    Task<SessionDto> AttachSessionAsync(AttachSessionRequest request, CancellationToken ct = default);
    Task<IReadOnlyList<SavedSessionInfoDto>> ListSavedSessionsAsync(string? provider = null, int limit = 10, CancellationToken ct = default);
    Task<bool> DeleteSessionAsync(string sessionId, CancellationToken ct = default);
    Task<SessionDto> SetSessionPermissionModeAsync(string sessionId, PermissionMode mode, CancellationToken ct = default);
    Task<SessionDto> SetSessionTaskModeAsync(string sessionId, AgentTaskMode mode, CancellationToken ct = default);
    Task<TaskPlanDto> GetTaskPlanAsync(string sessionId, CancellationToken ct = default);
    Task<TaskPlanDto> SaveTaskPlanAsync(SaveTaskPlanRequest request, CancellationToken ct = default);
    Task<SessionDto> ForkSessionAsync(string sessionId, string? title = null, CancellationToken ct = default);
    Task<SessionDto> ClearSessionContextAsync(string sessionId, CancellationToken ct = default);

    Task<TurnDto> StartTurnAsync(StartTurnRequest request, CancellationToken ct = default);
    Task<QueuedTurnDto?> EnqueueTurnAsync(string sessionId, string prompt, FollowUpMode mode = FollowUpMode.Queue,
        CancellationToken ct = default, TurnModelOptionsDto? modelOptions = null);
    Task<IReadOnlyList<ProviderModelDto>> ListProviderModelsAsync(string provider, CancellationToken ct = default);
    Task<IReadOnlyList<ProviderLimitsDto>> GetProviderUsageLimitsAsync(CancellationToken ct = default);
    Task<IReadOnlyList<QueuedTurnDto>> ListQueuedTurnsAsync(string sessionId, CancellationToken ct = default);
    Task<bool> CancelQueuedTurnAsync(string sessionId, string queuedTurnId, CancellationToken ct = default);
    Task<IReadOnlyList<TurnDto>> ListTurnsAsync(string sessionId, int limit = 50, CancellationToken ct = default);
    Task StopTurnAsync(string sessionId, CancellationToken ct = default);
    Task<SessionUsageDto?> GetSessionUsageAsync(string sessionId, CancellationToken ct = default);
    Task<WorkspaceUsageDto?> GetWorkspaceUsageAsync(string workspaceId, int days = 14, CancellationToken ct = default);

    Task<IReadOnlyList<FileEntryDto>> ListFilesAsync(string cwd, string? relativePath = null, CancellationToken ct = default);
    Task<FileContentDto> ReadFileAsync(string cwd, string relativePath, CancellationToken ct = default);
    Task WriteFileAsync(string cwd, string relativePath, string content, CancellationToken ct = default);
    Task<GitStatusDto> GetGitStatusAsync(string cwd, CancellationToken ct = default);
    Task<GitFileDiffDto> GetGitFileDiffAsync(string cwd, string relativePath, string? baseRef = null, string? targetRef = null, CancellationToken ct = default);
    Task<IReadOnlyList<GitCommitSummaryDto>> ListGitCommitsAsync(string cwd, int limit = 25, CancellationToken ct = default);
    Task<GitStatusDto> StageGitFilesAsync(string cwd, IReadOnlyList<string>? paths = null, CancellationToken ct = default);
    Task<GitStatusDto> UnstageGitFilesAsync(string cwd, IReadOnlyList<string>? paths = null, CancellationToken ct = default);
    Task<GitCommitResultDto> CommitGitAsync(string cwd, string message, bool stageAll = false, CancellationToken ct = default);
    Task<GitPushResultDto> PushGitAsync(string cwd, bool setUpstream = true, CancellationToken ct = default);
    Task<PullRequestInfoDto> CreatePullRequestAsync(CreatePrRequest request, CancellationToken ct = default);
    Task<PullRequestInfoDto> GetPullRequestStatusAsync(string cwd, CancellationToken ct = default);
    Task<PullRequestFeedbackDto> GetPullRequestFeedbackAsync(string cwd, CancellationToken ct = default);
    Task<IReadOnlyList<GitWorktreeDto>> ListWorktreesAsync(string repoPath, CancellationToken ct = default);
    Task<GitWorktreeDto> CreateWorktreeAsync(CreateWorktreeRequest request, CancellationToken ct = default);
    Task RemoveWorktreeAsync(string repoPath, string worktreePath, bool force = false, CancellationToken ct = default);
    Task<WorkspaceCheckpointDto> CreateWorkspaceCheckpointAsync(CreateWorkspaceCheckpointRequest request, CancellationToken ct = default);
    Task<IReadOnlyList<WorkspaceCheckpointDto>> ListWorkspaceCheckpointsAsync(string repoPath, CancellationToken ct = default);
    Task RestoreWorkspaceCheckpointFilesAsync(RestoreWorkspaceCheckpointRequest request, CancellationToken ct = default);

    Task<IReadOnlyList<PendingDecisionDto>> ListPendingDecisionsAsync(CancellationToken ct = default);
    Task<DecisionResolutionResult> ResolveApprovalAsync(string decisionId, ApprovalDecision decision, string resolvedBy, CancellationToken ct = default);
    Task<DecisionResolutionResult> ResolveApprovalAsync(string decisionId, ApprovalDecision decision, string resolvedBy, bool alwaysAllowInProject, CancellationToken ct = default);
    Task<DecisionResolutionResult> ResolveQuestionAsync(string decisionId, IReadOnlyList<QuestionAnswerDto>? answers, string resolvedBy, CancellationToken ct = default);
    Task<IReadOnlyList<ApprovalRuleDto>> ListApprovalRulesAsync(string? workspacePath = null, CancellationToken ct = default);
    Task<bool> DeleteApprovalRuleAsync(string ruleId, CancellationToken ct = default);

    Task<AwayModeStateDto> GetAwayModeAsync(CancellationToken ct = default);
    Task<AwayModeStateDto> SetAwayModeAsync(bool enabled, CancellationToken ct = default);
    Task<AwaySummaryDto> GetAwaySummaryAsync(bool clear = false, CancellationToken ct = default);

    Task<CrossAgentReviewResultDto> StartCrossAgentReviewAsync(CrossAgentReviewRequest request, CancellationToken ct = default);
    Task<AgentTeamRunDto> StartAgentTeamAsync(StartAgentTeamRequest request, CancellationToken ct = default);

    Task<VillageStateDto> GetVillageAsync(string workspacePath, CancellationToken ct = default);
    Task<VillageDistrictDto> UpsertVillageDistrictAsync(UpsertVillageDistrictRequest request, CancellationToken ct = default);
    Task<bool> DeleteVillageDistrictAsync(string districtId, CancellationToken ct = default);
    Task<VillageRouteResultDto> RouteVillageTaskAsync(string workspacePath, string prompt, CancellationToken ct = default);
    Task<VillageDispatchResultDto> DispatchVillageTaskAsync(VillageDispatchRequest request, CancellationToken ct = default);

    Task<CredentialStoreStatusDto> GetCredentialStatusAsync(CancellationToken ct = default);
    Task SetCredentialAsync(string key, string value, CancellationToken ct = default);
    Task<bool> DeleteCredentialAsync(string key, CancellationToken ct = default);

    IAsyncEnumerable<RuntimeEvent> SubscribeEventsAsync(string? sessionId = null, CancellationToken ct = default);
}
