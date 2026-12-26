namespace PocketPilot.Runtime.Orchestration;

/// <summary>Known constraints for a registered provider. Unknown values remain unknown.</summary>
public sealed record MissionProviderProfile(
    string Name,
    bool? Available = null,
    bool? Permitted = null,
    IReadOnlyList<string>? Roles = null,
    bool? QuotaExhausted = null);

/// <summary>Explains a proposed assignment without starting a provider.</summary>
public sealed record MissionProviderDecision(
    string? Provider,
    string Reason,
    IReadOnlyList<string> AvailableProviders);

/// <summary>Chooses a registered provider for a mission task using its explicit selection or role.</summary>
public sealed class MissionProviderRouter
{
    private readonly MissionProviderProfile[] _profiles;

    public MissionProviderRouter(IEnumerable<string> registeredProviders)
        : this(registeredProviders.Select(name => new MissionProviderProfile(name)).ToArray(), true)
    {
    }

    private MissionProviderRouter(MissionProviderProfile[] profiles, bool _)
    {
        ArgumentNullException.ThrowIfNull(profiles);
        _profiles = profiles
            .Where(profile => !string.IsNullOrWhiteSpace(profile.Name))
            .DistinctBy(profile => profile.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    public static MissionProviderRouter FromProfiles(IEnumerable<MissionProviderProfile> profiles)
    {
        ArgumentNullException.ThrowIfNull(profiles);
        return new MissionProviderRouter(profiles.ToArray(), true);
    }

    public string ChooseProvider(string role, string? requestedProvider = null)
    {
        MissionProviderDecision decision = ExplainSelection(role, requestedProvider);
        return decision.Provider ?? throw new InvalidOperationException(decision.Reason);
    }

    public MissionProviderDecision ExplainSelection(string role, string? requestedProvider = null)
    {
        ArgumentNullException.ThrowIfNull(role);
        string[] available = _profiles.Where(profile => GetBlockReason(profile, role) is null)
            .Select(profile => profile.Name).OrderBy(name => name, StringComparer.OrdinalIgnoreCase).ToArray();
        MissionProviderDecision Blocked(string reason) => new(null, reason, available);
        MissionProviderDecision Selected(string name, string reason) => new(name, reason, available);

        if (!string.IsNullOrWhiteSpace(requestedProvider))
        {
            MissionProviderProfile? requested = Find(requestedProvider.Trim());
            if (requested is null)
                return Blocked($"Requested mission provider '{requestedProvider.Trim()}' is not registered. Registered providers: {FormatProviders()}.");
            string? block = GetBlockReason(requested, role);
            return block is null
                ? Selected(requested.Name, "Explicitly selected provider.")
                : Blocked($"Requested provider '{requested.Name}' {block}. Choose another provider explicitly.");
        }

        if (_profiles.Length == 0)
            return Blocked("No mission providers are registered.");

        string? preferredProvider = GetPreferredProvider(role);
        MissionProviderProfile? preferred = preferredProvider is null ? null : Find(preferredProvider);
        if (preferred is not null)
        {
            string? block = GetBlockReason(preferred, role);
            return block is null
                ? Selected(preferred.Name, $"Role '{role}' prefers '{preferred.Name}'.")
                : Blocked($"Preferred provider '{preferred.Name}' {block}. Choose another provider explicitly.");
        }

        if (_profiles.Length == 1)
        {
            MissionProviderProfile only = _profiles[0];
            string? block = GetBlockReason(only, role);
            return block is null
                ? Selected(only.Name, "Only registered provider.")
                : Blocked($"Provider '{only.Name}' {block}.");
        }

        string reason = preferredProvider is null
            ? $"Role '{role}' has no automatic provider assignment."
            : $"Role '{role}' prefers '{preferredProvider}', which is not registered.";
        return Blocked($"{reason} Choose one of the registered providers explicitly: {FormatProviders()}.");
    }

    private MissionProviderProfile? Find(string name) =>
        _profiles.FirstOrDefault(profile => profile.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    private static string? GetBlockReason(MissionProviderProfile profile, string role)
    {
        if (profile.Permitted == false) return "is not permitted for this mission";
        if (profile.Available == false) return "is unavailable";
        if (profile.QuotaExhausted == true) return "has reported an exhausted quota";
        if (profile.Roles is not null && !profile.Roles.Contains(role, StringComparer.OrdinalIgnoreCase))
            return $"does not support role '{role}'";
        return null;
    }

    private string FormatProviders() => _profiles.Length == 0
        ? "none"
        : string.Join(", ", _profiles.Select(profile => profile.Name).OrderBy(provider => provider, StringComparer.OrdinalIgnoreCase)
            .ThenBy(provider => provider, StringComparer.Ordinal));

    private static string? GetPreferredProvider(string role)
    {
        if (role.Contains("architect", StringComparison.OrdinalIgnoreCase) ||
            role.Contains("reviewer", StringComparison.OrdinalIgnoreCase))
            return "claude";

        if (role.Contains("implementer", StringComparison.OrdinalIgnoreCase) ||
            role.Contains("tester", StringComparison.OrdinalIgnoreCase))
            return "codex";

        return null;
    }
}
