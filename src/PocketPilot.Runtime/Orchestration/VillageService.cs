using System.Text;
using PocketPilot.Contracts;
using PocketPilot.Runtime.Persistence;

namespace PocketPilot.Runtime.Orchestration;

/// <summary>
/// Clash-style Agent Village: a central Town Hall and specialist Districts (Forge, Atelier, Vault,
/// Barracks, Watchtower, Workshop, plus custom buildings) that automatically handle or get referred
/// to when coding tasks match their domain.
/// </summary>
public sealed class VillageService(PocketPilotRuntime runtime, SqliteSessionStore store)
{
    /// <summary>
    /// Ensures default districts exist and builds the current workspace village state.
    /// Town Hall level is derived from total completed district missions.
    /// </summary>
    public VillageStateDto GetVillage(string workspacePath)
    {
        EnsureDefaultDistricts();
        List<VillageDistrictDto> enriched = EnrichDistrictStatuses(store.ListVillageDistricts());
        int totalMissions = enriched.Sum(d => d.MissionsCompleted);
        int townHallLevel = Math.Max(1, 1 + (totalMissions / 5));

        enriched = enriched
            .Select(d => d.IsTownHall ? d with { Level = Math.Max(d.Level, townHallLevel) } : d)
            .ToList();

        return new VillageStateDto(workspacePath, townHallLevel, totalMissions, enriched);
    }
    /// <summary>
    /// Creates or updates a district, then refreshes its runtime status.
    /// Default districts are initialized before custom changes are applied.
    /// </summary>
    public VillageDistrictDto UpsertDistrict(UpsertVillageDistrictRequest request)
    {
        EnsureDefaultDistricts();
        VillageDistrictDto saved = store.UpsertVillageDistrict(request);
        return EnrichDistrictStatuses([saved])[0];
    }
    /// <summary>
    /// Deletes a district by identifier after ensuring defaults exist.
    /// Returns false when the identifier is unknown.
    /// </summary>
    public bool DeleteDistrict(string districtId)
    {
        EnsureDefaultDistricts();
        return store.DeleteVillageDistrict(districtId);
    }
    /// <summary>
    /// Routes explicit district mentions before keyword and category matches.
    /// Uses the Town Hall as the fallback when no specialist district matches.
    /// </summary>
    public VillageRouteResultDto RouteTask(string workspacePath, string prompt)
    {
        VillageStateDto village = GetVillage(workspacePath);
        string text = (prompt ?? "").ToLowerInvariant();

        // Explicit @slug mention wins immediately
        foreach (VillageDistrictDto d in village.Districts)
        {
            if (text.Contains($"@{d.Slug}", StringComparison.OrdinalIgnoreCase) ||
                text.Contains($"@{d.Name}", StringComparison.OrdinalIgnoreCase))
            {
                return new VillageRouteResultDto(d, [d], $"Explicitly referred to {d.Name} (@{d.Slug}).");
            }
        }

        List<(VillageDistrictDto District, int Score, List<string> Hits)> scored = [];
        foreach (VillageDistrictDto d in village.Districts.Where(x => !x.IsTownHall))
        {
            int score = 0;
            List<string> hits = [];
            foreach (string kw in d.Keywords)
            {
                string trimmed = kw.Trim().ToLowerInvariant();
                if (trimmed.Length < 2) continue;
                if (text.Contains(trimmed, StringComparison.Ordinal))
                {
                    score += trimmed.Length >= 5 ? 3 : 2;
                    hits.Add(trimmed);
                }
            }

            if (!string.IsNullOrWhiteSpace(d.Category) &&
                text.Contains(d.Category.ToLowerInvariant(), StringComparison.Ordinal))
            {
                score += 4;
                hits.Add(d.Category.ToLowerInvariant());
            }

            if (score > 0)
                scored.Add((d, score, hits));
        }

        if (scored.Count > 0)
        {
            var ordered = scored.OrderByDescending(s => s.Score).ToList();
            var top = ordered[0];
            var matched = ordered.Select(s => s.District).ToList();
            string reason = $"Town Hall routed to {top.District.Name} ({top.District.Role}) — matched: {string.Join(", ", top.Hits.Distinct().Take(4))}.";
            return new VillageRouteResultDto(top.District, matched, reason);
        }

        VillageDistrictDto townHall = village.Districts.FirstOrDefault(d => d.IsTownHall) ?? village.Districts[0];
        return new VillageRouteResultDto(
            townHall,
            [townHall],
            "No specialized district keywords matched; handled by Town Hall (Architect & Coordinator).");
    }
    /// <summary>
    /// Creates and starts a session for the selected or automatically routed district.
    /// Records a mission against the district after dispatch succeeds.
    /// </summary>
    public async Task<VillageDispatchResultDto> DispatchAsync(
        VillageDispatchRequest request,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(request.Prompt))
            throw new InvalidOperationException("Mission prompt is required.");

