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
    /// Gets, sets, or exposes the AllowedRoots member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public IReadOnlyList<string> AllowedRoots => config.AllowedRoots;
    /// <summary>
    /// Performs the ResolveProjectPath operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    public string ResolveProjectPath(string input) => config.ResolveProjectPath(input);
    /// <summary>
    /// Performs the IsPathAllowed operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    public bool IsPathAllowed(string path) => config.IsPathAllowed(path);
    /// <summary>
    /// Performs the DiscoverProjectDirectories operation.
    /// It exposes this behavior to callers of the containing type.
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
    /// Performs the EnsureWorkspaceAsync operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    public Task<WorkspaceDto> EnsureWorkspaceAsync(string path, CancellationToken ct = default)
    {
        if (!config.HasExplicitAllowedRoots)
            config.AddAllowedRoot(path);

        string resolved = config.ResolveProjectPath(path);
        return Task.FromResult(store.EnsureWorkspace(resolved));
    }
    /// <summary>
    /// Gets, sets, or exposes the ct member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public Task<IReadOnlyList<WorkspaceDto>> ListWorkspacesAsync(CancellationToken ct = default)
        => Task.FromResult(store.ListWorkspaces());
}
