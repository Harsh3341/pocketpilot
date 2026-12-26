using PocketPilot.Contracts;
using PocketPilot.Core;
using PocketPilot.Runtime;
using PocketPilot.Runtime.Approvals;
using PocketPilot.Runtime.Events;
using PocketPilot.Runtime.Persistence;
using Xunit;

namespace PocketPilot.Runtime.Tests;
/// <summary>
/// Represents the ExtensionManagementTests type in PocketPilot.
/// It groups related behavior and data used by the application.
/// </summary>
public sealed class ExtensionManagementTests : IDisposable
{
    private sealed class PromptRecordingProvider(bool fail) : IAgentProvider
    {
        /// <summary>
        /// Gets, sets, or exposes the Name member value.
        /// Callers use this member to access the containing type state.
        /// </summary>
        public string Name => "test";
        /// <summary>
        /// Gets, sets, or exposes the get member value.
        /// Callers use this member to access the containing type state.
        /// </summary>
        public List<string> Prompts { get; } = [];
        /// <summary>
        /// Performs the RunTurnAsync operation.
        /// It exposes this behavior to callers of the containing type.
        /// </summary>
        public Task RunTurnAsync(ProviderTurnContext context, ITurnEventSink sink, CancellationToken ct)
        {
            Prompts.Add(context.Prompt);
            if (fail) throw new InvalidOperationException("Provider failed.");
            sink.Publish(new TextDeltaEvent(context.Session.Id, context.TurnId, $"Output for {Prompts.Count}", DateTimeOffset.UtcNow));
            return Task.CompletedTask;
        }
        /// <summary>
        /// Performs the InterruptAsync operation.
        /// It exposes this behavior to callers of the containing type.
        /// </summary>
        public Task InterruptAsync(SessionDto session, string? providerTurnId, CancellationToken ct = default) => Task.CompletedTask;
        /// <summary>
        /// Gets, sets, or exposes the ct member value.
        /// Callers use this member to access the containing type state.
        /// </summary>
        public Task<IReadOnlyList<SavedSessionInfoDto>> ListSavedSessionsAsync(int limit = 10, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<SavedSessionInfoDto>>([]);
        /// <summary>
        /// Performs the FindSavedSessionAsync operation.
        /// It exposes this behavior to callers of the containing type.
        /// </summary>
        public Task<SavedSessionInfoDto?> FindSavedSessionAsync(string engineSessionId, CancellationToken ct = default) => Task.FromResult<SavedSessionInfoDto?>(null);
        /// <summary>
        /// Performs the DisposeAsync operation.
        /// It exposes this behavior to callers of the containing type.
        /// </summary>
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private readonly string _root = Path.Combine(Path.GetTempPath(), "pp-extensions-" + Guid.NewGuid().ToString("N"));
    private readonly AppConfig _config;
    private readonly SqliteSessionStore _store;
    /// <summary>
    /// Provides the documented public member of this PocketPilot type.
    /// Callers use it as part of the application API.
    /// </summary>
    public ExtensionManagementTests()
    {
        Directory.CreateDirectory(_root);
        _config = new AppConfig { AllowedRoots = [_root], DataDir = Path.Combine(_root, "data") };
        _store = new SqliteSessionStore(_config.DataDir);
    }
    /// <summary>
    /// Performs the InstallPlugin_ValidatesAndStoresDisabledPackage operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    [Fact]
    public async Task InstallPlugin_ValidatesAndStoresDisabledPackage()
    {
        string source = Path.Combine(_root, "review-package");
        string skillDir = Path.Combine(source, "skills", "review");
        Directory.CreateDirectory(skillDir);
        await File.WriteAllTextAsync(Path.Combine(source, "pocketpilot.plugin.json"), """
        {"manifestVersion":1,"id":"sample.review","name":"Review Skills","version":"1.2.0","description":"Review help","providers":["codex"],"capabilities":[]}
        """);
        await File.WriteAllTextAsync(Path.Combine(skillDir, "SKILL.md"), "---\nname: review\ndescription: Inspect code changes\n---\nUse this checklist.");

        string userRoot = Path.Combine(_root, "user-profile");
        ExtensionManagementService service = new(_config, _store, userRoot);
        AgentPluginManifestDto installed = await service.InstallPluginAsync(new InstallAgentPluginRequest(source));

        Assert.False(installed.Enabled);
        Assert.Equal("sample.review", installed.Id);
        Assert.Contains("skills/review/SKILL.md", installed.Skills);
        Assert.Single(service.ListPlugins());
        AgentSkillDto reviewSkill = Assert.Single(service.ListSkills(), skill => skill.PluginId == installed.Id);
        Assert.Equal("Inspect code changes", reviewSkill.Description);

        service.SetPluginEnabled(installed.Id, true);
        string installedSkill = Path.Combine(userRoot, ".agents", "skills", "review", "SKILL.md");
        Assert.True(File.Exists(installedSkill));
        await File.WriteAllTextAsync(installedSkill, "User-edited skill");
        service.SetPluginEnabled(installed.Id, false);
        Assert.Equal("User-edited skill", await File.ReadAllTextAsync(installedSkill));
        Assert.False(File.Exists(Path.Combine(userRoot, ".agents", "skills", "review", ".pocketpilot-plugin")));
        await File.WriteAllTextAsync(Path.Combine(source, "pocketpilot.plugin.json"), """
        {"manifestVersion":1,"id":"sample.review","name":"Review Skills","version":"1.3.0","description":"Review help","providers":["codex"],"capabilities":[]}
        """);
        AgentPluginManifestDto updated = await service.InstallPluginAsync(new InstallAgentPluginRequest(source, UpdateExisting: true));
        Assert.Equal("1.3.0", updated.Version);
        Assert.False(updated.Enabled);
        Assert.Single(service.ListPlugins());
    }
    /// <summary>
    /// Performs the WorkflowDefinitions_AreValidatedVersionedAndPersisted operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    [Fact]
    public void WorkflowDefinitions_AreValidatedVersionedAndPersisted()
    {
        ExtensionManagementService service = new(_config, _store);
        SaveWorkflowRequest request = new(null, "Release check", "Check before release", null,
            [new WorkflowStepDto("inspect", "agent", "Inspect changes", "Review the current diff.")]);

        WorkflowDefinitionDto first = service.SaveWorkflow(request);
        WorkflowDefinitionDto updated = service.SaveWorkflow(request with { Id = first.Id, Description = "Updated" });
        WorkflowRunDto savedRun = new("run-1", first.Id, first.Name, "WaitingApproval", 1, ["Completed", "Pending"], null, DateTimeOffset.UtcNow, null, ["review output", ""]);
        service.SaveWorkflowRun(savedRun);
        ExtensionManagementService reopened = new(_config, _store);

        Assert.Equal(1, first.Version);
        Assert.Equal(2, updated.Version);
        Assert.Equal("Updated", Assert.Single(reopened.ListWorkflows()).Description);
        Assert.Equal("review output", Assert.Single(reopened.ListWorkflowRuns()).StepResults![0]);
        Assert.Throws<InvalidOperationException>(() => service.SaveWorkflow(request with { Steps = [] }));
    }
    /// <summary>
    /// Performs the SaveWorkspaceSkill_WritesClaudeAndCodexNativeLocations operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    [Fact]
    public void SaveWorkspaceSkill_WritesClaudeAndCodexNativeLocations()
    {
        string workspace = Path.Combine(_root, "workspace");
        Directory.CreateDirectory(workspace);
        ExtensionManagementService service = new(_config, _store);
        IReadOnlyList<AgentSkillDto> saved = service.SaveSkill(new SaveAgentSkillRequest(
            "Release Review", "Check release readiness", "Review tests and release notes.", "workspace", "both", workspace));

        Assert.Equal(2, saved.Count);
        Assert.Contains(saved, skill => skill.Providers.SequenceEqual(["claude"]) && skill.Path.Contains(Path.Combine(".claude", "skills", "release-review")));
        Assert.Contains(saved, skill => skill.Providers.SequenceEqual(["codex"]) && skill.Path.Contains(Path.Combine(".agents", "skills", "release-review")));
        Assert.All(saved, skill => Assert.Contains("name: release-review", skill.Content));
        Assert.Equal(2, service.ListSkills(workspace).Count(skill => skill.Name == "release-review"));
        Assert.Throws<InvalidOperationException>(() => service.SaveSkill(new SaveAgentSkillRequest(
            "Release Review", "Changed", "Replace existing", "workspace", "both", workspace)));
        Assert.All(saved, skill => Assert.Contains("Review tests and release notes.", File.ReadAllText(skill.Path)));
    }
    /// <summary>
    /// Performs the InstallClaudePlugin_ImportsItsSkillsWithoutExecutingPluginCode operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    [Fact]
    public async Task InstallClaudePlugin_ImportsItsSkillsWithoutExecutingPluginCode()
    {
        string source = Path.Combine(_root, "claude-plugin");
        Directory.CreateDirectory(Path.Combine(source, ".claude-plugin"));
        Directory.CreateDirectory(Path.Combine(source, "skills", "triage"));
        await File.WriteAllTextAsync(Path.Combine(source, ".claude-plugin", "plugin.json"), """
        {"name":"Triage Tools","description":"Triage repository issues"}
        """);
        await File.WriteAllTextAsync(Path.Combine(source, "skills", "triage", "SKILL.md"), "---\nname: triage\ndescription: Triage an issue\n---\nTriage it.");
        await File.WriteAllTextAsync(Path.Combine(source, "hooks.json"), "This is data only.");
        ExtensionManagementService service = new(_config, _store, Path.Combine(_root, "user-profile-claude"));

        AgentPluginManifestDto plugin = await service.InstallPluginAsync(new InstallAgentPluginRequest(source));

        Assert.Equal("triage-tools", plugin.Id);
        Assert.Equal(["claude"], plugin.Providers);
        Assert.False(plugin.Enabled);
        Assert.Single(plugin.Skills);
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WorkflowRunner_PersistsResultsAndStopsOnFailure(bool fail)
    {
        RuntimeEventBus bus = new();
        AppConfig runConfig = new() { AllowedRoots = [_root], DataDir = Path.Combine(_root, "runner-data") };
        SqliteSessionStore store = new(runConfig.DataDir);
        PromptRecordingProvider provider = new(fail);
        await using PocketPilotRuntime runtime = new(runConfig, store, bus, new ApprovalManager(store, bus, timeoutSec: 30), [provider]);
        WorkflowDefinitionDto workflow = runtime.SaveWorkflow(new SaveWorkflowRequest(null, "Two step run", "", _root,
        [
            new WorkflowStepDto("step-one", "agent", "Inspect", "Inspect the repository."),
            new WorkflowStepDto("step-two", "agent", "Summarize", "Summarize the result.", "test"),
        ]));

        WorkflowRunDto started = await runtime.StartWorkflowAsync(workflow.Id);
        DateTimeOffset deadline = DateTimeOffset.UtcNow.AddSeconds(10);
        WorkflowRunDto run;
        do
        {
            await Task.Delay(100);
            run = Assert.Single(runtime.ListWorkflowRuns(workflow.Id));
        } while (run.Status == "Running" && DateTimeOffset.UtcNow < deadline);

        if (fail)
        {
            Assert.Equal("Failed", run.Status);
            Assert.Equal("Failed", run.StepStatuses[0]);
            Assert.Equal("Provider failed.", run.Error);
            Assert.Single(provider.Prompts);
            return;
        }

        Assert.Equal("Completed", run.Status);
        Assert.Equal(2, provider.Prompts.Count);
        Assert.Contains("Output for 1", provider.Prompts[1]);
        Assert.Equal("Output for 2", run.StepResults![1]);
    }
    /// <summary>
    /// Performs the Dispose operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    public void Dispose()
    {
        _store.Dispose();
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }
}
