namespace PocketPilot.Contracts;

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

public sealed record VillageStateDto(
    string WorkspacePath,
    int TownHallLevel,
    int TotalMissions,
    IReadOnlyList<VillageDistrictDto> Districts);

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

public sealed record VillageRouteResultDto(
    VillageDistrictDto Primary,
    IReadOnlyList<VillageDistrictDto> Matched,
    string Reason);

public sealed record VillageDispatchRequest(
    string WorkspacePath,
    string Prompt,
    string? DistrictIdOrSlug = null,
    bool AutoRoute = true);

public sealed record VillageDispatchResultDto(
    VillageDistrictDto District,
    SessionDto Session,
    TurnDto Turn,
    string RoutingReason);
