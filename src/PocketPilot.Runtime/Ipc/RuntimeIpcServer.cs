using System.IO.Pipes;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using PocketPilot.Contracts;
using PocketPilot.Core;

namespace PocketPilot.Runtime.Ipc;

/// <summary>
/// Local JSON-RPC 2.0 server over Windows Named Pipes or Unix Domain Sockets.
/// Uses newline-delimited JSON framing so both .NET and Node.js/Electron clients can connect easily.
/// </summary>
public sealed class RuntimeIpcServer(PocketPilotRuntime runtime, string endpoint) : IAsyncDisposable
{
    private readonly CancellationTokenSource _cts = new();
    private Socket? _unixListener;
    private Task? _acceptLoop;
    /// <summary>
    /// Endpoint name or socket path used by local IPC clients.
    /// </summary>
    public string Endpoint { get; } = endpoint;
    /// <summary>
    /// Starts the platform-local listener and begins accepting IPC clients.
    /// </summary>
    public Task StartAsync(CancellationToken ct = default)
    {
        if (OperatingSystem.IsWindows())
        {
            _acceptLoop = Task.Run(() => AcceptNamedPipesLoopAsync(_cts.Token), CancellationToken.None);
        }
        else
        {
            string? dir = Path.GetDirectoryName(Endpoint);
            if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
            if (File.Exists(Endpoint)) File.Delete(Endpoint);

            _unixListener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            _unixListener.Bind(new UnixDomainSocketEndPoint(Endpoint));
            _unixListener.Listen(16);
            try { File.SetUnixFileMode(Endpoint, UnixFileMode.UserRead | UnixFileMode.UserWrite); }
            catch { /* best effort */ }

            _acceptLoop = Task.Run(() => AcceptUnixLoopAsync(_cts.Token), CancellationToken.None);
        }

        return Task.CompletedTask;
    }

