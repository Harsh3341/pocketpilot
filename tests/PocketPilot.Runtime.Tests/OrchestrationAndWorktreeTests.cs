using System.Collections.Concurrent;
using System.Diagnostics;
using PocketPilot.Contracts;
using PocketPilot.Core;
using PocketPilot.Runtime;
using PocketPilot.Runtime.Approvals;
using PocketPilot.Runtime.Events;
using PocketPilot.Runtime.Ipc;
using PocketPilot.Runtime.Persistence;
using Xunit;

namespace PocketPilot.Runtime.Tests;
/// <summary>
/// Represents the OrchestrationAndWorktreeTests type in PocketPilot.
/// It groups related behavior and data used by the application.
/// </summary>
public sealed class OrchestrationAndWorktreeTests
{
    private sealed class RecordingProvider(string name) : IAgentProvider
    {
        /// <summary>
        /// Gets, sets, or exposes the name member value.
        /// Callers use this member to access the containing type state.
        /// </summary>
        public string Name => name;
        /// <summary>
        /// Gets, sets, or exposes the get member value.
        /// Callers use this member to access the containing type state.
        /// </summary>
        public ConcurrentBag<(string SessionId, string Cwd, string Prompt)> ReceivedPrompts { get; } = new();
        /// <summary>
        /// Performs the RunTurnAsync operation.
        /// It exposes this behavior to callers of the containing type.
        /// </summary>
        public Task RunTurnAsync(ProviderTurnContext context, ITurnEventSink sink, CancellationToken ct)
        {
            ReceivedPrompts.Add((context.Session.Id, context.Session.Cwd, context.Prompt));
            sink.Publish(new TextDeltaEvent(context.Session.Id, context.TurnId, $"[{name}] completed review/task.", DateTimeOffset.UtcNow));
            return Task.CompletedTask;
        }
        /// <summary>
        /// Performs the InterruptAsync operation.
        /// It exposes this behavior to callers of the containing type.
        /// </summary>
        public Task InterruptAsync(SessionDto session, string? providerTurnId, CancellationToken ct = default)
            => Task.CompletedTask;
        /// <summary>
        /// Gets, sets, or exposes the ct member value.
        /// Callers use this member to access the containing type state.
        /// </summary>
        public Task<IReadOnlyList<SavedSessionInfoDto>> ListSavedSessionsAsync(int limit = 10, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<SavedSessionInfoDto>>([]);
        /// <summary>
        /// Performs the FindSavedSessionAsync operation.
        /// It exposes this behavior to callers of the containing type.
        /// </summary>
        public Task<SavedSessionInfoDto?> FindSavedSessionAsync(string engineSessionId, CancellationToken ct = default)
            => Task.FromResult<SavedSessionInfoDto?>(null);
        /// <summary>
        /// Performs the DisposeAsync operation.
        /// It exposes this behavior to callers of the containing type.
        /// </summary>
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
    /// <summary>
    /// Performs the Config_ParsesAcpProviders operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    [Fact]
    public void Config_ParsesAcpProviders()
    {
        string? savedNoDotEnv = Environment.GetEnvironmentVariable("AGENT_REMOTE_NO_DOTENV");
        string? savedAcp = Environment.GetEnvironmentVariable("POCKETPILOT_ACP_PROVIDERS");
        try
        {
            Environment.SetEnvironmentVariable("AGENT_REMOTE_NO_DOTENV", "1");
            Environment.SetEnvironmentVariable("POCKETPILOT_ACP_PROVIDERS", "opencode=opencode acp --stdio;goose=goose acp");

            AppConfig cfg = AppConfig.Load([], loadDotEnv: false);
            Assert.Equal(2, cfg.AcpProviders.Count);
            Assert.Equal("opencode", cfg.AcpProviders[0].Name);
            Assert.Equal("opencode", cfg.AcpProviders[0].Command);
            Assert.Equal(["acp", "--stdio"], cfg.AcpProviders[0].Args);
            Assert.Equal("goose", cfg.AcpProviders[1].Name);
            Assert.Equal(["acp"], cfg.AcpProviders[1].Args);
        }
        finally
        {
            Environment.SetEnvironmentVariable("AGENT_REMOTE_NO_DOTENV", savedNoDotEnv);
            Environment.SetEnvironmentVariable("POCKETPILOT_ACP_PROVIDERS", savedAcp);
        }
    }
    /// <summary>
    /// Performs the Worktrees_CrossAgentReview_And_AgentTeam_WorkOverIpc operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    [Fact]
    public async Task Worktrees_CrossAgentReview_And_AgentTeam_WorkOverIpc()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"pp-orch-{Guid.NewGuid():N}");
        string repoDir = Path.Combine(tempDir, "repo");
        string dataDir = Path.Combine(tempDir, "data");
        Directory.CreateDirectory(repoDir);
        Directory.CreateDirectory(dataDir);

