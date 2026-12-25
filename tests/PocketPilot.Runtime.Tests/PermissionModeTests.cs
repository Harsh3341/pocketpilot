using System.Text.Json;
using PocketPilot.Contracts;
using PocketPilot.Core;
using PocketPilot.Runtime.Approvals;
using PocketPilot.Runtime.Events;
using PocketPilot.Runtime.Persistence;
using Xunit;

namespace PocketPilot.Runtime.Tests;
/// <summary>
/// Represents the PermissionModeTests type in PocketPilot.
/// It groups related behavior and data used by the application.
/// </summary>
public sealed class PermissionModeTests : IDisposable
{
    private readonly string _tempDir;
    private readonly SqliteSessionStore _store;
    private readonly RuntimeEventBus _bus;
    private readonly ApprovalManager _approvals;
    private readonly WorkspaceDto _workspace;
    /// <summary>
    /// Provides the documented public member of this PocketPilot type.
    /// Callers use it as part of the application API.
    /// </summary>
    public PermissionModeTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"pp-perm-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        _store = new SqliteSessionStore(Path.Combine(_tempDir, ".data"));
        _bus = new RuntimeEventBus();
        _approvals = new ApprovalManager(_store, _bus, timeoutSec: 30);
        _workspace = _store.EnsureWorkspace(_tempDir);
    }
    /// <summary>
    /// Performs the Dispose operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    public void Dispose()
    {
        _store.Dispose();
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }
    /// <summary>
    /// Performs the FullAccess_AutoApprovesToolRequests operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    [Fact]
    public async Task FullAccess_AutoApprovesToolRequests()
    {
        SessionDto session = _store.CreateSession(
            _workspace.Id, "claude", _tempDir, title: "Full", permissionMode: PermissionMode.FullAccess);

        ApprovalDecision decision = await _approvals.RequestApprovalAsync(new ApprovalRequestContext(
            "claude", _tempDir, "Bash", JsonDocument.Parse("{\"command\":\"echo hi\"}").RootElement, session.Id));

        Assert.Equal(ApprovalDecision.Allow, decision);
        Assert.Empty(_approvals.ListPending());
    }
    /// <summary>
    /// Performs the AutoAcceptEdits_AllowsEdits_PromptsForShell operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    [Fact]
    public async Task AutoAcceptEdits_AllowsEdits_PromptsForShell()
    {
        SessionDto session = _store.CreateSession(
            _workspace.Id, "claude", _tempDir, title: "Edits", permissionMode: PermissionMode.AutoAcceptEdits);

        ApprovalDecision editDecision = await _approvals.RequestApprovalAsync(new ApprovalRequestContext(
            "claude", _tempDir, "Edit", JsonDocument.Parse("{}").RootElement, session.Id));
        Assert.Equal(ApprovalDecision.Allow, editDecision);

        Task<ApprovalDecision> bashTask = _approvals.RequestApprovalAsync(new ApprovalRequestContext(
            "claude", _tempDir, "Bash", JsonDocument.Parse("{\"command\":\"rm -rf tmp\"}").RootElement, session.Id));

        Assert.Single(_approvals.ListPending());
        string pendingId = _approvals.ListPending()[0].Id;
        DecisionResolutionResult res = _approvals.ResolveApproval(pendingId, ApprovalDecision.Deny, "test");
        Assert.Equal(DecisionResolutionStatus.Resolved, res.Status);
        Assert.Equal(ApprovalDecision.Deny, await bashTask);
    }
    /// <summary>
    /// Performs the AlwaysAllowInProject_PersistsRule_AndAutoApprovesFutureCallsUntilRevoked operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    [Fact]
    public async Task AlwaysAllowInProject_PersistsRule_AndAutoApprovesFutureCallsUntilRevoked()
    {
        SessionDto session = _store.CreateSession(
            _workspace.Id, "claude", _tempDir, title: "Supervised", permissionMode: PermissionMode.Supervised);

        Task<ApprovalDecision> first = _approvals.RequestApprovalAsync(new ApprovalRequestContext(
            "claude", _tempDir, "Bash", JsonDocument.Parse("{}").RootElement, session.Id));

        string firstId = _approvals.ListPending()[0].Id;
        _approvals.ResolveApproval(firstId, ApprovalDecision.Allow, "Desktop IDE", alwaysAllowInProject: true);
        Assert.Equal(ApprovalDecision.Allow, await first);

        IReadOnlyList<ApprovalRuleDto> rules = _approvals.ListApprovalRules(_tempDir);
        Assert.Single(rules);
        Assert.Equal("Bash", rules[0].ToolName);

        // Second call auto-approves via saved rule
        ApprovalDecision second = await _approvals.RequestApprovalAsync(new ApprovalRequestContext(
            "claude", _tempDir, "Bash", JsonDocument.Parse("{}").RootElement, session.Id));
        Assert.Equal(ApprovalDecision.Allow, second);

        // Revoke rule -> third call prompts again
        Assert.True(_approvals.DeleteApprovalRule(rules[0].Id));
        Task<ApprovalDecision> third = _approvals.RequestApprovalAsync(new ApprovalRequestContext(
            "claude", _tempDir, "Bash", JsonDocument.Parse("{}").RootElement, session.Id));
        Assert.Single(_approvals.ListPending());
        _approvals.ResolveApproval(_approvals.ListPending()[0].Id, ApprovalDecision.Deny, "test");
        Assert.Equal(ApprovalDecision.Deny, await third);
    }
    /// <summary>
    /// Performs the FullAccess_NeverBypassesUserQuestions operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    [Fact]
    public async Task FullAccess_NeverBypassesUserQuestions()
    {
        SessionDto session = _store.CreateSession(
            _workspace.Id, "claude", _tempDir, title: "FullQ", permissionMode: PermissionMode.FullAccess);

        List<QuestionItemDto> questions =
        [
            new("Pick environment?", "Env", false, [new("Staging", "Safe"), new("Prod", "Live")]),
        ];

        Task<IReadOnlyList<QuestionAnswerDto>?> qTask = _approvals.AskQuestionsAsync(
            new ApprovalRequestContext("claude", _tempDir, "AskUserQuestion", JsonDocument.Parse("{}").RootElement, session.Id),
            questions,
            hasSecretFields: false);

        Assert.Single(_approvals.ListPending());
        string qId = _approvals.ListPending()[0].Id;
        _approvals.ResolveQuestion(qId, [new("Pick environment?", "Staging")], "test");
        IReadOnlyList<QuestionAnswerDto>? answers = await qTask;
        Assert.NotNull(answers);
        Assert.Equal("Staging", answers![0].Answer);
    }
}
