using System.Collections.Concurrent;
using PocketPilot.Contracts;
using PocketPilot.Core;
using PocketPilot.Runtime.Events;

namespace PocketPilot.Runtime;

/// <summary>
/// Watches active workspace directories with debounced FileSystemWatchers and publishes
/// <see cref="GitStatusChangedEvent"/> whenever working-tree files or Git refs change.
/// </summary>
public sealed class WorkspaceWatcher(
    WorkspaceFileGitService fileGit,
    RuntimeEventBus eventBus,
    int debounceMs = 400) : IDisposable
{
    private static readonly string[] IgnoredSegments =
    [
        "node_modules", "bin", "obj", "dist", "out", ".vs", ".idea",
        "__pycache__", ".pocketpilot-worktrees", ".data",
    ];

    private sealed class WatchedRoot : IDisposable
    {
        /// <summary>
        /// Gets, sets, or exposes the init member value.
        /// Callers use this member to access the containing type state.
        /// </summary>
        public required string Cwd { get; init; }
        /// <summary>
        /// Gets, sets, or exposes the init member value.
        /// Callers use this member to access the containing type state.
        /// </summary>
        public required FileSystemWatcher Watcher { get; init; }
        /// <summary>
        /// Gets, sets, or exposes the TimerLock member value.
        /// Callers use this member to access the containing type state.
        /// </summary>
        public readonly object TimerLock = new();
        /// <summary>
        /// Gets, sets, or exposes the PendingDebounce member value.
        /// Callers use this member to access the containing type state.
        /// </summary>
        public CancellationTokenSource? PendingDebounce;
        /// <summary>
        /// Performs the Dispose operation.
        /// It exposes this behavior to callers of the containing type.
        /// </summary>
        public void Dispose()
        {
            try { Watcher.EnableRaisingEvents = false; } catch { }
            try { Watcher.Dispose(); } catch { }
            lock (TimerLock)
            {
                try { PendingDebounce?.Cancel(); } catch { }
                try { PendingDebounce?.Dispose(); } catch { }
                PendingDebounce = null;
            }
        }
    }

    private readonly ConcurrentDictionary<string, WatchedRoot> _watchers = new(
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    private volatile bool _disposed;
    /// <summary>
    /// Performs the Watch operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    public void Watch(string cwd)
    {
        if (_disposed || string.IsNullOrWhiteSpace(cwd)) return;

        string normalized;
        try { normalized = Path.GetFullPath(cwd).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar); }
        catch { return; }

        if (!Directory.Exists(normalized)) return;
        if (_watchers.ContainsKey(normalized)) return;

        try
        {
            FileSystemWatcher watcher = new(normalized)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
                InternalBufferSize = 32768,
            };

            WatchedRoot entry = new() { Cwd = normalized, Watcher = watcher };
            if (!_watchers.TryAdd(normalized, entry))
            {
                watcher.Dispose();
                return;
            }

            FileSystemEventHandler onFsEvent = (_, e) => OnChange(entry, e.FullPath);
            RenamedEventHandler onRename = (_, e) => OnChange(entry, e.FullPath);
            watcher.Changed += onFsEvent;
            watcher.Created += onFsEvent;
            watcher.Deleted += onFsEvent;
            watcher.Renamed += onRename;
            watcher.EnableRaisingEvents = true;
        }
        catch (Exception ex)
        {
            Log.Debug($"WorkspaceWatcher failed for {normalized}: {ex.Message}");
        }
    }

    private void OnChange(WatchedRoot entry, string fullPath)
    {
        if (_disposed || ShouldIgnore(entry.Cwd, fullPath)) return;

        CancellationTokenSource nextCts = new();
        lock (entry.TimerLock)
        {
            try { entry.PendingDebounce?.Cancel(); } catch { }
            try { entry.PendingDebounce?.Dispose(); } catch { }
            entry.PendingDebounce = nextCts;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(debounceMs, nextCts.Token);
                if (_disposed || nextCts.IsCancellationRequested) return;
                GitStatusDto status = await fileGit.GetGitStatusAsync(entry.Cwd, CancellationToken.None);
                if (!_disposed)
                    eventBus.Publish(new GitStatusChangedEvent(entry.Cwd, status, DateTimeOffset.UtcNow));
            }
            catch (OperationCanceledException)
            {
                // Superseded by a newer change event
            }
            catch (Exception ex)
            {
                Log.Debug($"WorkspaceWatcher refresh failed for {entry.Cwd}: {ex.Message}");
            }
        });
    }

    private static bool ShouldIgnore(string root, string fullPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath)) return true;
        string rel;
        try { rel = Path.GetRelativePath(root, fullPath).Replace('\\', '/'); }
        catch { return true; }

        if (rel.StartsWith(".git/", StringComparison.OrdinalIgnoreCase))
        {
            // Watch HEAD and refs for branch/commit changes; ignore index/objects/logs to avoid git-status feedback loops
            return !(rel.Equals(".git/HEAD", StringComparison.OrdinalIgnoreCase) ||
                     rel.StartsWith(".git/refs/", StringComparison.OrdinalIgnoreCase));
        }

        string[] segments = rel.Split('/', StringSplitOptions.RemoveEmptyEntries);
        foreach (string seg in segments)
        {
            foreach (string ignored in IgnoredSegments)
            {
                if (seg.Equals(ignored, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }
        return false;
    }
    /// <summary>
    /// Performs the Dispose operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (WatchedRoot entry in _watchers.Values)
            entry.Dispose();
        _watchers.Clear();
    }
}
