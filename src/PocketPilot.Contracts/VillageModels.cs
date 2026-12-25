namespace PocketPilot.Contracts;
/// <summary>
/// Carries VillageDistrictDto data between PocketPilot components.
/// Its members form a serialized or in-process contract for callers.
/// </summary>
public sealed record VillageDistrictDto(
    string Id,
    string Slug,
    string Name,
    string Role,
    string Category,
    string Provider,
    string SystemPrompt,
    IReadOnlyList<string> Keywords,
    int GridX,
    int GridY,
    int Level,
    int MissionsCompleted,
    bool IsTownHall,
    string? ActiveSessionId,
    string Status);
/// <summary>
/// Carries VillageStateDto data between PocketPilot components.
/// Its members form a serialized or in-process contract for callers.
/// </summary>
public sealed record VillageStateDto(
    string WorkspacePath,
    int TownHallLevel,
    int TotalMissions,
    IReadOnlyList<VillageDistrictDto> Districts);
/// <summary>
/// Carries UpsertVillageDistrictRequest data between PocketPilot components.
/// Its members form a serialized or in-process contract for callers.
/// </summary>
public sealed record UpsertVillageDistrictRequest(
    string? Id,
    string Slug,
    string Name,
    string Role,
    string Category,
    string Provider,
    string SystemPrompt,
    IReadOnlyList<string> Keywords,
    int GridX,
    int GridY,
    bool IsTownHall = false);
/// <summary>
/// Carries VillageRouteResultDto data between PocketPilot components.
/// Its members form a serialized or in-process contract for callers.
/// </summary>
public sealed record VillageRouteResultDto(
    VillageDistrictDto Primary,
    IReadOnlyList<VillageDistrictDto> Matched,
    string Reason);
/// <summary>
/// Carries VillageDispatchRequest data between PocketPilot components.
/// Its members form a serialized or in-process contract for callers.
/// </summary>
public sealed record VillageDispatchRequest(
    string WorkspacePath,
    string Prompt,
    string? DistrictIdOrSlug = null,
    bool AutoRoute = true);
/// <summary>
/// Carries VillageDispatchResultDto data between PocketPilot components.
/// Its members form a serialized or in-process contract for callers.
/// </summary>
public sealed record VillageDispatchResultDto(
    VillageDistrictDto District,
    SessionDto Session,
    TurnDto Turn,
    string RoutingReason);
