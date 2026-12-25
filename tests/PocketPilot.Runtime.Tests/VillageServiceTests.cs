using PocketPilot.Contracts;
using PocketPilot.Core;
using PocketPilot.Runtime.Approvals;
using PocketPilot.Runtime.Events;
using PocketPilot.Runtime.Persistence;
using Xunit;

namespace PocketPilot.Runtime.Tests;
/// <summary>
/// Represents the VillageServiceTests type in PocketPilot.
/// It groups related behavior and data used by the application.
/// </summary>
public sealed class VillageServiceTests : IDisposable
{
    private readonly string _tempDir;
    private readonly PocketPilotRuntime _runtime;
    /// <summary>
    /// Provides the documented public member of this PocketPilot type.
    /// Callers use it as part of the application API.
    /// </summary>
    public VillageServiceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "pp-village-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(_tempDir);

        AppConfig config = new()
        {
            AllowedRoots = [_tempDir],
            DataDir = Path.Combine(_tempDir, ".data"),
        };
        SqliteSessionStore store = new(Path.Combine(config.DataDir, "state.db"));
        RuntimeEventBus bus = new();
        ApprovalManager approvals = new(store, bus, 30);
        _runtime = new PocketPilotRuntime(config, store, bus, approvals, []);
    }
    /// <summary>
    /// Performs the GetVillage_SeedsTownHallAndSixSpecialistDistricts operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    [Fact]
    public async Task GetVillage_SeedsTownHallAndSixSpecialistDistricts()
    {
        VillageStateDto state = await _runtime.GetVillageAsync(_tempDir);
        Assert.Equal(1, state.TownHallLevel);
        Assert.Equal(7, state.Districts.Count);
        Assert.Contains(state.Districts, d => d.IsTownHall && d.Slug == "townhall");
        Assert.Contains(state.Districts, d => d.Slug == "forge");
        Assert.Contains(state.Districts, d => d.Slug == "atelier");
        Assert.Contains(state.Districts, d => d.Slug == "vault");
        Assert.Contains(state.Districts, d => d.Slug == "barracks");
        Assert.Contains(state.Districts, d => d.Slug == "watchtower");
        Assert.Contains(state.Districts, d => d.Slug == "workshop");
    }
    /// <summary>
    /// Performs the RouteVillageTask_SelectsMatchingSpecialistDistrict operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    [Fact]
    public async Task RouteVillageTask_SelectsMatchingSpecialistDistrict()
    {
        VillageRouteResultDto dbRoute = await _runtime.RouteVillageTaskAsync(_tempDir, "Create a SQLite migration for the new table");
        Assert.Equal("vault", dbRoute.Primary.Slug);

        VillageRouteResultDto uiRoute = await _runtime.RouteVillageTaskAsync(_tempDir, "Redesign the React sidebar button component with Tailwind");
        Assert.Equal("atelier", uiRoute.Primary.Slug);

        VillageRouteResultDto testRoute = await _runtime.RouteVillageTaskAsync(_tempDir, "Write xUnit tests to cover the regression bug");
        Assert.Equal("barracks", testRoute.Primary.Slug);

        VillageRouteResultDto explicitMention = await _runtime.RouteVillageTaskAsync(_tempDir, "Ask @watchtower to review this diff");
        Assert.Equal("watchtower", explicitMention.Primary.Slug);

        VillageRouteResultDto fallback = await _runtime.RouteVillageTaskAsync(_tempDir, "Hello there");
        Assert.True(fallback.Primary.IsTownHall);
    }
    /// <summary>
    /// Performs the UpsertAndDeleteDistrict_PersistsCustomBuildingAndProtectsTownHall operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    [Fact]
    public async Task UpsertAndDeleteDistrict_PersistsCustomBuildingAndProtectsTownHall()
    {
        VillageDistrictDto custom = await _runtime.UpsertVillageDistrictAsync(new UpsertVillageDistrictRequest(
            Id: null,
            Slug: "alchemy",
            Name: "Alchemy Lab",
            Role: "ML & Embeddings",
            Category: "custom",
            Provider: "antigravity",
            SystemPrompt: "Handle ML tasks.",
            Keywords: ["embedding", "vector", "llm"],
            GridX: 1,
            GridY: 2));

        VillageRouteResultDto routed = await _runtime.RouteVillageTaskAsync(_tempDir, "Optimize vector embedding search");
        Assert.Equal("alchemy", routed.Primary.Slug);

        Assert.True(await _runtime.DeleteVillageDistrictAsync(custom.Id));
        Assert.False(await _runtime.DeleteVillageDistrictAsync("district-townhall"));
    }
    /// <summary>
    /// Performs the Dispose operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    public void Dispose()
    {
        _runtime.DisposeAsync().AsTask().GetAwaiter().GetResult();
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }
}
