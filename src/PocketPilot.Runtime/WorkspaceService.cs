using PocketPilot.Contracts;
using PocketPilot.Core;
using PocketPilot.Runtime.Persistence;

namespace PocketPilot.Runtime;

/// <summary>Manages project root validation and SQLite workspace records.</summary>
public sealed class WorkspaceService(AppConfig config, SqliteSessionStore store) : IWorkspaceService
{
    public IReadOnlyList<string> AllowedRoots => config.AllowedRoots;

    public string ResolveProjectPath(string input) => config.ResolveProjectPath(input);

    public bool IsPathAllowed(string path) => config.IsPathAllowed(path);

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

    public Task<WorkspaceDto> EnsureWorkspaceAsync(string path, CancellationToken ct = default)
    {
        if (!config.HasExplicitAllowedRoots)
            config.AddAllowedRoot(path);

        string resolved = config.ResolveProjectPath(path);
        return Task.FromResult(store.EnsureWorkspace(resolved));
    }

    public Task<IReadOnlyList<WorkspaceDto>> ListWorkspacesAsync(CancellationToken ct = default)
        => Task.FromResult(store.ListWorkspaces());
}
