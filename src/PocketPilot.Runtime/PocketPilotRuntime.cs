using System.Diagnostics;
using System.Text;
using PocketPilot.Contracts;
using PocketPilot.Core;
using PocketPilot.Runtime.Approvals;
using PocketPilot.Runtime.Events;
using PocketPilot.Runtime.Handoff;
using PocketPilot.Runtime.Notifications;
using PocketPilot.Runtime.Orchestration;
using PocketPilot.Runtime.Persistence;

namespace PocketPilot.Runtime;

/// <summary>
/// Authoritative local runtime coordinating workspaces, sessions, agent providers,
/// turns, approvals, handoff, and channel bindings.
/// </summary>
public sealed class PocketPilotRuntime : IRuntimeClient, IAsyncDisposable
{
    public const string RuntimeVersion = "0.2.0";

    private sealed class LiveTurn
    {
        public required SessionDto Session { get; set; }
        public required string TurnId { get; init; }
        public required CancellationTokenSource Cts { get; init; }
        public string? ProviderTurnId { get; set; }
        public bool StopRequested { get; set; }
        public StringBuilder AssistantText { get; } = new();
        public TurnUsageDto? Usage { get; set; }
        public TaskCompletionSource Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class TurnEventCollector(RuntimeEventBus bus, LiveTurn liveTurn) : ITurnEventSink
    {
        public void Publish(RuntimeEvent runtimeEvent)
        {
            if (runtimeEvent is TextDeltaEvent delta)
            {
                lock (liveTurn.AssistantText)
                    liveTurn.AssistantText.Append(delta.Delta);
            }
            else if (runtimeEvent is TurnUsageEvent usageEvent)
            {
                liveTurn.Usage = usageEvent.Usage;
            }
            bus.Publish(runtimeEvent);
        }
    }

    private readonly AppConfig _config;
    private readonly SqliteSessionStore _store;
    private readonly WorkspaceService _workspaces;
    private readonly WorkspaceFileGitService _fileGit;
    private readonly WorkspaceWatcher _watcher;
    private readonly RuntimeEventBus _eventBus;
    private readonly ApprovalManager _approvals;
    private readonly NotificationRouter _notifications;
    private readonly TaskCoordinator _coordinator;
    private readonly VillageService _village;
    private readonly ExtensionManagementService _extensions;
    private readonly OsCredentialStore _credentials;
    private readonly Dictionary<string, IAgentProvider> _providers;
    private readonly List<string> _channelNames = new();
    private readonly object _turnsLock = new();
    private readonly Dictionary<string, LiveTurn> _activeTurns = new();
    private readonly Dictionary<string, List<QueuedTurnDto>> _queuedTurns = new();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, Task> _workflowTasks = new();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, CancellationTokenSource> _workflowCancellations = new();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> _workflowSessions = new();
    private readonly DateTimeOffset _startedAt = DateTimeOffset.UtcNow;

    public AppConfig Config => _config;
    public SqliteSessionStore Store => _store;
    public IWorkspaceService Workspaces => _workspaces;
    public RuntimeEventBus EventBus => _eventBus;
    public IApprovalService Approvals => _approvals;
    public NotificationRouter Notifications => _notifications;

    public PocketPilotRuntime(
        AppConfig config,
        SqliteSessionStore store,
        RuntimeEventBus eventBus,
        ApprovalManager approvals,
        IEnumerable<IAgentProvider> providers,
        OsCredentialStore? credentialStore = null)
    {
        _config = config;
        _store = store;
        _eventBus = eventBus;
        _approvals = approvals;
        _workspaces = new WorkspaceService(config, store);
        _fileGit = new WorkspaceFileGitService(config);
        _watcher = new WorkspaceWatcher(_fileGit, eventBus);
        _notifications = new NotificationRouter(
            eventBus,
            sessionId => _store.GetSession(sessionId)?.Label,
            config.AwayModeDefault);
        _coordinator = new TaskCoordinator(this, _fileGit);
        _village = new VillageService(this, _store);
        _extensions = new ExtensionManagementService(config, store);
        _credentials = credentialStore ?? new OsCredentialStore();
        _providers = providers.ToDictionary(p => p.Name, StringComparer.OrdinalIgnoreCase);

        (int interruptedTurns, int cancelledDecisions) = _store.RecoverInterruptedState();
        if (interruptedTurns > 0 || cancelledDecisions > 0)
            Log.Info($"Recovered runtime state: {interruptedTurns} interrupted turn(s), {cancelledDecisions} cancelled decision(s).");

        LegacyJsonMigrator.MigrateIfNeeded(config.DataDir, _store);

        if (!config.HasExplicitAllowedRoots)
        {
            foreach (WorkspaceDto ws in _store.ListWorkspaces())
                _config.AddAllowedRoot(ws.RootPath);
        }

        foreach (WorkspaceDto ws in _store.ListWorkspaces())
            _watcher.Watch(ws.RootPath);

        foreach (WorkflowRunDto pendingRun in _extensions.ListWorkflowRuns().Where(run => run.Status == "Running"))
        {
            WorkflowDefinitionDto? workflow = _extensions.ListWorkflows().FirstOrDefault(item => item.Id == pendingRun.WorkflowId);
            if (workflow is null) continue;
            List<string> stepStatuses = pendingRun.StepStatuses.ToList();
            if (pendingRun.CurrentStep < stepStatuses.Count && stepStatuses[pendingRun.CurrentStep] == "Running")
                stepStatuses[pendingRun.CurrentStep] = "Pending";
            WorkflowRunDto recovered = pendingRun with { StepStatuses = stepStatuses };
            CancellationTokenSource recoveredCts = new();
            _workflowCancellations[recovered.Id] = recoveredCts;
            _workflowTasks[recovered.Id] = Task.Run(() => ExecuteWorkflowAsync(workflow, recovered, recoveredCts.Token));
        }
    }

    public void RegisterChannelName(string name)
    {
        lock (_channelNames)
        {
            if (!_channelNames.Contains(name, StringComparer.OrdinalIgnoreCase))
                _channelNames.Add(name);
        }
    }

    public Task<RuntimeStatusDto> GetStatusAsync(CancellationToken ct = default)
    {
        int activeCount;
        lock (_turnsLock) activeCount = _activeTurns.Count;

        IReadOnlyList<string> channels;
        lock (_channelNames) channels = _channelNames.ToList();

        RuntimeStatusDto status = new RuntimeStatusDto(
            RuntimeVersion,
            Environment.ProcessId,
            _startedAt,
            _store.ListWorkspaces().Count,
            _store.ListSessions().Count,
            activeCount,
            _approvals.ListPending().Count,
            _providers.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase).ToList(),
            channels,
            _notifications.GetState().Enabled);
        return Task.FromResult(status);
    }

    public Task<AwayModeStateDto> GetAwayModeAsync(CancellationToken ct = default)
        => Task.FromResult(_notifications.GetState());