        string endpoint = OperatingSystem.IsWindows()
            ? $"pp-orch-test-{Guid.NewGuid():N}"
            : Path.Combine(dataDir, "runtime.sock");

        try
        {
            // Initialize a real temporary git repo with one commit
            await RunGitAsync(repoDir, "init");
            await RunGitAsync(repoDir, "config", "user.email", "test@pocketpilot.local");
            await RunGitAsync(repoDir, "config", "user.name", "PocketPilot Test");
            await File.WriteAllTextAsync(Path.Combine(repoDir, "app.txt"), "v1\n");
            await RunGitAsync(repoDir, "add", "app.txt");
            await RunGitAsync(repoDir, "commit", "-m", "init");

            // Make an uncommitted change so Cross-Agent Review sees a real diff
            await File.WriteAllTextAsync(Path.Combine(repoDir, "app.txt"), "v2-updated\n");

            AppConfig config = new()
            {
                AllowedRoots = [tempDir],
                DataDir = dataDir,
                IpcEndpoint = endpoint,
            };

            RecordingProvider claude = new("claude");
            RecordingProvider codex = new("codex");

            using SqliteSessionStore store = new(dataDir);
            RuntimeEventBus bus = new();
            ApprovalManager approvals = new(store, bus, 60);
            await using PocketPilotRuntime runtime = new(config, store, bus, approvals, [claude, codex]);
            await using RuntimeIpcServer server = new(runtime, endpoint);
            await server.StartAsync(CancellationToken.None);

            await using RuntimeIpcClient client = new(endpoint);

            // 1. Worktree create / list / remove over IPC
            GitWorktreeDto createdWt = await client.CreateWorktreeAsync(new CreateWorktreeRequest(repoDir, "F-wt-test"));
            Assert.True(Directory.Exists(createdWt.Path));
            Assert.Equal("F-wt-test", createdWt.Branch);

            IReadOnlyList<GitWorktreeDto> worktrees = await client.ListWorktreesAsync(repoDir);
            Assert.Contains(worktrees, w => w.Branch == "F-wt-test");

            await client.RemoveWorktreeAsync(repoDir, createdWt.Path, force: true);
            IReadOnlyList<GitWorktreeDto> afterRemove = await client.ListWorktreesAsync(repoDir);
            Assert.DoesNotContain(afterRemove, w => w.Branch == "F-wt-test");

            // 2. Cross-Agent Review (claude session -> codex reviewer)
            SessionDto claudeSession = await client.CreateSessionAsync(new CreateSessionRequest("claude", repoDir, Title: "Auth Fix"));
            CrossAgentReviewResultDto review = await client.StartCrossAgentReviewAsync(
                new CrossAgentReviewRequest(claudeSession.Id, "codex", "Check for regressions"));

            Assert.Equal("codex", review.ReviewerSession.Provider);
            Assert.NotEqual(claudeSession.Id, review.ReviewerSession.Id);

            // Wait briefly for the background mock turn to complete
            await Task.Delay(150);
            Assert.Contains(codex.ReceivedPrompts, p => p.Prompt.Contains("v2-updated", StringComparison.Ordinal));

            // 3. Parallel Agent Team with isolated worktrees
            AgentTeamRunDto teamRun = await client.StartAgentTeamAsync(new StartAgentTeamRequest(
                repoDir,
                "Checkout Squad",
                [
                    new TeamMemberSpecDto("Implementer", "claude", "Build checkout", UseWorktree: true),
                    new TeamMemberSpecDto("Tester", "codex", "Test checkout", UseWorktree: true),
                ]));

            Assert.Equal(2, teamRun.Members.Count);
            Assert.All(teamRun.Members, m => Assert.False(string.IsNullOrWhiteSpace(m.WorktreeBranch)));
            Assert.NotEqual(teamRun.Members[0].Session.Cwd, teamRun.Members[1].Session.Cwd);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    private static async Task RunGitAsync(string cwd, params string[] args)
    {
        ProcessStartInfo psi = new()
        {
            FileName = "git",
            WorkingDirectory = cwd,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (string a in args) psi.ArgumentList.Add(a);
        using Process p = Process.Start(psi)!;
        await p.WaitForExitAsync();
        Assert.Equal(0, p.ExitCode);
    }
}