        VillageStateDto village = GetVillage(request.WorkspacePath);
        VillageDistrictDto target;
        string reason;

        if (!string.IsNullOrWhiteSpace(request.DistrictIdOrSlug))
        {
            string key = request.DistrictIdOrSlug.Trim();
            target = village.Districts.FirstOrDefault(d =>
                string.Equals(d.Id, key, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(d.Slug, key, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(d.Name, key, StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidOperationException($"Village district '{key}' not found.");
            reason = $"Dispatched directly to {target.Name} ({target.Role}).";
        }
        else if (request.AutoRoute)
        {
            VillageRouteResultDto routed = RouteTask(request.WorkspacePath, request.Prompt);
            target = routed.Primary;
            reason = routed.Reason;
        }
        else
        {
            target = village.Districts.FirstOrDefault(d => d.IsTownHall) ?? village.Districts[0];
            reason = "Dispatched to Town Hall.";
        }

        string provider = ResolveAvailableProvider(target.Provider);
        SessionDto? session = null;

        if (!string.IsNullOrWhiteSpace(target.ActiveSessionId))
        {
            SessionDto? existing = await runtime.GetSessionAsync(target.ActiveSessionId, ct);
            if (existing is not null &&
                string.Equals(existing.Cwd, Path.GetFullPath(request.WorkspacePath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                    OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal) &&
                string.Equals(existing.Provider, provider, StringComparison.OrdinalIgnoreCase))
            {
                session = existing;
            }
        }

        session ??= await runtime.CreateSessionAsync(
            new CreateSessionRequest(
                provider,
                request.WorkspacePath,
                Title: $"Village · {target.Name} ({target.Role})"),
            ct);

        StringBuilder fullPrompt = new();
        fullPrompt.AppendLine($"[PocketPilot Agent Village | Building: {target.Name} (Lv.{target.Level}) | Role: {target.Role}]");
        if (!string.IsNullOrWhiteSpace(target.SystemPrompt))
        {
            fullPrompt.AppendLine($"Specialist Charter: {target.SystemPrompt.Trim()}");
        }
        fullPrompt.AppendLine($"Routing Note: {reason}");
        fullPrompt.AppendLine();
        fullPrompt.AppendLine(request.Prompt.Trim());

        TurnDto turn = await runtime.StartTurnAsync(new StartTurnRequest(session.Id, fullPrompt.ToString()), ct);
        VillageDistrictDto updated = store.RecordVillageDistrictMission(target.Id, session.Id) ?? target;
        updated = EnrichDistrictStatuses([updated])[0];

        return new VillageDispatchResultDto(updated, session, turn, reason);
    }

    private void EnsureDefaultDistricts()
    {
        if (store.ListVillageDistricts().Count > 0) return;

        string defaultProvider = ResolveAvailableProvider("antigravity");

        UpsertVillageDistrictRequest[] defaults =
        [
            new(
                Id: "district-townhall",
                Slug: "townhall",
                Name: "Town Hall",
                Role: "Architect & Coordinator",
                Category: "architecture",
                Provider: defaultProvider,
                SystemPrompt: "You are the Village Town Hall architect. Plan architecture, break down complex features, and coordinate work cleanly across the codebase.",
                Keywords: ["plan", "architect", "architecture", "design", "refactor", "overview", "roadmap", "structure"],
                GridX: 1,
                GridY: 1,
                IsTownHall: true),
            new(
                Id: "district-forge",
                Slug: "forge",
                Name: "The Forge",
                Role: "Backend & APIs",
                Category: "backend",
                Provider: defaultProvider,
                SystemPrompt: "You are The Forge backend specialist. Focus on clean server/runtime architecture, C#/.NET or API services, IPC contracts, performance, and reliability.",
                Keywords: ["api", "backend", "server", "runtime", "endpoint", "ipc", "c#", "dotnet", "service", "controller", "handler", "rpc"],
                GridX: 0,
                GridY: 0),
            new(
                Id: "district-atelier",
                Slug: "atelier",
                Name: "The Atelier",
                Role: "Frontend & UI",
                Category: "frontend",
                Provider: defaultProvider,
                SystemPrompt: "You are The Atelier frontend specialist. Craft responsive, polished React/TypeScript/CSS interfaces with great UX and accessibility.",
                Keywords: ["ui", "ux", "frontend", "react", "component", "css", "tailwind", "button", "modal", "layout", "theme", "page", "sidebar", "editor"],
                GridX: 2,
                GridY: 0),
            new(
                Id: "district-vault",
                Slug: "vault",
                Name: "The Vault",
                Role: "Database & Storage",
                Category: "database",
                Provider: defaultProvider,
                SystemPrompt: "You are The Vault persistence specialist. Focus on SQLite/SQL schemas, safe migrations, indexing, queries, and data integrity.",
                Keywords: ["sql", "sqlite", "database", "db", "schema", "migration", "table", "query", "store", "persist", "cache", "index"],
                GridX: 0,
                GridY: 1),
            new(
                Id: "district-barracks",
                Slug: "barracks",
                Name: "The Barracks",
                Role: "Testing & QA",
                Category: "testing",
                Provider: defaultProvider,
                SystemPrompt: "You are The Barracks QA & testing specialist. Write thorough unit/integration tests, reproduce bugs reliably, and verify edge cases.",
                Keywords: ["test", "tests", "xunit", "jest", "vitest", "bug", "fix", "regression", "qa", "assert", "mock", "coverage", "debug"],
                GridX: 2,
                GridY: 1),
            new(
                Id: "district-watchtower",
                Slug: "watchtower",
                Name: "Watchtower",
                Role: "Security & Review",
                Category: "security",
                Provider: defaultProvider,
                SystemPrompt: "You are the Watchtower security & code review specialist. Audit for vulnerabilities, secret leaks, permission bypasses, and subtle logic flaws.",
                Keywords: ["security", "auth", "token", "secret", "credential", "permission", "review", "audit", "vulnerability", "xss", "injection", "sandbox"],
                GridX: 0,
                GridY: 2),
            new(
                Id: "district-workshop",
                Slug: "workshop",
                Name: "The Workshop",
                Role: "DevOps & Build",
                Category: "devops",
                Provider: defaultProvider,
                SystemPrompt: "You are The Workshop DevOps & tooling specialist. Handle CI/CD, Git workflows, build scripts, packaging, installers, and developer tooling.",
                Keywords: ["build", "ci", "cd", "deploy", "docker", "git", "pr", "installer", "nsis", "script", "workflow", "pipeline", "release", "package"],
                GridX: 2,
                GridY: 2),
        ];

        foreach (UpsertVillageDistrictRequest req in defaults)
            store.UpsertVillageDistrict(req);
    }

    private List<VillageDistrictDto> EnrichDistrictStatuses(IReadOnlyList<VillageDistrictDto> raw)
    {
        List<VillageDistrictDto> result = new(raw.Count);
        foreach (VillageDistrictDto d in raw)
        {
            string status = !string.IsNullOrWhiteSpace(d.ActiveSessionId) && runtime.IsSessionBusy(d.ActiveSessionId)
                ? "Working"
                : "Idle";
            result.Add(d with { Status = status });
        }
        return result;
    }

    private string ResolveAvailableProvider(string preferred)
    {
        IReadOnlyList<string> registered = runtime.GetRegisteredProviders();
        if (registered.Count == 0)
            return string.IsNullOrWhiteSpace(preferred) ? "antigravity" : preferred;

        if (!string.IsNullOrWhiteSpace(preferred) &&
            registered.Contains(preferred, StringComparer.OrdinalIgnoreCase))
            return preferred.ToLowerInvariant();

        foreach (string candidate in new[] { "antigravity", "claude", "codex" })
        {
            if (registered.Contains(candidate, StringComparer.OrdinalIgnoreCase))
                return candidate;
        }
        return registered[0];
    }
}
