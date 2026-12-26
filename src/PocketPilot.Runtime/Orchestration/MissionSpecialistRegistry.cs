using PocketPilot.Contracts;

namespace PocketPilot.Runtime.Orchestration;

/// <summary>Maps persisted Village charters to mission roles.</summary>
public static class MissionSpecialistRegistry
{
    public static string GetRole(VillageDistrictDto district)
    {
        string[] roles = ["Explorer", "Architect", "Implementer", "Tester", "Reviewer", "Integrator"];
        string? explicitRole = roles.FirstOrDefault(role => role.Equals(district.Role.Trim(), StringComparison.OrdinalIgnoreCase));
        return explicitRole ?? district.Category.ToLowerInvariant() switch
        {
            "architecture" => "Architect",
            "testing" => "Tester",
            "security" => "Reviewer",
            "devops" => "Integrator",
            _ => "Implementer"
        };
    }

    public static VillageDistrictDto? FindCharter(IEnumerable<VillageDistrictDto> districts, string role, string? context = null)
    {
        VillageDistrictDto[] matches = districts.Where(d => GetRole(d).Equals(role.Trim(), StringComparison.OrdinalIgnoreCase)).ToArray();
        if (matches.Length == 1) return matches[0];
        if (string.IsNullOrWhiteSpace(context)) return null;
        var ranked = matches.Select(d => new
        {
            District = d,
            Score = d.Keywords.Count(keyword => !string.IsNullOrWhiteSpace(keyword) &&
                System.Text.RegularExpressions.Regex.IsMatch(context, @"(?<!\w)" +
                    System.Text.RegularExpressions.Regex.Escape(keyword.Trim()) + @"(?!\w)",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant))
        }).OrderByDescending(item => item.Score).ToArray();
        return ranked.Length > 0 && ranked[0].Score > 0 && (ranked.Length == 1 || ranked[0].Score > ranked[1].Score)
            ? ranked[0].District : null;
    }
}
