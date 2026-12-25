namespace PocketPilot.Contracts;
/// <summary>
/// Carries AgentPluginManifestDto data between PocketPilot components.
/// Its members form a serialized or in-process contract for callers.
/// </summary>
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
/// <summary>
/// Carries InstallAgentPluginRequest data between PocketPilot components.
/// Its members form a serialized or in-process contract for callers.
/// </summary>
public sealed record InstallAgentPluginRequest(string Source, string? WorkspacePath = null, bool UpdateExisting = false);
/// <summary>
/// Carries AgentPluginCatalogEntryDto data between PocketPilot components.
/// Its members form a serialized or in-process contract for callers.
/// </summary>
public sealed record AgentPluginCatalogEntryDto(string Id, string Name, string Version, string Description, string Source, IReadOnlyList<string> Providers);
/// <summary>
/// Carries SaveAgentSkillRequest data between PocketPilot components.
/// Its members form a serialized or in-process contract for callers.
/// </summary>
public sealed record SaveAgentSkillRequest(string Name, string Description, string Content, string Scope, string Provider, string? WorkspacePath = null, bool Overwrite = false);
/// <summary>
/// Carries AgentSkillDto data between PocketPilot components.
/// Its members form a serialized or in-process contract for callers.
/// </summary>
public sealed record AgentSkillDto(
    string Name,
    string Description,
    string Content,
    string Path,
    string Scope,
    IReadOnlyList<string> Providers,
    string? PluginId = null);
/// <summary>
/// Carries WorkflowStepDto data between PocketPilot components.
/// Its members form a serialized or in-process contract for callers.
/// </summary>
public sealed record WorkflowStepDto(
    string Id,
    string Kind,
    string Name,
    string? Prompt = null,
    string? Provider = null,
    bool RequiresApproval = false);
/// <summary>
/// Carries WorkflowDefinitionDto data between PocketPilot components.
/// Its members form a serialized or in-process contract for callers.
/// </summary>
public sealed record WorkflowDefinitionDto(
    string Id,
    string Name,
    string Description,
    int Version,
    string? WorkspacePath,
    IReadOnlyList<WorkflowStepDto> Steps,
    bool Enabled,
    DateTimeOffset UpdatedAt);
/// <summary>
/// Carries WorkflowRunDto data between PocketPilot components.
/// Its members form a serialized or in-process contract for callers.
/// </summary>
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
/// <summary>
/// Carries SaveWorkflowRequest data between PocketPilot components.
/// Its members form a serialized or in-process contract for callers.
/// </summary>
public sealed record SaveWorkflowRequest(
    string? Id,
    string Name,
    string Description,
    string? WorkspacePath,
    IReadOnlyList<WorkflowStepDto> Steps,
    bool Enabled = true);
