using PocketPilot.Contracts;
using PocketPilot.Runtime.Orchestration;
using Xunit;

namespace PocketPilot.Runtime.Tests;

public sealed class MissionSpecialistRegistryTests
{
    [Fact]
    public void MapsLegacyCategoriesAndHonorsEditedRoles()
    {
        VillageDistrictDto district = new("d", "forge", "Forge", "Backend & APIs", "backend", "mock", "Charter", [], 0, 0, 1, 0, false, null, "Idle");
        Assert.Equal("Implementer", MissionSpecialistRegistry.GetRole(district));
        Assert.Equal("Tester", MissionSpecialistRegistry.GetRole(district with { Category = "testing" }));
        VillageDistrictDto edited = district with { Role = "Explorer" };
        Assert.Equal("Explorer", MissionSpecialistRegistry.GetRole(edited));
        Assert.Equal(edited, MissionSpecialistRegistry.FindCharter([edited], "explorer"));
        Assert.Null(MissionSpecialistRegistry.FindCharter([edited, edited with { Id = "other" }], "Explorer"));
    }
}
