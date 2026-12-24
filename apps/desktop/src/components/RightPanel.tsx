import { useEffect, useState } from 'react';
import {
  ChevronDown,
  ChevronRight,
  FileText,
  Folder,
  GitBranch,
  GitCommit,
  RefreshCw,
} from 'lucide-react';
import { useRuntimeStore } from '../store/useRuntimeStore';
import type { FileEntryDto, GitCommitSummaryDto, GitStatusDto } from '../types';

export function RightPanel() {
  const {
    sessions,
    activeSessionId,
    gitStatus,
    refreshGitStatus,
    openWorkspaceFile,
    openGitDiff,
  } = useRuntimeStore();

  const [tab, setTab] = useState<'changes' | 'files'>('changes');
  const [diffSource, setDiffSource] = useState<'uncommitted' | 'commits'>('uncommitted');
  const [commits, setCommits] = useState<GitCommitSummaryDto[]>([]);
  const [selectedCommit, setSelectedCommit] = useState<GitCommitSummaryDto | null>(null);
  const [commitStatus, setCommitStatus] = useState<GitStatusDto | null>(null);
  const [rootEntries, setRootEntries] = useState<FileEntryDto[]>([]);
  const [expanded, setExpanded] = useState<Record<string, FileEntryDto[]>>({});

  const session = sessions.find((s) => s.id === activeSessionId);
  const cwd = session?.cwd;

  useEffect(() => {
    if (!cwd) {
      setRootEntries([]);
      setExpanded({});
      setCommits([]);
      setSelectedCommit(null);
      setCommitStatus(null);
      return;
    }
    void refreshGitStatus(cwd);
    void window.pocketpilot
      ?.call<FileEntryDto[]>('files.tree', { cwd })
      .then((entries) => {
        setRootEntries(entries);
        setExpanded({});
      })
      .catch(() => setRootEntries([]));
  }, [cwd, refreshGitStatus]);

  useEffect(() => {
    if (!cwd || diffSource !== 'commits') return;
    void window.pocketpilot
      ?.call<GitCommitSummaryDto[]>('git.commits', { cwd, limit: 25 })
      .then((list) => {
        setCommits(list);
        if (list.length > 0 && !selectedCommit) {
          setSelectedCommit(list[0]);
        }
      })
      .catch(() => setCommits([]));
  }, [cwd, diffSource]);

  useEffect(() => {
    if (!cwd || diffSource !== 'commits' || !selectedCommit) {
      setCommitStatus(null);
      return;
    }
    void window.pocketpilot
      ?.call<GitStatusDto>('git.commitChanges', { cwd, commitSha: selectedCommit.sha })
      .then((st) => setCommitStatus(st))
      .catch(() => setCommitStatus(null));
  }, [cwd, diffSource, selectedCommit]);

  const toggleDir = async (relPath: string) => {
    if (!cwd) return;
    if (expanded[relPath]) {
      const next = { ...expanded };
      delete next[relPath];
      setExpanded(next);
      return;
    }
    try {
      const children = await window.pocketpilot?.call<FileEntryDto[]>('files.tree', {
        cwd,
        relativePath: relPath,
      });
      if (children) {
        setExpanded((prev) => ({ ...prev, [relPath]: children }));
      }
    } catch {
      // ignore unreadable directory
    }
  };

  const renderTree = (entries: FileEntryDto[], depth = 0) =>
    entries.map((entry) => {
      const isOpen = Boolean(expanded[entry.relativePath]);
      return (
        <div key={entry.relativePath}>
          <button
            onClick={() =>
              entry.isDirectory
                ? void toggleDir(entry.relativePath)
                : cwd && void openWorkspaceFile(cwd, entry.relativePath)
            }
            style={{ paddingLeft: `${8 + depth * 12}px` }}
            className="flex w-full items-center gap-1.5 rounded py-1 pr-2 text-left text-xs text-zinc-300 hover:bg-zinc-900"
          >
            {entry.isDirectory ? (
              <>
                {isOpen ? (
                  <ChevronDown className="h-3 w-3 shrink-0 text-zinc-500" />
                ) : (
                  <ChevronRight className="h-3 w-3 shrink-0 text-zinc-500" />
                )}
                <Folder className="h-3.5 w-3.5 shrink-0 text-indigo-400" />
              </>
            ) : (
              <>
                <span className="w-3 shrink-0" />
                <FileText className="h-3.5 w-3.5 shrink-0 text-zinc-500" />
              </>
            )}
            <span className="truncate">{entry.name}</span>
          </button>
          {entry.isDirectory && isOpen && renderTree(expanded[entry.relativePath], depth + 1)}
        </div>
      );
    });

  const activeChanges = diffSource === 'commits' ? commitStatus : gitStatus;

  return (
    <aside className="flex h-full w-64 shrink-0 flex-col border-l border-zinc-800 bg-zinc-950/95">
      <div className="flex items-center justify-between border-b border-zinc-800 px-2 py-1.5">
        <div className="flex gap-1">
          <button
            onClick={() => setTab('changes')}
            className={`rounded px-2 py-1 text-xs font-medium ${
              tab === 'changes'
                ? 'bg-zinc-800 text-zinc-100'
                : 'text-zinc-400 hover:text-zinc-200'
            }`}
          >
            Changes
          </button>
          <button
            onClick={() => setTab('files')}
            className={`rounded px-2 py-1 text-xs font-medium ${
              tab === 'files'
                ? 'bg-zinc-800 text-zinc-100'
                : 'text-zinc-400 hover:text-zinc-200'
            }`}
          >
            Files
          </button>
        </div>
        {cwd && (
          <button
            onClick={() => void refreshGitStatus(cwd)}
            title="Refresh Git status (auto-updates live)"
            className="rounded p-1 text-zinc-400 hover:bg-zinc-800 hover:text-zinc-100"
          >
            <RefreshCw className="h-3.5 w-3.5" />
          </button>
        )}
      </div>

      <div className="flex-1 overflow-y-auto p-2">
        {!cwd ? (
          <p className="p-2 text-xs text-zinc-500">Select a session to inspect files and Git changes.</p>
        ) : tab === 'changes' ? (
          gitStatus?.isGitRepo ? (
            <div className="space-y-3">
              <div className="rounded-lg border border-zinc-800 bg-zinc-900/60 p-2.5 text-xs">
                <div className="flex items-center justify-between gap-1.5">
                  <div className="flex items-center gap-1.5 font-medium text-zinc-200 min-w-0">
                    <GitBranch className="h-3.5 w-3.5 shrink-0 text-indigo-400" />
                    <span className="truncate">{gitStatus.branch ?? 'HEAD'}</span>
                  </div>
                  <span className="text-[10px] text-emerald-400" title="Auto-refreshing live">
                    Live
                  </span>
                </div>
                <div className="mt-1.5 flex items-center gap-3 text-[11px]">
                  <span className="text-zinc-400">
                    {gitStatus.changes.length} file(s) changed
                  </span>
                  <span className="font-mono text-emerald-400">+{gitStatus.totalAdditions}</span>
                  <span className="font-mono text-rose-400">-{gitStatus.totalDeletions}</span>
                </div>
              </div>

              <div className="grid grid-cols-2 gap-1 rounded-md bg-zinc-900 p-0.5 text-[11px]">
                <button
                  onClick={() => setDiffSource('uncommitted')}
                  className={`rounded py-1 font-medium ${
                    diffSource === 'uncommitted'
                      ? 'bg-zinc-800 text-zinc-100'
                      : 'text-zinc-400 hover:text-zinc-200'
                  }`}
                >
                  Uncommitted
                </button>
                <button
                  onClick={() => setDiffSource('commits')}
                  className={`rounded py-1 font-medium ${
                    diffSource === 'commits'
                      ? 'bg-zinc-800 text-zinc-100'
                      : 'text-zinc-400 hover:text-zinc-200'
                  }`}
                >
                  Commits
                </button>
              </div>

              {diffSource === 'commits' && (
                <div className="space-y-1 max-h-36 overflow-y-auto rounded-md border border-zinc-800 bg-zinc-950 p-1">
                  {commits.length === 0 ? (
                    <p className="p-1 text-[11px] text-zinc-500">No commits found.</p>
                  ) : (
                    commits.map((c) => (
                      <button
                        key={c.sha}
                        onClick={() => setSelectedCommit(c)}
                        className={`flex w-full items-start gap-1.5 rounded px-1.5 py-1 text-left text-[11px] ${
                          selectedCommit?.sha === c.sha
                            ? 'bg-indigo-600/20 text-indigo-200'
                            : 'text-zinc-400 hover:bg-zinc-900 hover:text-zinc-200'
                        }`}
                      >
                        <GitCommit className="mt-0.5 h-3 w-3 shrink-0" />
                        <span className="font-mono text-[10px] text-zinc-500">{c.shortSha}</span>
                        <span className="truncate">{c.subject}</span>
                      </button>
                    ))
                  )}
                </div>
              )}

              {!activeChanges || activeChanges.changes.length === 0 ? (
                <p className="px-1 text-xs text-zinc-500">
                  {diffSource === 'commits' ? 'No file changes in selected commit.' : 'Working tree clean.'}
                </p>
              ) : (
                <div className="space-y-0.5">
                  {activeChanges.changes.map((c) => {
                    const badgeColor =
                      c.status === 'A'
                        ? 'text-emerald-400'
                        : c.status === 'D'
                          ? 'text-rose-400'
                          : 'text-amber-400';
                    return (
                      <button
                        key={c.path}
                        onClick={() =>
                          diffSource === 'commits' && selectedCommit
                            ? void openGitDiff(cwd, c.path, `${selectedCommit.sha}^`, selectedCommit.sha)
                            : void openGitDiff(cwd, c.path)
                        }
                        className="flex w-full items-center gap-2 rounded px-2 py-1.5 text-left text-xs text-zinc-300 hover:bg-zinc-900"
                        title={c.path}
                      >
                        <span className={`w-3 font-mono font-semibold ${badgeColor}`}>
                          {c.status}
                        </span>
                        <span className="flex-1 truncate font-mono text-[11px]">
                          {c.path}
                        </span>
                        {(c.additions > 0 || c.deletions > 0) && (
                          <span className="shrink-0 font-mono text-[10px] text-zinc-500">
                            +{c.additions}/-{c.deletions}
                          </span>
                        )}
                      </button>
                    );
                  })}
                </div>
              )}
            </div>
          ) : (
            <p className="p-2 text-xs text-zinc-500">Not a Git repository.</p>
          )
        ) : (
          <div className="space-y-0.5">{renderTree(rootEntries)}</div>
        )}
      </div>
    </aside>
  );
}
