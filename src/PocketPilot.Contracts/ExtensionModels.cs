namespace PocketPilot.Contracts;

public sealed record AgentPluginManifestDto(
    int ManifestVersion,
    string Id,
    string Name,
    string Version,
    string Description,
    string Source,
    IReadOnlyList<string> Providers,
    IReadOnlyList<string> Skills,
    IReadOnlyList<string> Capabilities,
    bool Enabled,
    DateTimeOffset InstalledAt);

public sealed record InstallAgentPluginRequest(string Source, string? WorkspacePath = null, bool UpdateExisting = false);
public sealed record AgentPluginCatalogEntryDto(string Id, string Name, string Version, string Description, string Source, IReadOnlyList<string> Providers);
public sealed record SaveAgentSkillRequest(string Name, string Description, string Content, string Scope, string Provider, string? WorkspacePath = null, bool Overwrite = false);

public sealed record AgentSkillDto(
    string Name,
    string Description,
    string Content,
    string Path,
    string Scope,
    IReadOnlyList<string> Providers,
    string? PluginId = null);

public sealed record WorkflowStepDto(
    string Id,
    string Kind,
    string Name,
    string? Prompt = null,
    string? Provider = null,
    bool RequiresApproval = false);

public sealed record WorkflowDefinitionDto(
    string Id,
    string Name,
    string Description,
    int Version,
    string? WorkspacePath,
    IReadOnlyList<WorkflowStepDto> Steps,
    bool Enabled,
    DateTimeOffset UpdatedAt);

public sealed record WorkflowRunDto(
    string Id,
    string WorkflowId,
    string WorkflowName,
    string Status,
    int CurrentStep,
    IReadOnlyList<string> StepStatuses,
    string? Error,
    DateTimeOffset StartedAt,
    DateTimeOffset? CompletedAt,
    IReadOnlyList<string>? StepResults = null);

public sealed record SaveWorkflowRequest(
    string? Id,
    string Name,
    string Description,
    string? WorkspacePath,
    IReadOnlyList<WorkflowStepDto> Steps,
    bool Enabled = true);
