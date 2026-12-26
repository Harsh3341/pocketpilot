using PocketPilot.Contracts;
using PocketPilot.Core;
using PocketPilot.Runtime.Persistence;

namespace PocketPilot.Runtime;

/// <summary>
/// Manages project root validation and SQLite workspace records.
/// </summary>
public sealed class WorkspaceService(AppConfig config, SqliteSessionStore store) : IWorkspaceService
{
    /// <summary>
    /// Returns the configured roots that bound workspace access.
    /// </summary>
    public IReadOnlyList<string> AllowedRoots => config.AllowedRoots;
    /// <summary>
    /// Resolves a project path according to the configured workspace policy.
    /// </summary>
    public string ResolveProjectPath(string input) => config.ResolveProjectPath(input);
    /// <summary>
    /// Reports whether a path is inside one of the configured allowed roots.
    /// </summary>
    public bool IsPathAllowed(string path) => config.IsPathAllowed(path);
    /// <summary>
    /// Finds immediate project directories beneath allowed roots.
    /// Falls back to existing roots when none of them contain child directories.
    /// </summary>
    public IReadOnlyList<string> DiscoverProjectDirectories(int max = 20)
    {
        List<string> list = new();
        foreach (string root in config.AllowedRoots)
        {
            if (!Directory.Exists(root)) continue;
            try
            {
                foreach (string dir in Directory.EnumerateDirectories(root)
                    .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase))
                {
                    list.Add(Path.GetFullPath(dir));
                    if (list.Count >= max) return list;
                }
            }
            catch (Exception ex)
            {
                Log.Debug($"Could not list {root}: {ex.Message}");
            }
        }
        if (list.Count == 0)
            list.AddRange(config.AllowedRoots.Where(Directory.Exists));
        return list;
    }
    /// <summary>
    /// Registers a workspace after resolving it under the allowed-root policy.
    /// When roots were not explicitly configured, the first path establishes an allowed root.
    /// </summary>
    public Task<WorkspaceDto> EnsureWorkspaceAsync(string path, CancellationToken ct = default)
    {
        if (!config.HasExplicitAllowedRoots)
            config.AddAllowedRoot(path);

        string resolved = config.ResolveProjectPath(path);
        return Task.FromResult(store.EnsureWorkspace(resolved));
    }
    /// <summary>
    /// Returns persisted workspace records in store-defined order.
    /// </summary>
    public Task<IReadOnlyList<WorkspaceDto>> ListWorkspacesAsync(CancellationToken ct = default)
        => Task.FromResult(store.ListWorkspaces());
}