    public Task<AwayModeStateDto> SetAwayModeAsync(bool enabled, CancellationToken ct = default)
        => Task.FromResult(_notifications.SetAwayMode(enabled));

    public Task<AwaySummaryDto> GetAwaySummaryAsync(bool clear = false, CancellationToken ct = default)
        => Task.FromResult(_notifications.GetAwaySummary(clear));

    public Task<CrossAgentReviewResultDto> StartCrossAgentReviewAsync(CrossAgentReviewRequest request, CancellationToken ct = default)
        => _coordinator.StartCrossAgentReviewAsync(request, ct);

    public Task<AgentTeamRunDto> StartAgentTeamAsync(StartAgentTeamRequest request, CancellationToken ct = default)
        => _coordinator.StartAgentTeamAsync(request, ct);

    public IReadOnlyList<string> GetRegisteredProviders()
        => _providers.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase).ToList();

    public Task<VillageStateDto> GetVillageAsync(string workspacePath, CancellationToken ct = default)
        => Task.FromResult(_village.GetVillage(workspacePath));

    public Task<VillageDistrictDto> UpsertVillageDistrictAsync(UpsertVillageDistrictRequest request, CancellationToken ct = default)
        => Task.FromResult(_village.UpsertDistrict(request));

    public Task<bool> DeleteVillageDistrictAsync(string districtId, CancellationToken ct = default)
        => Task.FromResult(_village.DeleteDistrict(districtId));

    public Task<VillageRouteResultDto> RouteVillageTaskAsync(string workspacePath, string prompt, CancellationToken ct = default)
        => Task.FromResult(_village.RouteTask(workspacePath, prompt));

    public Task<VillageDispatchResultDto> DispatchVillageTaskAsync(VillageDispatchRequest request, CancellationToken ct = default)
        => _village.DispatchAsync(request, ct);

    public IReadOnlyList<AgentPluginManifestDto> ListAgentPlugins() => _extensions.ListPlugins();
    public Task<IReadOnlyList<AgentPluginCatalogEntryDto>> GetAgentPluginCatalogAsync(string url, CancellationToken ct = default) => _extensions.GetPluginCatalogAsync(url, ct);
    public Task<AgentPluginManifestDto> InstallAgentPluginAsync(InstallAgentPluginRequest request, CancellationToken ct = default) => _extensions.InstallPluginAsync(request, ct);
    public Task<AgentPluginManifestDto> SetAgentPluginEnabledAsync(string id, bool enabled, CancellationToken ct = default) => Task.FromResult(_extensions.SetPluginEnabled(id, enabled));
    public Task<bool> UninstallAgentPluginAsync(string id, CancellationToken ct = default) => Task.FromResult(_extensions.UninstallPlugin(id));
    public IReadOnlyList<AgentSkillDto> ListAgentSkills(string? workspacePath = null) => _extensions.ListSkills(workspacePath);
    public IReadOnlyList<AgentSkillDto> SaveAgentSkill(SaveAgentSkillRequest request) => _extensions.SaveSkill(request);
    public IReadOnlyList<WorkflowDefinitionDto> ListWorkflows(string? workspacePath = null) => _extensions.ListWorkflows(workspacePath);
    public WorkflowDefinitionDto SaveWorkflow(SaveWorkflowRequest request) => _extensions.SaveWorkflow(request);
    public bool DeleteWorkflow(string id) => _extensions.DeleteWorkflow(id);
    public IReadOnlyList<WorkflowRunDto> ListWorkflowRuns(string? workflowId = null) => _extensions.ListWorkflowRuns(workflowId);

    public Task<WorkflowRunDto> StartWorkflowAsync(string workflowId, CancellationToken ct = default)
    {
        WorkflowDefinitionDto workflow = _extensions.ListWorkflows().FirstOrDefault(item => item.Id == workflowId)
            ?? throw new InvalidOperationException("Workflow was not found.");
        if (!workflow.Enabled) throw new InvalidOperationException("Enable the workflow before running it.");
        WorkflowRunDto run = new(Guid.NewGuid().ToString("N"), workflow.Id, workflow.Name, "Running", 0,
            Enumerable.Repeat("Pending", workflow.Steps.Count).ToList(), null, DateTimeOffset.UtcNow, null,
            Enumerable.Repeat("", workflow.Steps.Count).ToList());
        _extensions.SaveWorkflowRun(run);
        CancellationTokenSource cts = new();
        _workflowCancellations[run.Id] = cts;
        _workflowTasks[run.Id] = Task.Run(() => ExecuteWorkflowAsync(workflow, run, cts.Token), CancellationToken.None);
        return Task.FromResult(run);
    }

    public Task<WorkflowRunDto> ResumeWorkflowAsync(string runId, CancellationToken ct = default)
    {
        WorkflowRunDto run = _extensions.ListWorkflowRuns().FirstOrDefault(item => item.Id == runId)
            ?? throw new InvalidOperationException("Workflow run was not found.");
        if (run.Status != "WaitingApproval") throw new InvalidOperationException("This workflow run is not waiting for approval.");
        WorkflowDefinitionDto workflow = _extensions.ListWorkflows().First(item => item.Id == run.WorkflowId);
        List<string> statuses = run.StepStatuses.ToList();
        statuses[run.CurrentStep] = "Approved";
        run = run with { Status = "Running", CurrentStep = run.CurrentStep + 1, StepStatuses = statuses, Error = null };
        _extensions.SaveWorkflowRun(run);
        CancellationTokenSource cts = new();
        _workflowCancellations[run.Id] = cts;
        _workflowTasks[run.Id] = Task.Run(() => ExecuteWorkflowAsync(workflow, run, cts.Token), CancellationToken.None);
        return Task.FromResult(run);
    }

    public async Task<WorkflowRunDto> CancelWorkflowAsync(string runId, CancellationToken ct = default)
    {
        WorkflowRunDto run = _extensions.ListWorkflowRuns().FirstOrDefault(item => item.Id == runId)
            ?? throw new InvalidOperationException("Workflow run was not found.");
        if (run.Status is not ("Running" or "WaitingApproval")) throw new InvalidOperationException("Workflow run is already finished.");
        if (run.Status == "WaitingApproval")
        {
            WorkflowRunDto cancelled = run with { Status = "Cancelled", CompletedAt = DateTimeOffset.UtcNow };
            _extensions.SaveWorkflowRun(cancelled);
            return cancelled;
        }
        if (_workflowCancellations.TryGetValue(runId, out CancellationTokenSource? cts)) cts.Cancel();
        if (_workflowSessions.TryGetValue(runId, out string? sessionId)) await StopTurnAsync(sessionId, ct);
        return run with { Status = "Cancelled", CompletedAt = DateTimeOffset.UtcNow };
    }

    private async Task ExecuteWorkflowAsync(WorkflowDefinitionDto workflow, WorkflowRunDto run, CancellationToken ct)
    {
        List<string> statuses = run.StepStatuses.ToList();
        List<string> results = (run.StepResults ?? []).ToList();
        while (results.Count < workflow.Steps.Count) results.Add("");
        try
        {
            for (int i = run.CurrentStep; i < workflow.Steps.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                WorkflowStepDto step = workflow.Steps[i];
                if (step.Kind == "approval")
                {
                    run = run with { Status = "WaitingApproval", CurrentStep = i, StepStatuses = statuses };
                    _extensions.SaveWorkflowRun(run);
                    return;
                }

                statuses[i] = "Running";
                run = run with { CurrentStep = i, StepStatuses = statuses };
                _extensions.SaveWorkflowRun(run);
                string cwd = workflow.WorkspacePath ?? _store.ListWorkspaces().FirstOrDefault()?.RootPath
                    ?? throw new InvalidOperationException("Open a workspace before running this workflow.");
                string provider = string.IsNullOrWhiteSpace(step.Provider) ? _providers.Keys.OrderBy(value => value, StringComparer.OrdinalIgnoreCase).FirstOrDefault() ?? "claude" : step.Provider;
                ct.ThrowIfCancellationRequested();
                SessionDto session = await CreateSessionAsync(new CreateSessionRequest(provider, cwd, Title: $"{workflow.Name}: {step.Name}"), ct);
                _workflowSessions[run.Id] = session.Id;
                string context = string.Join("\n\n", workflow.Steps.Take(i).Select((previous, index) =>
                    string.IsNullOrWhiteSpace(results[index]) ? null : $"### {previous.Name}\n{results[index]}" ).Where(text => text is not null));
                string prompt = string.IsNullOrWhiteSpace(context) ? step.Prompt ?? "" : $"{step.Prompt}\n\n## Prior workflow step results\n{context}";
                ct.ThrowIfCancellationRequested();
                TurnDto turn = await StartTurnAsync(new StartTurnRequest(session.Id, prompt), ct);
                if (ct.IsCancellationRequested)
                {
                    await StopTurnAsync(session.Id);
                    ct.ThrowIfCancellationRequested();
                }
                while (true)
                {
                    ct.ThrowIfCancellationRequested();
                    TurnDto? current = (await ListTurnsAsync(session.Id, 10, ct)).FirstOrDefault(item => item.Id == turn.Id);
                    if (current is null) throw new InvalidOperationException("Workflow agent turn disappeared.");
                    if (current.Status == TurnStatus.Completed) break;
                    if (current.Status is TurnStatus.Failed or TurnStatus.Interrupted) throw new InvalidOperationException(current.Error ?? "Workflow agent step failed.");
                    await Task.Delay(500, ct);
                }
                statuses[i] = "Completed";
                string resultText = (await ListTurnsAsync(session.Id, 10, ct)).FirstOrDefault(item => item.Id == turn.Id)?.AssistantText ?? "";
                results[i] = resultText.Length > 20_000 ? resultText[..20_000] + "\n[Result trimmed for workflow context.]" : resultText;
                _workflowSessions.TryRemove(run.Id, out _);
                run = run with { CurrentStep = i + 1, StepStatuses = statuses, StepResults = results };
                _extensions.SaveWorkflowRun(run);
            }
            _extensions.SaveWorkflowRun(run with { Status = "Completed", CurrentStep = workflow.Steps.Count, StepStatuses = statuses, StepResults = results, CompletedAt = DateTimeOffset.UtcNow });
        }
        catch (OperationCanceledException)
        {
            _extensions.SaveWorkflowRun(run with { Status = "Cancelled", StepStatuses = statuses, StepResults = results, CompletedAt = DateTimeOffset.UtcNow });
        }
        catch (Exception ex)
        {
            int index = Math.Clamp(run.CurrentStep, 0, Math.Max(0, statuses.Count - 1));
            if (statuses.Count > 0) statuses[index] = "Failed";
            _extensions.SaveWorkflowRun(run with { Status = "Failed", StepStatuses = statuses, StepResults = results, Error = ex.Message, CompletedAt = DateTimeOffset.UtcNow });
        }
        finally
        {
            _workflowTasks.TryRemove(run.Id, out _);
            _workflowSessions.TryRemove(run.Id, out _);
            if (_workflowCancellations.TryRemove(run.Id, out CancellationTokenSource? cts)) cts.Dispose();
        }
    }

    public Task<CredentialStoreStatusDto> GetCredentialStatusAsync(CancellationToken ct = default)
        => Task.FromResult(new CredentialStoreStatusDto(_credentials.BackendName, _credentials.ListKeys()));

    public Task SetCredentialAsync(string key, string value, CancellationToken ct = default)
    {
        _credentials.Set(key, value);
        return Task.CompletedTask;
    }

    public Task<bool> DeleteCredentialAsync(string key, CancellationToken ct = default)
        => Task.FromResult(_credentials.Delete(key));

    public Task<IReadOnlyList<WorkspaceDto>> ListWorkspacesAsync(CancellationToken ct = default)
        => _workspaces.ListWorkspacesAsync(ct);

    public async Task<WorkspaceDto> EnsureWorkspaceAsync(string path, CancellationToken ct = default)
    {
        WorkspaceDto ws = await _workspaces.EnsureWorkspaceAsync(path, ct);
        _watcher.Watch(ws.RootPath);
        return ws;
    }

    public Task<IReadOnlyList<SessionDto>> ListSessionsAsync(string? workspaceId = null, CancellationToken ct = default)
        => Task.FromResult(_store.ListSessions(workspaceId));

    public Task<SessionDto?> GetSessionAsync(string sessionId, CancellationToken ct = default)
        => Task.FromResult(_store.GetSession(sessionId));

    public Task<SessionDto> CreateSessionAsync(CreateSessionRequest request, CancellationToken ct = default)
    {
        string provider = request.Provider.Trim().ToLowerInvariant();
        if (!_providers.ContainsKey(provider))
            throw new InvalidOperationException($"Unknown provider '{request.Provider}'.");

        string cwd = _config.ResolveProjectPath(request.Cwd);
        WorkspaceDto workspace = _store.EnsureWorkspace(cwd);
        SessionDto session = _store.CreateSession(
            workspace.Id,
            provider,
            cwd,
            request.EngineSessionId,
            request.Title,
            permissionMode: request.PermissionMode ?? PermissionMode.Supervised);

        if (!string.IsNullOrWhiteSpace(request.ChannelType) && !string.IsNullOrWhiteSpace(request.ChannelPeerId))
            _store.BindChannelSession(request.ChannelType, request.ChannelPeerId, session.Id, setActive: true);

        _eventBus.Publish(new SessionUpdatedEvent(session, DateTimeOffset.UtcNow));
        return Task.FromResult(session);
    }

    public async Task<SessionDto> AttachSessionAsync(AttachSessionRequest request, CancellationToken ct = default)
    {
        string engineSessionId = request.EngineSessionId.Trim().TrimStart('#');
        string? requestedProvider = string.IsNullOrWhiteSpace(request.Provider)
            ? null
            : request.Provider.Trim().ToLowerInvariant();

        SavedSessionInfoDto? found = null;
        if (requestedProvider is not null)
        {
            if (!_providers.TryGetValue(requestedProvider, out IAgentProvider? provider))
                throw new InvalidOperationException($"Unknown provider '{requestedProvider}'.");
            found = await provider.FindSavedSessionAsync(engineSessionId, ct);
        }
        else
        {
            foreach (IAgentProvider provider in _providers.Values)
            {
                try
                {
                    found = await provider.FindSavedSessionAsync(engineSessionId, ct);
                    if (found is not null) break;
                }
                catch (Exception ex)
                {
                    Log.Debug($"Saved session lookup failed for {provider.Name}: {ex.Message}");
                }
            }
        }

        if (found is null)
            throw new InvalidOperationException("No saved session with that id was found under ALLOWED_ROOTS.");

        if (!Directory.Exists(found.Cwd))
            throw new InvalidOperationException($"The saved project folder no longer exists: {found.Cwd}");

        SessionDto? existing = _store.FindSessionByEngineId(found.Provider, found.EngineSessionId);
        SessionDto session;
        if (existing is not null)
        {
            session = existing;
        }
        else
        {
            WorkspaceDto workspace = _store.EnsureWorkspace(found.Cwd);
            string title = found.Preview.Length > 60 ? found.Preview[..60] : found.Preview;
            session = _store.CreateSession(workspace.Id, found.Provider, found.Cwd, found.EngineSessionId, title);
            _eventBus.Publish(new SessionUpdatedEvent(session, DateTimeOffset.UtcNow));
        }

        if (!string.IsNullOrWhiteSpace(request.ChannelType) && !string.IsNullOrWhiteSpace(request.ChannelPeerId))
            _store.BindChannelSession(request.ChannelType, request.ChannelPeerId, session.Id, setActive: true);

        return session;
    }

    public async Task<IReadOnlyList<SavedSessionInfoDto>> ListSavedSessionsAsync(
        string? provider = null,
        int limit = 10,
        CancellationToken ct = default)
    {
        List<SavedSessionInfoDto> results = new();
        IEnumerable<IAgentProvider> targets = string.IsNullOrWhiteSpace(provider)
            ? _providers.Values
            : _providers.TryGetValue(provider.Trim(), out IAgentProvider? single) ? new[] { single } : Array.Empty<IAgentProvider>();

        foreach (IAgentProvider target in targets)
        {
            try
            {
                IReadOnlyList<SavedSessionInfoDto> items = await target.ListSavedSessionsAsync(limit, ct);
                results.AddRange(items);
            }
            catch (Exception ex)
            {
                Log.Debug($"ListSavedSessions failed for {target.Name}: {ex.Message}");
            }
        }

        return results;
    }

    public async Task<bool> DeleteSessionAsync(string sessionId, CancellationToken ct = default)
    {
        SessionDto? session = _store.GetSession(sessionId);
        if (session is null) return false;
        await StopTurnAsync(session.Id, ct);
        return _store.DeleteSession(session.Id);
    }

    public Task<SessionDto> UpdateSessionAsync(string sessionId, string? title, string? provider, CancellationToken ct = default)
    {
        SessionDto current = _store.GetSession(sessionId)
            ?? throw new InvalidOperationException($"Session '{sessionId}' not found.");
        lock (_turnsLock)
        {
            if (_activeTurns.ContainsKey(sessionId))
                throw new InvalidOperationException("Stop the running turn before renaming the chat or changing its provider.");
        }
        if (!string.IsNullOrWhiteSpace(provider) && !_providers.ContainsKey(provider.Trim().ToLowerInvariant()))
            throw new InvalidOperationException($"Provider '{provider}' is not registered.");
        bool switchingProvider = !string.IsNullOrWhiteSpace(provider) &&
            !string.Equals(current.Provider, provider.Trim(), StringComparison.OrdinalIgnoreCase);
        string? handoff = switchingProvider ? BuildSessionContextHandoff(sessionId) : null;
        SessionDto updated = _store.UpdateSessionDetails(sessionId, title, provider, handoff)
            ?? throw new InvalidOperationException($"Session '{sessionId}' not found.");
        _eventBus.Publish(new SessionUpdatedEvent(updated, DateTimeOffset.UtcNow));
        return Task.FromResult(updated);
    }

    public Task<TurnDto> StartTurnAsync(StartTurnRequest request, CancellationToken ct = default)
    {
        SessionDto session = _store.GetSession(request.SessionId)
            ?? throw new InvalidOperationException($"Session '{request.SessionId}' not found.");

        if (!_providers.TryGetValue(session.Provider, out IAgentProvider? provider))
            throw new InvalidOperationException($"Provider '{session.Provider}' is not registered.");

        ValidateModelOptions(session.Provider, request.ModelOptions);
        TurnDto turn = _store.CreateTurn(session.Id, request.Prompt);
        LiveTurn liveTurn = new LiveTurn
        {
            Session = session,
            TurnId = turn.Id,
            Cts = new CancellationTokenSource(),
        };

        lock (_turnsLock)
        {
            if (_activeTurns.ContainsKey(session.Id))
            {
                _store.CompleteTurn(turn.Id, TurnStatus.Failed, null, "Session already has a running turn.");
                throw new InvalidOperationException("Session is already working on another turn.");
            }
            _activeTurns[session.Id] = liveTurn;
        }

        SessionDto runningSession = _store.UpdateSessionStatus(session.Id, SessionStatus.Running) ?? session with { Status = SessionStatus.Running };
        liveTurn.Session = runningSession;
        string? handoff = _store.ConsumeSessionContextHandoff(session.Id);
        StartTurnRequest providerRequest = handoff is null
            ? request
            : request with { Prompt = $"{handoff}\n\n## Current user message\n{request.Prompt}" };
        _eventBus.Publish(new SessionUpdatedEvent(runningSession, DateTimeOffset.UtcNow));
        _eventBus.Publish(new TurnStartedEvent(
            session.Id,
            turn.Id,
            request.Prompt,
            request.Announced,
            request.Attachment,
            DateTimeOffset.UtcNow));

        _ = Task.Run(() => ExecuteTurnAsync(provider, liveTurn, providerRequest));
        return Task.FromResult(turn);
    }

    private string BuildSessionContextHandoff(string sessionId)
    {
        IReadOnlyList<TurnDto> turns = _store.ListTurns(sessionId, int.MaxValue);
        System.Text.StringBuilder transcript = new();
        transcript.AppendLine("## Conversation context from this agent chat");
        transcript.AppendLine("Continue this same task using the prior conversation below. Preserve the decisions and constraints in this history.");
        foreach (TurnDto turn in turns)
        {
            transcript.AppendLine();
            transcript.AppendLine("### User");
            transcript.AppendLine(turn.Prompt);
            if (!string.IsNullOrWhiteSpace(turn.AssistantText))
            {
                transcript.AppendLine("### Assistant");
                transcript.AppendLine(turn.AssistantText);
            }
        }
        return transcript.ToString();
    }

    public Task<IReadOnlyList<TurnDto>> ListTurnsAsync(string sessionId, int limit = 50, CancellationToken ct = default)
    {
        SessionDto? session = _store.GetSession(sessionId);
        return Task.FromResult<IReadOnlyList<TurnDto>>(session is null ? [] : _store.ListTurns(session.Id, limit));
    }

    public Task<IReadOnlyList<ProviderModelDto>> ListProviderModelsAsync(string provider, CancellationToken ct = default)
        => _providers.GetValueOrDefault(provider) is IAgentModelCatalog catalog
            ? catalog.ListModelsAsync(ct)
            : Task.FromResult<IReadOnlyList<ProviderModelDto>>([]);

    public async Task<IReadOnlyList<ProviderLimitsDto>> GetProviderUsageLimitsAsync(CancellationToken ct = default)
    {
        List<ProviderLimitsDto> results = [];
        foreach (IAgentProvider provider in _providers.Values.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase))
        {
            if (provider is not IAgentUsageLimits limits)
            {
                results.Add(new ProviderLimitsDto(provider.Name, [], DateTimeOffset.UtcNow,
                    "This provider does not expose account quota data."));
                continue;
            }
            try
            {
                ProviderLimitsDto? result = await limits.GetUsageLimitsAsync(ct);
                results.Add(result ?? new ProviderLimitsDto(provider.Name, [], DateTimeOffset.UtcNow,
                    "Quota data is not available yet. Start a provider turn to refresh it."));
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception)
            {
                results.Add(new ProviderLimitsDto(provider.Name, [], DateTimeOffset.UtcNow,
                    "Could not read quota data. Check the provider sign-in and try again."));
            }
        }
        return results;
    }

    private void ValidateModelOptions(string provider, TurnModelOptionsDto? options)
    {
        if (options is null || (options.Model is null && options.Effort is null)) return;
        if (_providers.GetValueOrDefault(provider) is not IAgentModelCatalog)
            throw new InvalidOperationException($"Provider '{provider}' does not support model or effort selection.");

        if (!IsValidModelOption(options.Model) || !IsValidModelOption(options.Effort))
            throw new InvalidOperationException("Invalid model or effort value.");
    }

    private static bool IsValidModelOption(string? value)
        => value is null || (value.Length is > 0 and <= 512 && value[0] != '-' &&
            !value.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)));

    public Task<SessionUsageDto?> GetSessionUsageAsync(string sessionId, CancellationToken ct = default)
        => Task.FromResult(_store.GetSessionUsage(sessionId));

    public Task<WorkspaceUsageDto?> GetWorkspaceUsageAsync(string workspaceId, int days = 14, CancellationToken ct = default)
        => Task.FromResult(_store.GetWorkspaceUsage(workspaceId, days));

    public Task<IReadOnlyList<FileEntryDto>> ListFilesAsync(string cwd, string? relativePath = null, CancellationToken ct = default)
        => Task.FromResult(_fileGit.ListDirectory(cwd, relativePath));

    public Task<FileContentDto> ReadFileAsync(string cwd, string relativePath, CancellationToken ct = default)
        => Task.FromResult(_fileGit.ReadFile(cwd, relativePath));

    public Task WriteFileAsync(string cwd, string relativePath, string content, CancellationToken ct = default)
    {
        _fileGit.WriteFile(cwd, relativePath, content);
        return Task.CompletedTask;
    }

    public Task<GitStatusDto> GetGitStatusAsync(string cwd, CancellationToken ct = default)
    {
        _watcher.Watch(cwd);
        return _fileGit.GetGitStatusAsync(cwd, ct);
    }

    public Task<GitFileDiffDto> GetGitFileDiffAsync(
        string cwd,
        string relativePath,
        string? baseRef = null,
        string? targetRef = null,
        CancellationToken ct = default)
    {
        _watcher.Watch(cwd);
        return _fileGit.GetGitFileDiffAsync(cwd, relativePath, baseRef, targetRef, ct);
    }

    public Task<IReadOnlyList<GitCommitSummaryDto>> ListGitCommitsAsync(string cwd, int limit = 25, CancellationToken ct = default)
        => _fileGit.ListRecentCommitsAsync(cwd, limit, ct);

    public Task<GitStatusDto> GetGitCommitChangesAsync(string cwd, string commitSha, CancellationToken ct = default)
        => _fileGit.GetGitCommitChangesAsync(cwd, commitSha, ct);

    public async Task<GitStatusDto> StageGitFilesAsync(string cwd, IReadOnlyList<string>? paths = null, CancellationToken ct = default)
    {
        GitStatusDto status = await _fileGit.StageFilesAsync(cwd, paths, ct);
        _eventBus.Publish(new GitStatusChangedEvent(_config.ResolveProjectPath(cwd), status, DateTimeOffset.UtcNow));
        return status;
    }

    public async Task<GitStatusDto> UnstageGitFilesAsync(string cwd, IReadOnlyList<string>? paths = null, CancellationToken ct = default)
    {
        GitStatusDto status = await _fileGit.UnstageFilesAsync(cwd, paths, ct);
        _eventBus.Publish(new GitStatusChangedEvent(_config.ResolveProjectPath(cwd), status, DateTimeOffset.UtcNow));
        return status;
    }

    public async Task<GitCommitResultDto> CommitGitAsync(string cwd, string message, bool stageAll = false, CancellationToken ct = default)
    {
        GitCommitResultDto result = await _fileGit.CommitAsync(cwd, message, stageAll, ct);
        if (result.Ok)
        {
            GitStatusDto status = await _fileGit.GetGitStatusAsync(cwd, ct);
            _eventBus.Publish(new GitStatusChangedEvent(_config.ResolveProjectPath(cwd), status, DateTimeOffset.UtcNow));
        }
        return result;
    }

    public Task<GitPushResultDto> PushGitAsync(string cwd, bool setUpstream = true, CancellationToken ct = default)
        => _fileGit.PushAsync(cwd, setUpstream, ct);

    public Task<PullRequestInfoDto> CreatePullRequestAsync(CreatePrRequest request, CancellationToken ct = default)
        => _fileGit.CreatePullRequestAsync(request, ct);

    public Task<PullRequestInfoDto> GetPullRequestStatusAsync(string cwd, CancellationToken ct = default)
        => _fileGit.GetPullRequestStatusAsync(cwd, ct);

    public Task<IReadOnlyList<GitWorktreeDto>> ListWorktreesAsync(string repoPath, CancellationToken ct = default)
        => _fileGit.ListWorktreesAsync(repoPath, ct);

    public Task<GitWorktreeDto> CreateWorktreeAsync(CreateWorktreeRequest request, CancellationToken ct = default)
        => _fileGit.CreateWorktreeAsync(request.RepoPath, request.BranchName, request.BaseRef, ct);

    public Task RemoveWorktreeAsync(string repoPath, string worktreePath, bool force = false, CancellationToken ct = default)
        => _fileGit.RemoveWorktreeAsync(repoPath, worktreePath, force, ct);

    public async Task StopTurnAsync(string sessionId, CancellationToken ct = default)
    {
        SessionDto? session = _store.GetSession(sessionId);
        string resolvedId = session?.Id ?? sessionId;

        LiveTurn? liveTurn;
        lock (_turnsLock)
        {
            if (!_activeTurns.TryGetValue(resolvedId, out liveTurn))
                return;
            liveTurn.StopRequested = true;
        }

        _approvals.CancelForSession(resolvedId, "Session stopped");

        try
        {
            if (_providers.TryGetValue(liveTurn.Session.Provider, out IAgentProvider? provider))
                await provider.InterruptAsync(liveTurn.Session, liveTurn.ProviderTurnId, ct);
        }
        catch (Exception ex)
        {
            Log.Debug($"Provider interrupt failed for {resolvedId}: {ex.Message}");
        }

        try { liveTurn.Cts.Cancel(); } catch { /* already disposed */ }

        using CancellationTokenSource waitCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        waitCts.CancelAfter(TimeSpan.FromSeconds(15));
        try
        {
            await liveTurn.Completion.Task.WaitAsync(waitCts.Token);
        }
        catch (OperationCanceledException)
        {
            // Best-effort wait
        }
    }

    public bool IsSessionBusy(string sessionId)
    {
        lock (_turnsLock)
            return _activeTurns.ContainsKey(sessionId);
    }

    /// <summary>Correlates an external approval request (e.g. Claude hook) to an active session and turn.</summary>
    public (string? SessionId, string? TurnId, string? SessionLabel) CorrelateApproval(string? engineSessionId, string cwd)
    {
        lock (_turnsLock)
        {
            if (!string.IsNullOrWhiteSpace(engineSessionId))
            {
                LiveTurn? byEngine = _activeTurns.Values.FirstOrDefault(t =>
                    string.Equals(t.Session.EngineSessionId, engineSessionId, StringComparison.Ordinal));
                if (byEngine is not null)
                    return (byEngine.Session.Id, byEngine.TurnId, byEngine.Session.Label);
            }

            if (!string.IsNullOrWhiteSpace(cwd))
            {
                string full = Path.GetFullPath(cwd).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                StringComparison cmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
                LiveTurn? byCwd = _activeTurns.Values.FirstOrDefault(t =>
                    string.Equals(t.Session.Cwd.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), full, cmp));
                if (byCwd is not null)
                    return (byCwd.Session.Id, byCwd.TurnId, byCwd.Session.Label);
            }
        }

        if (!string.IsNullOrWhiteSpace(engineSessionId))
        {
            SessionDto? persisted = _store.FindSessionByEngineId("claude", engineSessionId);
            if (persisted is not null)
                return (persisted.Id, null, persisted.Label);
        }

        return (null, null, null);
    }

    public Task<SessionDto> SetSessionPermissionModeAsync(
        string sessionId,
        PermissionMode mode,
        CancellationToken ct = default)
    {
        SessionDto updated = _store.UpdateSessionPermissionMode(sessionId, mode)
            ?? throw new InvalidOperationException($"Session '{sessionId}' not found.");
        _eventBus.Publish(new SessionUpdatedEvent(updated, DateTimeOffset.UtcNow));
        return Task.FromResult(updated);
    }

    public Task<SessionDto> ForkSessionAsync(
        string sessionId,
        string? title = null,
        CancellationToken ct = default)
    {
        SessionDto source = _store.GetSession(sessionId)
            ?? throw new InvalidOperationException($"Session '{sessionId}' not found.");
        string forkedTitle = string.IsNullOrWhiteSpace(title)
            ? $"{source.Title} (fork)"
            : title.Trim();
        SessionDto forked = _store.CreateSession(
            source.WorkspaceId,
            source.Provider,
            source.Cwd,
            source.EngineSessionId,
            forkedTitle,
            permissionMode: source.PermissionMode);
        _eventBus.Publish(new SessionUpdatedEvent(forked, DateTimeOffset.UtcNow));
        return Task.FromResult(forked);
    }

    public Task<SessionDto> ClearSessionContextAsync(
        string sessionId,
        CancellationToken ct = default)
    {
        SessionDto updated = _store.UpdateSessionEngineId(sessionId, null)
            ?? throw new InvalidOperationException($"Session '{sessionId}' not found.");
        _store.ClearSessionContextHandoff(sessionId);
        _eventBus.Publish(new SessionUpdatedEvent(updated, DateTimeOffset.UtcNow));
        return Task.FromResult(updated);
    }

    public async Task<QueuedTurnDto?> EnqueueTurnAsync(
        string sessionId,
        string prompt,
        FollowUpMode mode = FollowUpMode.Queue,
        CancellationToken ct = default,
        TurnModelOptionsDto? modelOptions = null)
    {
        SessionDto session = _store.GetSession(sessionId)
            ?? throw new InvalidOperationException($"Session '{sessionId}' not found.");

        ValidateModelOptions(session.Provider, modelOptions);
        StartTurnRequest request = new(session.Id, prompt, ModelOptions: modelOptions);
        bool busy;
        lock (_turnsLock) busy = _activeTurns.ContainsKey(session.Id);

        if (!busy)
        {
            await StartTurnAsync(request, ct);
            return null;
        }

        if (mode == FollowUpMode.Steer)
        {
            await StopTurnAsync(session.Id, ct);
            await StartTurnAsync(request, ct);
            return null;
        }

        QueuedTurnDto queued = new(
            Guid.NewGuid().ToString("N")[..10],
            session.Id,
            prompt,
            DateTimeOffset.UtcNow,
            modelOptions);

        IReadOnlyList<QueuedTurnDto> snapshot;
        lock (_turnsLock)
        {
            if (!_queuedTurns.TryGetValue(session.Id, out List<QueuedTurnDto>? list))
            {
                list = [];
                _queuedTurns[session.Id] = list;
            }
            list.Add(queued);
            snapshot = list.ToList();
        }

        _eventBus.Publish(new TurnQueueUpdatedEvent(session.Id, snapshot, DateTimeOffset.UtcNow));
        return queued;
    }

    public Task<IReadOnlyList<QueuedTurnDto>> ListQueuedTurnsAsync(string sessionId, CancellationToken ct = default)
    {
        SessionDto? session = _store.GetSession(sessionId);
        string resolvedId = session?.Id ?? sessionId;
        lock (_turnsLock)
        {
            if (_queuedTurns.TryGetValue(resolvedId, out List<QueuedTurnDto>? list))
                return Task.FromResult<IReadOnlyList<QueuedTurnDto>>(list.ToList());
            return Task.FromResult<IReadOnlyList<QueuedTurnDto>>([]);
        }
    }

    public Task<bool> CancelQueuedTurnAsync(string sessionId, string queuedTurnId, CancellationToken ct = default)
    {
        SessionDto? session = _store.GetSession(sessionId);
        string resolvedId = session?.Id ?? sessionId;
        IReadOnlyList<QueuedTurnDto>? snapshot = null;
        bool removed = false;
        lock (_turnsLock)
        {
            if (_queuedTurns.TryGetValue(resolvedId, out List<QueuedTurnDto>? list))
            {
                int idx = list.FindIndex(q => string.Equals(q.Id, queuedTurnId, StringComparison.Ordinal));
                if (idx >= 0)
                {
                    list.RemoveAt(idx);
                    removed = true;
                    snapshot = list.ToList();
                }
            }
        }

        if (removed && snapshot is not null)
            _eventBus.Publish(new TurnQueueUpdatedEvent(resolvedId, snapshot, DateTimeOffset.UtcNow));

        return Task.FromResult(removed);
    }

    public Task<IReadOnlyList<PendingDecisionDto>> ListPendingDecisionsAsync(CancellationToken ct = default)
        => Task.FromResult(_approvals.ListPending());

    public Task<DecisionResolutionResult> ResolveApprovalAsync(
        string decisionId,
        ApprovalDecision decision,
        string resolvedBy,
        CancellationToken ct = default)
        => Task.FromResult(_approvals.ResolveApproval(decisionId, decision, resolvedBy, alwaysAllowInProject: false));

    public Task<DecisionResolutionResult> ResolveApprovalAsync(
        string decisionId,
        ApprovalDecision decision,
        string resolvedBy,
        bool alwaysAllowInProject,
        CancellationToken ct = default)
        => Task.FromResult(_approvals.ResolveApproval(decisionId, decision, resolvedBy, alwaysAllowInProject));

    public Task<IReadOnlyList<ApprovalRuleDto>> ListApprovalRulesAsync(string? workspacePath = null, CancellationToken ct = default)
        => Task.FromResult(_approvals.ListApprovalRules(workspacePath));

    public Task<bool> DeleteApprovalRuleAsync(string ruleId, CancellationToken ct = default)
        => Task.FromResult(_approvals.DeleteApprovalRule(ruleId));

    public Task<DecisionResolutionResult> ResolveQuestionAsync(
        string decisionId,
        IReadOnlyList<QuestionAnswerDto>? answers,
        string resolvedBy,
        CancellationToken ct = default)
        => Task.FromResult(_approvals.ResolveQuestion(decisionId, answers, resolvedBy));

    public IAsyncEnumerable<RuntimeEvent> SubscribeEventsAsync(string? sessionId = null, CancellationToken ct = default)
        => _eventBus.SubscribeAsync(sessionId, ct);

    /// <summary>Stops an active session and resumes it in a local PC terminal.</summary>
    public async Task<(bool Ok, string Message)> MoveSessionToPcAsync(
        string sessionId,
        string? unbindChannelType = null,
        string? unbindChannelPeerId = null,
        CancellationToken ct = default)
    {
        SessionDto? session = _store.GetSession(sessionId);
        if (session is null)
            return (false, "No active session.");
        if (session.Provider is not ("claude" or "codex"))
            return (false, "Moving a session to the PC is only supported for Claude and Codex sessions.");
        if (string.IsNullOrWhiteSpace(session.EngineSessionId))
            return (false, "This session has no saved conversation yet. Send a message first.");

        await StopTurnAsync(session.Id, ct);

        string? error = session.Provider == "codex"
            ? TerminalLauncher.LaunchCodex(session.Cwd, _config.CodexBin, session.EngineSessionId)
            : TerminalLauncher.Launch(session.Cwd, _config.ClaudeBin, session.EngineSessionId);
        if (error is not null)
            return (false, $"Could not open a terminal on the PC: {error}");

        string engineSessionId = session.EngineSessionId;
        if (!string.IsNullOrWhiteSpace(unbindChannelType) && !string.IsNullOrWhiteSpace(unbindChannelPeerId))
            _store.UnbindChannelSession(unbindChannelType, unbindChannelPeerId, session.Id);

        _store.DeleteSession(session.Id);
        return (true,
            $"Opened session #{session.ShortId} in a terminal on the PC.\n" +
            $"Project: {session.Cwd}\n" +
            $"Conversation: {engineSessionId}\n\n" +
            "To bring it back, use /attach " + engineSessionId);
    }

    /// <summary>Accepts a PC Claude or Codex session handoff and resumes it in the runtime.</summary>
    public async Task<HandoffResultDto> AcceptPcHandoffAsync(HandoffRequestDto request, CancellationToken ct = default)
    {
        string sessionId = request.SessionId.Trim();
        string providerName = string.Equals(request.Engine, "codex", StringComparison.OrdinalIgnoreCase) ? "codex" : "claude";

        if (!IsValidExternalSessionId(sessionId))
            return new HandoffResultDto(false, "Invalid session id.");
        if (!_config.IsPathAllowed(request.Cwd) || !Directory.Exists(request.Cwd))
            return new HandoffResultDto(false, "The project folder is outside ALLOWED_ROOTS or does not exist.");
        if (request.Pid <= 0 || !IsRunningProcess(request.Pid))
            return new HandoffResultDto(false, $"The PC {providerName} process is not running.");
        if (!_providers.TryGetValue(providerName, out IAgentProvider? provider))
            return new HandoffResultDto(false, $"Provider {providerName} is not available.");

        string preview = "";
        SavedSessionInfoDto? saved = await provider.FindSavedSessionAsync(sessionId, ct);
        if (providerName == "codex")
        {
            if (saved is null)
                return new HandoffResultDto(false, "No saved Codex thread with that id was found.");
            if (!_config.IsPathAllowed(saved.Cwd) || !Directory.Exists(saved.Cwd))
                return new HandoffResultDto(false, "The Codex thread folder is outside ALLOWED_ROOTS or does not exist.");
            preview = saved.Preview;
        }
        else if (saved is not null)
        {
            preview = saved.Preview;
        }

        string title = preview.Length > 60 ? preview[..60] : preview;
        if (title.Length == 0)
            title = Path.GetFileName(request.Cwd.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));

        WorkspaceDto workspace = _store.EnsureWorkspace(request.Cwd);
        SessionDto? session = _store.FindSessionByEngineId(providerName, sessionId);
        if (session is null)
        {
            session = _store.CreateSession(workspace.Id, providerName, request.Cwd, sessionId, title);
        }
        else
        {
            session = _store.UpdateSessionCwd(session.Id, request.Cwd, workspace.Id) ?? session;
        }

        if (_config.Telegram is not null)
            _store.BindChannelSession("telegram", _config.Telegram.AllowedChatId, session.Id, setActive: true);

        _eventBus.Publish(new SessionUpdatedEvent(session, DateTimeOffset.UtcNow));

        await StopTurnAsync(session.Id, ct);

        TerminalReset.CloseProcess(request.Pid);

        await StartTurnAsync(new StartTurnRequest(session.Id, _config.HandoffSeedMessage, Announced: true), ct);
        return new HandoffResultDto(true, "Continuing in PocketPilot.", session);
    }

    private async Task ExecuteTurnAsync(IAgentProvider provider, LiveTurn liveTurn, StartTurnRequest request)
    {
        TurnEventCollector sink = new TurnEventCollector(_eventBus, liveTurn);
        TurnStatus finalStatus = TurnStatus.Completed;
        string? failureReason = null;

        try
        {
            ProviderTurnContext context = new ProviderTurnContext
            {
                Session = liveTurn.Session,
                TurnId = liveTurn.TurnId,
                Prompt = request.Prompt,
                Attachment = request.Attachment,
                ModelOptions = request.ModelOptions,
                OnEngineSessionId = engineId =>
                {
                    if (string.IsNullOrWhiteSpace(engineId) ||
                        string.Equals(liveTurn.Session.EngineSessionId, engineId, StringComparison.Ordinal))
                        return;
                    SessionDto? updated = _store.UpdateSessionEngineId(liveTurn.Session.Id, engineId);
                    if (updated is not null)
                    {
                        liveTurn.Session = updated;
                        _eventBus.Publish(new SessionUpdatedEvent(updated, DateTimeOffset.UtcNow));
                    }
                },
                OnProviderTurnId = providerTurnId => liveTurn.ProviderTurnId = providerTurnId,
                IsStopRequested = () => liveTurn.StopRequested || liveTurn.Cts.IsCancellationRequested,
            };

            await provider.RunTurnAsync(context, sink, liveTurn.Cts.Token);

            if (liveTurn.StopRequested || liveTurn.Cts.IsCancellationRequested)
            {
                finalStatus = TurnStatus.Interrupted;
                failureReason = "Stopped by user.";
            }
        }
        catch (OperationCanceledException)
        {
            finalStatus = TurnStatus.Interrupted;
            failureReason = "Stopped by user.";
        }
        catch (Exception ex)
        {
            finalStatus = TurnStatus.Failed;
            failureReason = ex.Message;
            Log.Error($"Turn {liveTurn.TurnId} failed: {ex.Message}");
        }
        finally
        {
            string assistantText;
            lock (liveTurn.AssistantText) assistantText = liveTurn.AssistantText.ToString();

            _store.CompleteTurn(liveTurn.TurnId, finalStatus, assistantText, failureReason, liveTurn.Usage);
            SessionDto? idle = _store.UpdateSessionStatus(liveTurn.Session.Id, SessionStatus.Idle);

            lock (_turnsLock)
                _activeTurns.Remove(liveTurn.Session.Id);

            if (idle is not null)
                _eventBus.Publish(new SessionUpdatedEvent(idle, DateTimeOffset.UtcNow));

            if (finalStatus == TurnStatus.Completed)
                _eventBus.Publish(new TurnCompletedEvent(liveTurn.Session.Id, liveTurn.TurnId, assistantText, DateTimeOffset.UtcNow, liveTurn.Usage));
            else
                _eventBus.Publish(new TurnFailedEvent(liveTurn.Session.Id, liveTurn.TurnId, failureReason!,
                    Interrupted: finalStatus == TurnStatus.Interrupted, DateTimeOffset.UtcNow, Usage: liveTurn.Usage));

            CleanupAttachment(request.Attachment);
            liveTurn.Cts.Dispose();
            liveTurn.Completion.TrySetResult();

            // Auto-dequeue next queued follow-up turn if the turn completed normally
            if (finalStatus == TurnStatus.Completed && !liveTurn.StopRequested)
            {
                QueuedTurnDto? nextQueued = null;
                IReadOnlyList<QueuedTurnDto>? remaining = null;
                lock (_turnsLock)
                {
                    if (_queuedTurns.TryGetValue(liveTurn.Session.Id, out List<QueuedTurnDto>? list) && list.Count > 0)
                    {
                        nextQueued = list[0];
                        list.RemoveAt(0);
                        remaining = list.ToList();
                    }
                }

                if (nextQueued is not null && remaining is not null)
                {
                    _eventBus.Publish(new TurnQueueUpdatedEvent(liveTurn.Session.Id, remaining, DateTimeOffset.UtcNow));
                    try
                    {
                        await StartTurnAsync(new StartTurnRequest(liveTurn.Session.Id, nextQueued.Prompt,
                            ModelOptions: nextQueued.ModelOptions));
                    }
                    catch (Exception ex)
                    {
                        Log.Debug($"Auto-dequeue failed for {liveTurn.Session.Id}: {ex.Message}");
                    }
                }
            }
        }
    }

    private static void CleanupAttachment(AttachmentDto? attachment)
    {
        if (attachment is null) return;
        try
        {
            if (File.Exists(attachment.Path))
                File.Delete(attachment.Path);
        }
        catch (Exception ex)
        {
            Log.Debug($"delete attachment: {ex.Message}");
        }
    }

    private static bool IsValidExternalSessionId(string id)
        => id.Length is >= 8 and <= 100 &&
           id.All(c => char.IsLetterOrDigit(c) || c == '-' || c == '_');

    private static bool IsRunningProcess(int pid)
    {
        try
        {
            using Process process = Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch
        {
            return false;
        }
    }

    public async ValueTask DisposeAsync()
    {
        _watcher.Dispose();
        _approvals.CancelAll("Runtime stopped");

        foreach (CancellationTokenSource workflowCts in _workflowCancellations.Values)
            workflowCts.Cancel();
        foreach (string workflowSession in _workflowSessions.Values.Distinct(StringComparer.Ordinal))
            await StopTurnAsync(workflowSession);
        try { await Task.WhenAll(_workflowTasks.Values); }
        catch (Exception ex) { Log.Debug($"Workflow shutdown: {ex.Message}"); }

        List<string> activeSessionIds;
        lock (_turnsLock) activeSessionIds = _activeTurns.Keys.ToList();
        foreach (string sid in activeSessionIds)
            await StopTurnAsync(sid);

        foreach (IAgentProvider provider in _providers.Values)
            await provider.DisposeAsync();

        _eventBus.CompleteAll();
        _store.Dispose();
    }
}
