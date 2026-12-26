namespace PocketPilot.Runtime.Orchestration;

/// <summary>Chooses a registered provider for a mission task using its explicit selection or role.</summary>
public sealed class MissionProviderRouter
{
    private readonly string[] _registeredProviders;

    public MissionProviderRouter(IEnumerable<string> registeredProviders)
    {
        ArgumentNullException.ThrowIfNull(registeredProviders);
        _registeredProviders = registeredProviders
            .Where(provider => !string.IsNullOrWhiteSpace(provider))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    public string ChooseProvider(string role, string? requestedProvider = null)
    {
        if (!string.IsNullOrWhiteSpace(requestedProvider))
        {
            string? requested = _registeredProviders.FirstOrDefault(provider =>
                provider.Equals(requestedProvider.Trim(), StringComparison.OrdinalIgnoreCase));
            return requested ?? throw new InvalidOperationException(
                $"Requested mission provider '{requestedProvider.Trim()}' is not registered. Registered providers: {FormatProviders()}.");
        }

        if (_registeredProviders.Length == 0)
            throw new InvalidOperationException("No mission providers are registered.");

        string? preferredProvider = GetPreferredProvider(role);
        string? preferred = preferredProvider is null
            ? null
            : _registeredProviders.FirstOrDefault(provider => provider.Equals(preferredProvider, StringComparison.OrdinalIgnoreCase));
        if (preferred is not null) return preferred;

        if (_registeredProviders.Length == 1) return _registeredProviders[0];

        string reason = preferredProvider is null
            ? $"Role '{role}' has no automatic provider assignment."
            : $"Role '{role}' prefers '{preferredProvider}', which is not registered.";
        throw new InvalidOperationException($"{reason} Choose one of the registered providers explicitly: {FormatProviders()}.");
    }

    private string FormatProviders() => _registeredProviders.Length == 0
        ? "none"
        : string.Join(", ", _registeredProviders.OrderBy(provider => provider, StringComparer.OrdinalIgnoreCase)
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