    private async Task AcceptNamedPipesLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            NamedPipeServerStream? pipe = null;
            try
            {
                pipe = new NamedPipeServerStream(
                    Endpoint,
                    PipeDirection.InOut,
                    NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

                await pipe.WaitForConnectionAsync(ct);
                NamedPipeServerStream connected = pipe;
                pipe = null;
                _ = Task.Run(() => HandleClientAsync(connected, ct), CancellationToken.None);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                pipe?.Dispose();
                break;
            }
            catch (Exception ex)
            {
                pipe?.Dispose();
                Log.Debug($"IPC pipe accept error: {ex.Message}");
                try { await Task.Delay(200, ct); } catch (OperationCanceledException) { break; }
            }
        }
    }

    private async Task AcceptUnixLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _unixListener is not null)
        {
            try
            {
                Socket client = await _unixListener.AcceptAsync(ct);
                _ = Task.Run(async () =>
                {
                    await using NetworkStream stream = new NetworkStream(client, ownsSocket: true);
                    await HandleClientAsync(stream, ct);
                }, CancellationToken.None);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                Log.Debug($"IPC unix accept error: {ex.Message}");
                try { await Task.Delay(200, ct); } catch (OperationCanceledException) { break; }
            }
        }
    }

    private async Task HandleClientAsync(Stream stream, CancellationToken serverCt)
    {
        using CancellationTokenSource clientCts = CancellationTokenSource.CreateLinkedTokenSource(serverCt);
        SemaphoreSlim writeLock = new(1, 1);
        Task? subscriptionTask = null;
        List<Task> checkResponses = [];

        try
        {
            using StreamReader reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
            using StreamWriter writer = new StreamWriter(stream, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };

            async Task WriteLineAsync(object message)
            {
                string json = JsonSerializer.Serialize(message, IpcJson.Options);
                await writeLock.WaitAsync(clientCts.Token);
                try
                {
                    await writer.WriteLineAsync(json);
                }
                finally
                {
                    writeLock.Release();
                }
            }

            // Keep reading the pipe for cancellation and status while a local check runs.
            async Task RespondToCheckAsync(JsonElement id, JsonElement parameters)
            {
                object response;
                try { response = ResultResponse(id, await DispatchAsync(IpcJson.MissionsVerificationRun, parameters, clientCts.Token)); }
                catch (Exception ex) { response = ErrorResponse(id, -32000, ex.Message); }
                try { await WriteLineAsync(response); }
                catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException) { }
            }

            while (!clientCts.IsCancellationRequested)
            {
                string? line = await reader.ReadLineAsync(clientCts.Token);
                if (line is null) break;
                if (string.IsNullOrWhiteSpace(line)) continue;

                JsonElement? idElement = null;
                try
                {
                    using JsonDocument doc = JsonDocument.Parse(line);
                    JsonElement root = doc.RootElement;
                    if (root.TryGetProperty("id", out JsonElement idProp))
                        idElement = idProp.Clone();

                    string? method = root.TryGetProperty("method", out JsonElement m) ? m.GetString() : null;
                    JsonElement @params = root.TryGetProperty("params", out JsonElement p) ? p.Clone() : default;

                    if (string.IsNullOrWhiteSpace(method))
                    {
                        if (idElement is not null)
                            await WriteLineAsync(ErrorResponse(idElement.Value, -32600, "Missing method"));
                        continue;
                    }

                    if (string.Equals(method, IpcJson.EventsSubscribe, StringComparison.Ordinal))
                    {
                        string? sessionFilter = @params.ValueKind == JsonValueKind.Object &&
                            @params.TryGetProperty("sessionId", out JsonElement sf) &&
                            sf.ValueKind == JsonValueKind.String
                            ? sf.GetString()
                            : null;

                        async Task SubscribeAsync()
                        {
                            try
                            {
                                await foreach (RuntimeEvent ev in runtime.SubscribeEventsAsync(sessionFilter, clientCts.Token))
                                {
                                    await WriteLineAsync(new
                                    {
                                        jsonrpc = "2.0",
                                        method = IpcJson.EventNotification,
                                        @params = ev,
                                    });
                                }
                            }
                            catch (OperationCanceledException) { }
                            catch (IOException) { }
                            catch (Exception ex) { Log.Debug($"IPC event stream ended: {ex.Message}"); }
                        }
                        subscriptionTask ??= SubscribeAsync();
                        if (idElement is not null)
                            await WriteLineAsync(ResultResponse(idElement.Value, new { subscribed = true }));
                        continue;
                    }

                    if (method == IpcJson.MissionsVerificationRun)
                    {
                        if (idElement is null) continue;
                        checkResponses.RemoveAll(task => task.IsCompleted);
                        checkResponses.Add(RespondToCheckAsync(idElement.Value, @params));
                        continue;
                    }
                    object? result = await DispatchAsync(method, @params, clientCts.Token);
                    if (idElement is not null)
                        await WriteLineAsync(ResultResponse(idElement.Value, result));
                }
                catch (Exception ex)
                {
                    if (idElement is not null)
                    {
                        try { await WriteLineAsync(ErrorResponse(idElement.Value, -32000, ex.Message)); }
                        catch { break; }
                    }
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (IOException) { }
        catch (Exception ex)
        {
            Log.Debug($"IPC client error: {ex.Message}");
        }
        finally
        {
            clientCts.Cancel();
            await Task.WhenAll(checkResponses);
            if (subscriptionTask is not null)
            {
                try { await subscriptionTask; } catch { }
            }
            writeLock.Dispose();
            await stream.DisposeAsync();
        }
    }

    private async Task<object?> DispatchAsync(string method, JsonElement p, CancellationToken ct)
    {
        switch (method)
        {
            case IpcJson.RuntimeStatus:
                return await runtime.GetStatusAsync(ct);

            case IpcJson.WorkspacesList:
                return await runtime.ListWorkspacesAsync(ct);

            case IpcJson.WorkspacesEnsure:
                return await runtime.EnsureWorkspaceAsync(RequireString(p, "path"), ct);

            case IpcJson.MissionsCreate:
                return await runtime.CreateMissionAsync(p.Deserialize<CreateMissionRequest>(IpcJson.Options)
                    ?? throw new InvalidOperationException("Invalid create mission request."), ct);

            case IpcJson.MissionsWrapSession:
                return await runtime.WrapSessionAsync(p.Deserialize<WrapSessionMissionRequest>(IpcJson.Options)
                    ?? throw new InvalidOperationException("Invalid wrap session request."), ct);

            case IpcJson.MissionsList:
                return await runtime.ListMissionsAsync(OptionalString(p, "workspacePath"), ct);

            case IpcJson.MissionsCandidateApproval:
                return await runtime.RequestMissionCandidateApprovalAsync(p.Deserialize<RequestMissionCandidateApproval>(IpcJson.Options)
                    ?? throw new InvalidOperationException("Invalid candidate approval request."), ct);
            case IpcJson.MissionsCandidateApply:
                return await runtime.ApplyMissionCandidateAsync(p.Deserialize<ApplyMissionCandidateRequest>(IpcJson.Options)
                    ?? throw new InvalidOperationException("Invalid candidate application request."), ct);
            case IpcJson.MissionsGet:
                return await runtime.GetMissionAsync(RequireString(p, "missionId"), ct);
            case IpcJson.MissionsContextInspect:
                return await runtime.InspectMissionContextAsync(RequireString(p, "missionId"), ct);
            case IpcJson.MissionsContextAdd:
                return await runtime.AddMissionContextAsync(p.Deserialize<AddMissionContextRequest>(IpcJson.Options)
                    ?? throw new InvalidOperationException("Invalid mission context request."), ct);
            case IpcJson.MissionsContextCorrect:
                return await runtime.CorrectMissionContextAsync(p.Deserialize<CorrectMissionContextRequest>(IpcJson.Options)
                    ?? throw new InvalidOperationException("Invalid mission context correction."), ct);
            case IpcJson.MissionsContextRemove:
                return await runtime.RemoveMissionContextAsync(p.Deserialize<RemoveMissionContextRequest>(IpcJson.Options)
                    ?? throw new InvalidOperationException("Invalid mission context removal."), ct);
            case IpcJson.MissionsEvents:
                return await runtime.GetMissionEventsAfterAsync(RequireString(p, "missionId"), RequireLong(p, "afterSequence"), ct);

            case IpcJson.MissionsFindingList:
                return runtime.ListMissionReviewFindings(RequireString(p, "missionId"), RequireString(p, "candidateId"));
            case IpcJson.MissionsFindingAdd:
                return await runtime.AddMissionReviewFindingAsync(p.Deserialize<AddMissionReviewFindingRequest>(IpcJson.Options)
                    ?? throw new InvalidOperationException("Invalid review finding."), ct);
            case IpcJson.MissionsFindingRemove:
                return runtime.RemoveMissionReviewFinding(p.Deserialize<RemoveMissionReviewFindingRequest>(IpcJson.Options)
                    ?? throw new InvalidOperationException("Invalid review finding removal."));
            case IpcJson.MissionsCandidate:
                return await runtime.GetMissionCandidateAsync(RequireString(p, "missionId"), ct);
            case IpcJson.MissionsIntegrationCreate:
                return await runtime.CreateMissionIntegrationCandidateAsync(RequireString(p, "missionId"), ct);

            case IpcJson.MissionsVerificationRecord:
                return await runtime.RecordMissionVerificationCheckAsync(p.Deserialize<RecordMissionVerificationCheckRequest>(IpcJson.Options)
                    ?? throw new InvalidOperationException("Invalid mission verification request."), ct);
            case IpcJson.MissionsVerificationCancel:
                return await runtime.CancelMissionVerificationAsync(new CancelMissionVerificationRequest(
                    RequireString(p, "missionId"), RequireString(p, "operationId")), ct);
            case IpcJson.MissionsVerificationRun:
                return await runtime.RunMissionVerificationCheckAsync(p.Deserialize<RunMissionVerificationCheckRequest>(IpcJson.Options)
                    ?? throw new InvalidOperationException("Invalid mission verification run request."), ct);

            case IpcJson.MissionsTasksAdd:
                return await runtime.AddMissionTaskAsync(p.Deserialize<AddMissionTaskRequest>(IpcJson.Options)
                    ?? throw new InvalidOperationException("Invalid add mission task request."), ct);

            case IpcJson.MissionsPlanValidate:
            {
                Orchestration.MissionPlannerRollout.RequireEnabled(runtime.MissionPlannerEnabled);
                ValidateMissionPlanRequest request = p.Deserialize<ValidateMissionPlanRequest>(IpcJson.Options)
                    ?? throw new InvalidOperationException("Invalid mission plan validation request.");
                MissionDto mission = await runtime.GetMissionAsync(request.MissionId, ct)
                    ?? throw new InvalidOperationException("Mission was not found.");
                return Orchestration.MissionPlanValidator.Validate(request.Proposal, mission) with { MissionSequence = mission.Sequence };
            }
            case IpcJson.MissionsPlanApply:
                return await runtime.ApplyMissionPlanAsync(p.Deserialize<ApplyMissionPlanRequest>(IpcJson.Options)
                    ?? throw new InvalidOperationException("Invalid mission plan apply request."), ct);
            case IpcJson.MissionsPlanPropose:
            {
                Orchestration.MissionPlannerRollout.RequireEnabled(runtime.MissionPlannerEnabled);
                ProposeMissionPlanRequest request = p.Deserialize<ProposeMissionPlanRequest>(IpcJson.Options)
                    ?? throw new InvalidOperationException("Invalid mission plan proposal request.");
                MissionDto mission = await runtime.GetMissionAsync(request.MissionId, ct)
                    ?? throw new InvalidOperationException("Mission was not found.");
                return Orchestration.MissionPlanProposer.Propose(mission.Goal, request.Template,
                    request.WriteScope, request.RequiredChecks, mission);
            }

            case IpcJson.MissionsTasksStart:
                return await runtime.StartMissionTaskAsync(p.Deserialize<StartMissionTaskRequest>(IpcJson.Options)
                    ?? throw new InvalidOperationException("Invalid start mission task request."), ct);

            case IpcJson.MissionsTasksCancel:
                return await runtime.CancelMissionTaskAsync(p.Deserialize<CancelMissionTaskRequest>(IpcJson.Options)
                    ?? throw new InvalidOperationException("Invalid cancel mission task request."), ct);

            case IpcJson.MissionsDiff:
                return await runtime.GetMissionDiffAsync(RequireString(p, "missionId"), ct);

            case IpcJson.MissionsPause:
                return await runtime.PauseMissionAsync(p.Deserialize<MissionControlRequest>(IpcJson.Options)
                    ?? throw new InvalidOperationException("Invalid pause mission request."), ct);

            case IpcJson.MissionsResume:
                return await runtime.ResumeMissionAsync(p.Deserialize<MissionControlRequest>(IpcJson.Options)
                    ?? throw new InvalidOperationException("Invalid resume mission request."), ct);

            case IpcJson.SessionsList:
                return await runtime.ListSessionsAsync(OptionalString(p, "workspaceId"), ct);

            case IpcJson.SessionsGet:
                return await runtime.GetSessionAsync(RequireString(p, "sessionId"), ct);

            case IpcJson.SessionsCreate:
            {
                CreateSessionRequest req = p.Deserialize<CreateSessionRequest>(IpcJson.Options)
                    ?? throw new InvalidOperationException("Invalid create session request.");
                return await runtime.CreateSessionAsync(req, ct);
            }

            case IpcJson.SessionsAttach:
            {
                AttachSessionRequest req = p.Deserialize<AttachSessionRequest>(IpcJson.Options)
                    ?? throw new InvalidOperationException("Invalid attach session request.");
                return await runtime.AttachSessionAsync(req, ct);
            }

            case IpcJson.SessionsSaved:
            {
                string? provider = OptionalString(p, "provider");
                int limit = p.ValueKind == JsonValueKind.Object &&
                            p.TryGetProperty("limit", out JsonElement l) &&
                            l.TryGetInt32(out int n)
                    ? n
                    : 10;
                return await runtime.ListSavedSessionsAsync(provider, limit, ct);
            }

            case IpcJson.SessionsDelete:
                return await runtime.DeleteSessionAsync(RequireString(p, "sessionId"), ct);

            case IpcJson.SessionsUpdate:
                return await runtime.UpdateSessionAsync(
                    RequireString(p, "sessionId"), OptionalString(p, "title"), OptionalString(p, "provider"), ct);

            case IpcJson.SessionsSetPermissionMode:
            {
                string sessionId = RequireString(p, "sessionId");
                PermissionMode mode = Enum.Parse<PermissionMode>(RequireString(p, "mode"), ignoreCase: true);
                return await runtime.SetSessionPermissionModeAsync(sessionId, mode, ct);
            }
            case IpcJson.SessionsSetTaskMode:
            {
                string sessionId = RequireString(p, "sessionId");
                AgentTaskMode mode = Enum.TryParse(OptionalString(p, "mode"), true, out AgentTaskMode parsedMode)
                    ? parsedMode
                    : throw new InvalidOperationException("Invalid task mode.");
                return await runtime.SetSessionTaskModeAsync(sessionId, mode, ct);
            }
            case IpcJson.PlansGet:
                return await runtime.GetTaskPlanAsync(RequireString(p, "sessionId"), ct);

            case IpcJson.PlansSave:
            {
                SaveTaskPlanRequest request = p.Deserialize<SaveTaskPlanRequest>(IpcJson.Options)
                    ?? throw new InvalidOperationException("Invalid task plan request.");
                return await runtime.SaveTaskPlanAsync(request, ct);
            }

            case IpcJson.SessionsFork:
                return await runtime.ForkSessionAsync(RequireString(p, "sessionId"), OptionalString(p, "title"), ct);

            case IpcJson.SessionsClear:
                return await runtime.ClearSessionContextAsync(RequireString(p, "sessionId"), ct);

            case IpcJson.TurnsStart:
            {
                StartTurnRequest req = p.Deserialize<StartTurnRequest>(IpcJson.Options)
                    ?? throw new InvalidOperationException("Invalid start turn request.");
                return await runtime.StartTurnAsync(req, ct);
            }

            case IpcJson.TurnsQueue:
            {
                string sessionId = RequireString(p, "sessionId");
                string prompt = RequireString(p, "prompt");
                string? rawMode = OptionalString(p, "mode");
                FollowUpMode mode = !string.IsNullOrWhiteSpace(rawMode) &&
                                    Enum.TryParse<FollowUpMode>(rawMode, ignoreCase: true, out FollowUpMode parsed)
                    ? parsed
                    : FollowUpMode.Queue;
                TurnModelOptionsDto? modelOptions = p.TryGetProperty("modelOptions", out JsonElement options)
                    ? options.Deserialize<TurnModelOptionsDto>(IpcJson.Options)
                    : null;
                return await runtime.EnqueueTurnAsync(sessionId, prompt, mode, ct, modelOptions);
            }

            case IpcJson.ProviderModels:
                return await runtime.ListProviderModelsAsync(RequireString(p, "provider"), ct);

            case IpcJson.TurnsQueueList:
                return await runtime.ListQueuedTurnsAsync(RequireString(p, "sessionId"), ct);

            case IpcJson.TurnsQueueCancel:
                return await runtime.CancelQueuedTurnAsync(RequireString(p, "sessionId"), RequireString(p, "queuedTurnId"), ct);

            case IpcJson.TurnsList:
            {
                string sessionId = RequireString(p, "sessionId");
                int limit = p.ValueKind == JsonValueKind.Object &&
                            p.TryGetProperty("limit", out JsonElement l) &&
                            l.TryGetInt32(out int n)
                    ? n
                    : 50;
                return await runtime.ListTurnsAsync(sessionId, limit, ct);
            }

            case IpcJson.TurnsStop:
                await runtime.StopTurnAsync(RequireString(p, "sessionId"), ct);
                return new { ok = true };

            case IpcJson.UsageSession:
                return await runtime.GetSessionUsageAsync(RequireString(p, "sessionId"), ct);

            case IpcJson.ProviderUsageLimits:
                return await runtime.GetProviderUsageLimitsAsync(ct);

            case IpcJson.UsageWorkspace:
            {
                int days = p.ValueKind == JsonValueKind.Object &&
                           p.TryGetProperty("days", out JsonElement usageDays) &&
                           usageDays.TryGetInt32(out int n)
                    ? n
                    : 14;
                WorkspaceUsageDto? usage = await runtime.GetWorkspaceUsageAsync(RequireString(p, "workspaceId"), days, ct);
                return usage ?? throw new InvalidOperationException("Unknown workspace.");
            }

            case IpcJson.FilesTree:
                return await runtime.ListFilesAsync(RequireString(p, "cwd"), OptionalString(p, "relativePath"), ct);

            case IpcJson.FilesRead:
                return await runtime.ReadFileAsync(RequireString(p, "cwd"), RequireString(p, "relativePath"), ct);

            case IpcJson.FilesWrite:
                await runtime.WriteFileAsync(RequireString(p, "cwd"), RequireString(p, "relativePath"), RequireString(p, "content"), ct);
                return new { ok = true };

            case IpcJson.GitStatus:
                return await runtime.GetGitStatusAsync(RequireString(p, "cwd"), ct);

            case IpcJson.GitDiff:
                return await runtime.GetGitFileDiffAsync(
                    RequireString(p, "cwd"),
                    RequireString(p, "relativePath"),
                    OptionalString(p, "baseRef"),
                    OptionalString(p, "targetRef"),
                    ct);

            case IpcJson.GitCommits:
            {
                int limit = p.ValueKind == JsonValueKind.Object &&
                            p.TryGetProperty("limit", out JsonElement l) &&
                            l.TryGetInt32(out int n)
                    ? n
                    : 25;
                return await runtime.ListGitCommitsAsync(RequireString(p, "cwd"), limit, ct);
            }

            case IpcJson.GitCommitChanges:
                return await runtime.GetGitCommitChangesAsync(RequireString(p, "cwd"), RequireString(p, "commitSha"), ct);

            case IpcJson.GitStage:
            {
                string cwd = RequireString(p, "cwd");
                List<string>? paths = p.ValueKind == JsonValueKind.Object &&
                    p.TryGetProperty("paths", out JsonElement pe) &&
                    pe.ValueKind == JsonValueKind.Array
                    ? pe.Deserialize<List<string>>(IpcJson.Options)
                    : null;
                return await runtime.StageGitFilesAsync(cwd, paths, ct);
            }

            case IpcJson.GitUnstage:
            {
                string cwd = RequireString(p, "cwd");
                List<string>? paths = p.ValueKind == JsonValueKind.Object &&
                    p.TryGetProperty("paths", out JsonElement pe) &&
                    pe.ValueKind == JsonValueKind.Array
                    ? pe.Deserialize<List<string>>(IpcJson.Options)
                    : null;
                return await runtime.UnstageGitFilesAsync(cwd, paths, ct);
            }

            case IpcJson.GitCommit:
            {
                string cwd = RequireString(p, "cwd");
                string message = RequireString(p, "message");
                bool stageAll = p.ValueKind == JsonValueKind.Object &&
                                p.TryGetProperty("stageAll", out JsonElement sa) &&
                                sa.ValueKind == JsonValueKind.True;
                return await runtime.CommitGitAsync(cwd, message, stageAll, ct);
            }

            case IpcJson.GitPush:
            {
                string cwd = RequireString(p, "cwd");
                bool setUpstream = !(p.ValueKind == JsonValueKind.Object &&
                                     p.TryGetProperty("setUpstream", out JsonElement su) &&
                                     su.ValueKind == JsonValueKind.False);
                return await runtime.PushGitAsync(cwd, setUpstream, ct);
            }

            case IpcJson.GitPrCreate:
            {
                CreatePrRequest req = p.Deserialize<CreatePrRequest>(IpcJson.Options)
                    ?? throw new InvalidOperationException("Invalid create PR request.");
                return await runtime.CreatePullRequestAsync(req, ct);
            }

            case IpcJson.GitPrStatus:
                return await runtime.GetPullRequestStatusAsync(RequireString(p, "cwd"), ct);

            case IpcJson.GitPrFeedback:
                return await runtime.GetPullRequestFeedbackAsync(RequireString(p, "cwd"), ct);


            case IpcJson.WorktreesList:
                return await runtime.ListWorktreesAsync(RequireString(p, "repoPath"), ct);

            case IpcJson.WorktreesCreate:
            {
                CreateWorktreeRequest req = p.Deserialize<CreateWorktreeRequest>(IpcJson.Options)
                    ?? throw new InvalidOperationException("Invalid create worktree request.");
                return await runtime.CreateWorktreeAsync(req, ct);
            }

            case IpcJson.WorktreesRemove:
            {
                string repoPath = RequireString(p, "repoPath");
                string worktreePath = RequireString(p, "worktreePath");
                bool force = p.ValueKind == JsonValueKind.Object &&
                             p.TryGetProperty("force", out JsonElement fEl) &&
                             fEl.ValueKind == JsonValueKind.True;
                await runtime.RemoveWorktreeAsync(repoPath, worktreePath, force, ct);
                return new { ok = true };
            }

            case IpcJson.CheckpointsCreate:
            {
                CreateWorkspaceCheckpointRequest req = p.Deserialize<CreateWorkspaceCheckpointRequest>(IpcJson.Options)
                    ?? throw new InvalidOperationException("Invalid checkpoint request.");
                return await runtime.CreateWorkspaceCheckpointAsync(req, ct);
            }

            case IpcJson.CheckpointsList:
                return await runtime.ListWorkspaceCheckpointsAsync(RequireString(p, "repoPath"), ct);

            case IpcJson.CheckpointsRestore:
            {
                RestoreWorkspaceCheckpointRequest req = p.Deserialize<RestoreWorkspaceCheckpointRequest>(IpcJson.Options)
                    ?? throw new InvalidOperationException("Invalid checkpoint restore request.");
                await runtime.RestoreWorkspaceCheckpointFilesAsync(req, ct);
                return new { ok = true };
            }

            case IpcJson.DecisionsList:
                return await runtime.ListPendingDecisionsAsync(ct);

            case IpcJson.DecisionsResolveApproval:
            {
                string decisionId = RequireString(p, "decisionId");
                string rawDecision = RequireString(p, "decision");
                ApprovalDecision decision = Enum.Parse<ApprovalDecision>(rawDecision, ignoreCase: true);
                string resolvedBy = OptionalString(p, "resolvedBy") ?? "ipc";
                bool alwaysAllow = p.ValueKind == JsonValueKind.Object &&
                                   p.TryGetProperty("alwaysAllowInProject", out JsonElement aEl) &&
                                   aEl.ValueKind == JsonValueKind.True;
                return await runtime.ResolveApprovalAsync(decisionId, decision, resolvedBy, alwaysAllow, ct);
            }

            case IpcJson.ApprovalsRulesList:
                return await runtime.ListApprovalRulesAsync(OptionalString(p, "workspacePath"), ct);

            case IpcJson.ApprovalsRulesDelete:
                return await runtime.DeleteApprovalRuleAsync(RequireString(p, "ruleId"), ct);

            case IpcJson.DecisionsResolveQuestion:
            {
                string decisionId = RequireString(p, "decisionId");
                IReadOnlyList<QuestionAnswerDto>? answers = p.ValueKind == JsonValueKind.Object &&
                    p.TryGetProperty("answers", out JsonElement a) &&
                    a.ValueKind == JsonValueKind.Array
                    ? a.Deserialize<List<QuestionAnswerDto>>(IpcJson.Options)
                    : null;
                string resolvedBy = OptionalString(p, "resolvedBy") ?? "ipc";
                return await runtime.ResolveQuestionAsync(decisionId, answers, resolvedBy, ct);
            }

            case IpcJson.AwayGet:
                return await runtime.GetAwayModeAsync(ct);

            case IpcJson.AwaySet:
            {
                bool enabled = p.ValueKind == JsonValueKind.Object &&
                               p.TryGetProperty("enabled", out JsonElement el) &&
                               el.ValueKind == JsonValueKind.True;
                return await runtime.SetAwayModeAsync(enabled, ct);
            }

            case IpcJson.AwaySummary:
            {
                bool clear = p.ValueKind == JsonValueKind.Object &&
                             p.TryGetProperty("clear", out JsonElement el) &&
                             el.ValueKind == JsonValueKind.True;
                return await runtime.GetAwaySummaryAsync(clear, ct);
            }

            case IpcJson.OrchestrationReview:
            {
                CrossAgentReviewRequest req = p.Deserialize<CrossAgentReviewRequest>(IpcJson.Options)
                    ?? throw new InvalidOperationException("Invalid cross-agent review request.");
                return await runtime.StartCrossAgentReviewAsync(req, ct);
            }

            case IpcJson.OrchestrationTeam:
            {
                StartAgentTeamRequest req = p.Deserialize<StartAgentTeamRequest>(IpcJson.Options)
                    ?? throw new InvalidOperationException("Invalid agent team request.");
                return await runtime.StartAgentTeamAsync(req, ct);
            }

            case IpcJson.VillageGet:
                return await runtime.GetVillageAsync(RequireString(p, "workspacePath"), ct);

            case IpcJson.VillageDistrictUpsert:
            {
                UpsertVillageDistrictRequest req = p.Deserialize<UpsertVillageDistrictRequest>(IpcJson.Options)
                    ?? throw new InvalidOperationException("Invalid village district request.");
                return await runtime.UpsertVillageDistrictAsync(req, ct);
            }

            case IpcJson.VillageDistrictDelete:
                return await runtime.DeleteVillageDistrictAsync(RequireString(p, "districtId"), ct);

            case IpcJson.VillageRoute:
                return await runtime.RouteVillageTaskAsync(RequireString(p, "workspacePath"), RequireString(p, "prompt"), ct);

            case IpcJson.VillageDispatch:
            {
                VillageDispatchRequest req = p.Deserialize<VillageDispatchRequest>(IpcJson.Options)
                    ?? throw new InvalidOperationException("Invalid village dispatch request.");
                return await runtime.DispatchVillageTaskAsync(req, ct);
            }

            case IpcJson.CredentialsStatus:
                return await runtime.GetCredentialStatusAsync(ct);

            case IpcJson.CredentialsSet:
                await runtime.SetCredentialAsync(RequireString(p, "key"), RequireString(p, "value"), ct);
                return new { ok = true };

            case IpcJson.CredentialsDelete:
                return await runtime.DeleteCredentialAsync(RequireString(p, "key"), ct);

            case IpcJson.PluginsList:
                return runtime.ListAgentPlugins();

            case IpcJson.PluginsCatalog:
                return await runtime.GetAgentPluginCatalogAsync(RequireString(p, "url"), ct);

            case IpcJson.PluginsInstall:
            {
                InstallAgentPluginRequest req = p.Deserialize<InstallAgentPluginRequest>(IpcJson.Options)
                    ?? throw new InvalidOperationException("Invalid plugin install request.");
                return await runtime.InstallAgentPluginAsync(req, ct);
            }

            case IpcJson.PluginsSetEnabled:
                return await runtime.SetAgentPluginEnabledAsync(RequireString(p, "id"), p.TryGetProperty("enabled", out JsonElement pluginEnabled) && pluginEnabled.ValueKind == JsonValueKind.True, ct);

            case IpcJson.PluginsUninstall:
                return await runtime.UninstallAgentPluginAsync(RequireString(p, "id"), ct);

            case IpcJson.SkillsList:
                return runtime.ListAgentSkills(OptionalString(p, "workspacePath"));

            case IpcJson.SkillsSave:
            {
                SaveAgentSkillRequest req = p.Deserialize<SaveAgentSkillRequest>(IpcJson.Options)
                    ?? throw new InvalidOperationException("Invalid skill request.");
                return runtime.SaveAgentSkill(req);
            }

            case IpcJson.WorkflowsList:
                return runtime.ListWorkflows(OptionalString(p, "workspacePath"));

            case IpcJson.WorkflowsSave:
            {
                SaveWorkflowRequest req = p.Deserialize<SaveWorkflowRequest>(IpcJson.Options)
                    ?? throw new InvalidOperationException("Invalid workflow request.");
                return runtime.SaveWorkflow(req);
            }

            case IpcJson.WorkflowsDelete:
                return runtime.DeleteWorkflow(RequireString(p, "id"));

            case IpcJson.WorkflowsRun:
                return await runtime.StartWorkflowAsync(RequireString(p, "workflowId"), ct);

            case IpcJson.WorkflowsRunsList:
                return runtime.ListWorkflowRuns(OptionalString(p, "workflowId"));

            case IpcJson.WorkflowsResume:
                return await runtime.ResumeWorkflowAsync(RequireString(p, "runId"), ct);

            case IpcJson.WorkflowsCancel:
                return await runtime.CancelWorkflowAsync(RequireString(p, "runId"), ct);

            default:
                throw new InvalidOperationException($"Unknown IPC method '{method}'.");
        }
    }

    private static string RequireString(JsonElement p, string name)
        => OptionalString(p, name) ?? throw new InvalidOperationException($"Missing required parameter '{name}'.");

    private static long RequireLong(JsonElement p, string name)
        => p.ValueKind == JsonValueKind.Object && p.TryGetProperty(name, out JsonElement value) && value.TryGetInt64(out long result)
            ? result
            : throw new InvalidOperationException($"Missing or invalid numeric parameter '{name}'.");

    private static string? OptionalString(JsonElement p, string name)
        => p.ValueKind == JsonValueKind.Object &&
           p.TryGetProperty(name, out JsonElement val) &&
           val.ValueKind == JsonValueKind.String
            ? val.GetString()
            : null;

    private static object ResultResponse(JsonElement id, object? result)
        => new { jsonrpc = "2.0", id, result };

    private static object ErrorResponse(JsonElement id, int code, string message)
        => new { jsonrpc = "2.0", id, error = new { code, message } };
    /// <summary>
    /// Stops the listener, cancels active client handling, and removes the Unix socket path when applicable.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        if (_unixListener is not null)
        {
            try { _unixListener.Dispose(); } catch { }
            try { if (File.Exists(Endpoint)) File.Delete(Endpoint); } catch { }
        }
        if (_acceptLoop is not null)
        {
            try { await _acceptLoop.WaitAsync(TimeSpan.FromSeconds(2)); } catch { }
        }
        _cts.Dispose();
    }
}
