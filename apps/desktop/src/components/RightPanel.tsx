import { useCallback, useEffect, useRef, useState } from 'react';
import {
  AlertTriangle,
  Check,
  CheckCircle2,
  ChevronDown,
  ChevronRight,
  Clock,
  ExternalLink,
  FileText,
  Folder,
  GitBranch,
  GitCommit,
  GitPullRequest,
  RefreshCw,
  Send,
  Upload,
} from 'lucide-react';
import { useRuntimeStore } from '../store/useRuntimeStore';
import { readWorkspaceLayoutValue, writeWorkspaceLayoutValue } from '../utils/workspaceLayout';
import type {
  FileEntryDto,
  GitCommitResultDto,
  GitCommitSummaryDto,
  GitPushResultDto,
  GitStatusDto,
  PullRequestInfoDto,
} from '../types';

const RIGHT_PANEL_WIDTH_STORAGE_KEY = 'pocketpilot.rightPanel.width';
const DEFAULT_RIGHT_PANEL_WIDTH = 288;
const MIN_RIGHT_PANEL_WIDTH = 200;
const MAX_RIGHT_PANEL_WIDTH = 640;

function clampRightPanelWidth(width: number): number {
  const maxAllowed =
    typeof window !== 'undefined'
      ? Math.max(MIN_RIGHT_PANEL_WIDTH, Math.min(MAX_RIGHT_PANEL_WIDTH, window.innerWidth - 360))
      : MAX_RIGHT_PANEL_WIDTH;
  return Math.max(MIN_RIGHT_PANEL_WIDTH, Math.min(maxAllowed, Math.round(width)));
}

function loadSavedRightPanelWidth(workspaceId?: string | null): number {
  try {
    const raw = readWorkspaceLayoutValue(workspaceId, 'rightPanel.width', RIGHT_PANEL_WIDTH_STORAGE_KEY);
    if (!raw) return DEFAULT_RIGHT_PANEL_WIDTH;
    const parsed = Number(raw);
    return Number.isFinite(parsed) ? clampRightPanelWidth(parsed) : DEFAULT_RIGHT_PANEL_WIDTH;
  } catch {
    return DEFAULT_RIGHT_PANEL_WIDTH;
  }
}

function saveRightPanelWidth(width: number, workspaceId?: string | null): void {
  writeWorkspaceLayoutValue(workspaceId, 'rightPanel.width', String(Math.round(width)));
}

export function RightPanel() {
  const {
    sessions,
    activeSessionId,
    gitStatus,
    refreshGitStatus,
    openWorkspaceFile,
    openGitDiff,
    enqueueTurn,
    setActiveTab,
  } = useRuntimeStore();

  const [tab, setTab] = useState<'changes' | 'files'>('changes');
  const [diffSource, setDiffSource] = useState<'uncommitted' | 'commits'>('uncommitted');
  const [commits, setCommits] = useState<GitCommitSummaryDto[]>([]);
  const [selectedCommit, setSelectedCommit] = useState<GitCommitSummaryDto | null>(null);
  const [commitStatus, setCommitStatus] = useState<GitStatusDto | null>(null);
  const [rootEntries, setRootEntries] = useState<FileEntryDto[]>([]);
  const [expanded, setExpanded] = useState<Record<string, FileEntryDto[]>>({});
  const [width, setWidth] = useState<number>(() => loadSavedRightPanelWidth());
  const activeWorkspaceId = sessions.find((session) => session.id === activeSessionId)?.workspaceId;
  const activeWorkspaceIdRef = useRef(activeWorkspaceId);
  activeWorkspaceIdRef.current = activeWorkspaceId;
  const [isResizing, setIsResizing] = useState(false);
  const widthRef = useRef(width);
  widthRef.current = width;
  const dragCleanupRef = useRef<(() => void) | null>(null);

  useEffect(() => {
    setWidth(loadSavedRightPanelWidth(activeWorkspaceId));
  }, [activeWorkspaceId]);

  useEffect(() => {
    const onWindowResize = () => {
      setWidth((prev) => clampRightPanelWidth(prev));
    };
    window.addEventListener('resize', onWindowResize);
    return () => {
      window.removeEventListener('resize', onWindowResize);
      dragCleanupRef.current?.();
    };
  }, []);

  const handleResizeStart = (e: React.MouseEvent) => {
    e.preventDefault();
    dragCleanupRef.current?.();

    const startX = e.clientX;
    const startWidth = widthRef.current;
    const prevCursor = document.body.style.cursor;
    const prevUserSelect = document.body.style.userSelect;

    setIsResizing(true);
    document.body.style.cursor = 'col-resize';
    document.body.style.userSelect = 'none';

    const onMove = (moveEv: MouseEvent) => {
      const nextWidth = clampRightPanelWidth(startWidth + (startX - moveEv.clientX));
      setWidth(nextWidth);
    };

    const cleanup = () => {
      window.removeEventListener('mousemove', onMove);
      window.removeEventListener('mouseup', onUp);
      document.body.style.cursor = prevCursor;
      document.body.style.userSelect = prevUserSelect;
      dragCleanupRef.current = null;
    };

    const onUp = () => {
      cleanup();
      setIsResizing(false);
      saveRightPanelWidth(widthRef.current, activeWorkspaceIdRef.current);
      window.dispatchEvent(new Event('resize'));
    };

    dragCleanupRef.current = cleanup;
    window.addEventListener('mousemove', onMove);
    window.addEventListener('mouseup', onUp);
  };

  const handleResizeReset = () => {
    const nextWidth = clampRightPanelWidth(DEFAULT_RIGHT_PANEL_WIDTH);
    setWidth(nextWidth);
    saveRightPanelWidth(nextWidth, activeWorkspaceIdRef.current);
    window.dispatchEvent(new Event('resize'));
  };

  const handleResizeKeyDown = (e: React.KeyboardEvent) => {
    if (e.key === 'ArrowLeft' || e.key === 'ArrowRight') {
      e.preventDefault();
      const delta = e.key === 'ArrowLeft' ? 16 : -16;
      const nextWidth = clampRightPanelWidth(widthRef.current + delta);
      setWidth(nextWidth);
      saveRightPanelWidth(nextWidth, activeWorkspaceIdRef.current);
      window.dispatchEvent(new Event('resize'));
    } else if (e.key === 'Home') {
      e.preventDefault();
      handleResizeReset();
    }
  };

  // Commit / Push / PR state
  const [commitMessage, setCommitMessage] = useState('');
  const [gitBusy, setGitBusy] = useState(false);
  const [gitNotice, setGitNotice] = useState<{ kind: 'ok' | 'err'; text: string } | null>(null);
  const [prInfo, setPrInfo] = useState<PullRequestInfoDto | null>(null);
  const [showPrForm, setShowPrForm] = useState(false);
  const [prTitle, setPrTitle] = useState('');
  const [prBody, setPrBody] = useState('');
  const [prBase, setPrBase] = useState('');
  const [prDraft, setPrDraft] = useState(false);

  const session = sessions.find((s) => s.id === activeSessionId);
  const cwd = session?.cwd;

  const refreshPrStatus = useCallback(async (targetCwd: string) => {
    try {
      const info = await window.pocketpilot?.call<PullRequestInfoDto>('git.pr.status', {
        cwd: targetCwd,
      });
      setPrInfo(info ?? null);
    } catch {
      setPrInfo(null);
    }
  }, []);

  useEffect(() => {
    if (!cwd) {
      setRootEntries([]);
      setExpanded({});
      setCommits([]);
      setSelectedCommit(null);
      setCommitStatus(null);
      setPrInfo(null);
      setGitNotice(null);
      return;
    }
    void refreshGitStatus(cwd);
    void refreshPrStatus(cwd);
    void window.pocketpilot
      ?.call<FileEntryDto[]>('files.tree', { cwd })
      .then((entries) => {
        setRootEntries(entries);
        setExpanded({});
      })
      .catch(() => setRootEntries([]));
  }, [cwd, refreshGitStatus, refreshPrStatus]);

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

  const toggleStage = async (path: string, currentlyStaged: boolean) => {
    if (!cwd) return;
    setGitNotice(null);
    try {
      await window.pocketpilot?.call<GitStatusDto>(
        currentlyStaged ? 'git.unstage' : 'git.stage',
        { cwd, paths: [path] },
      );
      await refreshGitStatus(cwd);
    } catch (e) {
      setGitNotice({ kind: 'err', text: String(e) });
    }
  };

  const stageOrUnstageAll = async (stage: boolean) => {
    if (!cwd) return;
    setGitNotice(null);
    try {
      await window.pocketpilot?.call<GitStatusDto>(stage ? 'git.stage' : 'git.unstage', { cwd });
      await refreshGitStatus(cwd);
    } catch (e) {
      setGitNotice({ kind: 'err', text: String(e) });
    }
  };

  const handleCommit = async () => {
    if (!cwd || !commitMessage.trim() || gitBusy) return;
    setGitBusy(true);
    setGitNotice(null);
    try {
      const hasStaged = Boolean(gitStatus?.changes.some((c) => c.isStaged));
      const res = await window.pocketpilot?.call<GitCommitResultDto>('git.commit', {
        cwd,
        message: commitMessage.trim(),
        stageAll: !hasStaged,
      });
      if (res?.ok) {
        setCommitMessage('');
        setGitNotice({ kind: 'ok', text: res.message });
        await refreshGitStatus(cwd);
      } else {
        setGitNotice({ kind: 'err', text: res?.message ?? 'Commit failed.' });
      }
    } catch (e) {
      setGitNotice({ kind: 'err', text: String(e) });
    } finally {
      setGitBusy(false);
    }
  };

  const handlePush = async () => {
    if (!cwd || gitBusy) return;
    setGitBusy(true);
    setGitNotice(null);
    try {
      const res = await window.pocketpilot?.call<GitPushResultDto>('git.push', {
        cwd,
        setUpstream: true,
      });
      if (res?.ok) {
        setGitNotice({ kind: 'ok', text: 'Pushed to remote.' });
        void refreshPrStatus(cwd);
      } else {
        setGitNotice({ kind: 'err', text: res?.message ?? 'Push failed.' });
      }
    } catch (e) {
      setGitNotice({ kind: 'err', text: String(e) });
    } finally {
      setGitBusy(false);
    }
  };

  const handleCreatePr = async () => {
    if (!cwd || !prTitle.trim() || gitBusy) return;
    setGitBusy(true);
    setGitNotice(null);
    try {
      const info = await window.pocketpilot?.call<PullRequestInfoDto>('git.pr.create', {
        cwd,
        title: prTitle.trim(),
        body: prBody.trim() || undefined,
        baseBranch: prBase.trim() || undefined,
        draft: prDraft,
      });
      if (info?.exists) {
        setPrInfo(info);
        setShowPrForm(false);
        setPrTitle('');
        setPrBody('');
        setGitNotice({ kind: 'ok', text: `Created PR #${info.number ?? ''}`.trim() });
      } else {
        setGitNotice({ kind: 'err', text: info?.error ?? 'Failed to create PR.' });
      }
    } catch (e) {
      setGitNotice({ kind: 'err', text: String(e) });
    } finally {
      setGitBusy(false);
    }
  };

  const failingChecks = (prInfo?.checks ?? []).filter((c) => {
    const conc = (c.conclusion ?? '').toUpperCase();
    const st = (c.status ?? '').toUpperCase();
    return conc === 'FAILURE' || conc === 'ERROR' || conc === 'TIMED_OUT' || st === 'FAILURE' || st === 'ERROR';
  });

  const handleSendFailingChecksToAgent = async () => {
    if (!session || failingChecks.length === 0) return;
    const summary = failingChecks
      .map((c) => `- ${c.name} (${c.conclusion ?? c.status})${c.detailsUrl ? `: ${c.detailsUrl}` : ''}`)
      .join('\n');
    const prompt = `CI checks are failing on PR #${prInfo?.number ?? ''} (${prInfo?.url ?? gitStatus?.branch ?? ''}):\n\n${summary}\n\nPlease investigate the failures, fix the root cause, and verify locally.`;
    setActiveTab('chat');
    await enqueueTurn(session.id, prompt, 'Queue');
  };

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
  const stagedCount = gitStatus?.changes.filter((c) => c.isStaged).length ?? 0;

  return (
    <aside
      style={{ width: `${width}px` }}
      className="relative flex h-full shrink-0 flex-col border-l border-zinc-800 bg-zinc-950/95"
    >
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
            onClick={() => {
              void refreshGitStatus(cwd);
              void refreshPrStatus(cwd);
            }}
            title="Refresh Git status & PR checks (auto-updates live)"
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
            <div className="space-y-2.5">
              {/* Branch summary */}
              <div className="rounded-lg border border-zinc-800 bg-zinc-900/60 p-2.5 text-xs">
                <div className="flex items-center justify-between gap-1.5">
                  <div className="flex min-w-0 items-center gap-1.5 font-medium text-zinc-200">
                    <GitBranch className="h-3.5 w-3.5 shrink-0 text-indigo-400" />
                    <span className="truncate">{gitStatus.branch ?? 'HEAD'}</span>
                  </div>
                  <span className="text-[10px] text-emerald-400" title="Auto-refreshing live">
                    Live
                  </span>
                </div>
                <div className="mt-1.5 flex items-center gap-3 text-[11px]">
                  <span className="text-zinc-400">
                    {gitStatus.changes.length} file(s)
                  </span>
                  <span className="font-mono text-emerald-400">+{gitStatus.totalAdditions}</span>
                  <span className="font-mono text-rose-400">-{gitStatus.totalDeletions}</span>
                </div>
              </div>

              {/* Commit & Push box */}
              <div className="rounded-lg border border-zinc-800 bg-zinc-900/40 p-2 space-y-1.5">
                <textarea
                  rows={2}
                  value={commitMessage}
                  onChange={(e) => setCommitMessage(e.target.value)}
                  onKeyDown={(e) => {
                    if (e.key === 'Enter' && (e.ctrlKey || e.metaKey)) {
                      e.preventDefault();
                      void handleCommit();
                    }
                  }}
                  placeholder={
                    stagedCount > 0
                      ? `Commit message (${stagedCount} staged)...`
                      : 'Commit message (stages all if none staged)...'
                  }
                  className="w-full resize-none rounded border border-zinc-800 bg-zinc-950 px-2 py-1 text-[11px] text-zinc-200 placeholder-zinc-500 focus:border-indigo-500 focus:outline-none"
                />
                <div className="flex items-center gap-1.5">
                  <button
                    onClick={() => void handleCommit()}
                    disabled={gitBusy || !commitMessage.trim() || gitStatus.changes.length === 0}
                    className="flex flex-1 items-center justify-center gap-1 rounded bg-indigo-600 px-2 py-1 text-[11px] font-medium text-white hover:bg-indigo-500 disabled:opacity-40"
                  >
                    <Check className="h-3 w-3" />
                    Commit
                  </button>
                  <button
                    onClick={() => void handlePush()}
                    disabled={gitBusy}
                    title="Push current branch to remote"
                    className="flex items-center gap-1 rounded border border-zinc-700 bg-zinc-900 px-2 py-1 text-[11px] font-medium text-zinc-200 hover:bg-zinc-800 disabled:opacity-40"
                  >
                    <Upload className="h-3 w-3" />
                    Push
                  </button>
                </div>
                {gitNotice && (
                  <p
                    className={`truncate text-[10px] ${
                      gitNotice.kind === 'ok' ? 'text-emerald-400' : 'text-rose-400'
                    }`}
                    title={gitNotice.text}
                  >
                    {gitNotice.text}
                  </p>
                )}
              </div>

              {/* Pull Request & CI Checks */}
              <div className="rounded-lg border border-zinc-800 bg-zinc-900/40 p-2 space-y-1.5">
                <div className="flex items-center justify-between">
                  <span className="flex items-center gap-1 text-[11px] font-medium text-zinc-300">
                    <GitPullRequest className="h-3.5 w-3.5 text-indigo-400" />
                    Pull Request
                  </span>
                  {!prInfo?.exists && (
                    <button
                      onClick={() => {
                        setShowPrForm((v) => !v);
                        if (!prTitle && gitStatus.branch) setPrTitle(gitStatus.branch);
                      }}
                      className="rounded px-1.5 py-0.5 text-[10px] text-indigo-300 hover:bg-zinc-800"
                    >
                      {showPrForm ? 'Cancel' : '+ Create PR'}
                    </button>
                  )}
                </div>

                {prInfo?.exists ? (
                  <div className="space-y-1.5 text-[11px]">
                    <div className="flex items-center justify-between gap-1">
                      <a
                        href={prInfo.url ?? '#'}
                        target="_blank"
                        rel="noreferrer"
                        className="flex min-w-0 items-center gap-1 font-medium text-indigo-300 hover:underline"
                        title={prInfo.title ?? ''}
                      >
                        <span className="shrink-0">#{prInfo.number}</span>
                        <span className="truncate">{prInfo.title}</span>
                        <ExternalLink className="h-3 w-3 shrink-0" />
                      </a>
                      <span className="shrink-0 rounded bg-emerald-950/60 px-1.5 py-0.5 text-[9px] uppercase text-emerald-300">
                        {prInfo.state ?? 'OPEN'}
                      </span>
                    </div>

                    {prInfo.checks.length > 0 && (
                      <div className="space-y-0.5 border-t border-zinc-800/80 pt-1">
                        {prInfo.checks.slice(0, 6).map((chk, idx) => {
                          const conc = (chk.conclusion ?? '').toUpperCase();
                          const st = (chk.status ?? '').toUpperCase();
                          const isFail = conc === 'FAILURE' || conc === 'ERROR' || conc === 'TIMED_OUT' || st === 'FAILURE';
                          const isPass = conc === 'SUCCESS' || st === 'SUCCESS';
                          return (
                            <div
                              key={`${chk.name}-${idx}`}
                              className="flex items-center gap-1.5 text-[10px] text-zinc-400"
                            >
                              {isFail ? (
                                <AlertTriangle className="h-3 w-3 shrink-0 text-rose-400" />
                              ) : isPass ? (
                                <CheckCircle2 className="h-3 w-3 shrink-0 text-emerald-400" />
                              ) : (
                                <Clock className="h-3 w-3 shrink-0 text-amber-400" />
                              )}
                              <span className="truncate">{chk.name}</span>
                            </div>
                          );
                        })}
                      </div>
                    )}

                    {failingChecks.length > 0 && session && (
                      <button
                        onClick={() => void handleSendFailingChecksToAgent()}
                        className="flex w-full items-center justify-center gap-1 rounded bg-rose-950/70 px-2 py-1 text-[10px] font-medium text-rose-200 hover:bg-rose-900/80"
                      >
                        <Send className="h-3 w-3" />
                        Send {failingChecks.length} failing check(s) to agent
                      </button>
                    )}
                  </div>
                ) : showPrForm ? (
                  <div className="space-y-1.5 pt-1">
                    <input
                      value={prTitle}
                      onChange={(e) => setPrTitle(e.target.value)}
                      placeholder="PR title"
                      className="w-full rounded border border-zinc-800 bg-zinc-950 px-2 py-1 text-[11px] text-zinc-200 focus:border-indigo-500 focus:outline-none"
                    />
                    <textarea
                      rows={2}
                      value={prBody}
                      onChange={(e) => setPrBody(e.target.value)}
                      placeholder="Description (optional)"
                      className="w-full resize-none rounded border border-zinc-800 bg-zinc-950 px-2 py-1 text-[11px] text-zinc-200 focus:border-indigo-500 focus:outline-none"
                    />
                    <div className="flex items-center gap-2">
                      <input
                        value={prBase}
                        onChange={(e) => setPrBase(e.target.value)}
                        placeholder="Base (default)"
                        className="flex-1 rounded border border-zinc-800 bg-zinc-950 px-2 py-1 text-[10px] text-zinc-200 focus:border-indigo-500 focus:outline-none"
                      />
                      <label className="flex items-center gap-1 text-[10px] text-zinc-400">
                        <input
                          type="checkbox"
                          checked={prDraft}
                          onChange={(e) => setPrDraft(e.target.checked)}
                        />
                        Draft
                      </label>
                    </div>
                    <button
                      onClick={() => void handleCreatePr()}
                      disabled={gitBusy || !prTitle.trim()}
                      className="w-full rounded bg-indigo-600 px-2 py-1 text-[11px] font-medium text-white hover:bg-indigo-500 disabled:opacity-40"
                    >
                      Create Pull Request
                    </button>
                  </div>
                ) : (
                  <p className="text-[10px] text-zinc-500">
                    {prInfo?.error ? prInfo.error : 'No open PR for this branch.'}
                  </p>
                )}
              </div>

              {/* Uncommitted | Commits switcher */}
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

              {diffSource === 'uncommitted' && gitStatus.changes.length > 0 && (
                <div className="flex items-center justify-between px-1 text-[10px] text-zinc-500">
                  <span>{stagedCount}/{gitStatus.changes.length} staged</span>
                  <div className="flex gap-2">
                    <button
                      onClick={() => void stageOrUnstageAll(true)}
                      className="hover:text-zinc-200"
                    >
                      Stage all
                    </button>
                    {stagedCount > 0 && (
                      <button
                        onClick={() => void stageOrUnstageAll(false)}
                        className="hover:text-zinc-200"
                      >
                        Unstage all
                      </button>
                    )}
                  </div>
                </div>
              )}

              {diffSource === 'commits' && (
                <div className="max-h-36 space-y-1 overflow-y-auto rounded-md border border-zinc-800 bg-zinc-950 p-1">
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
                      <div
                        key={c.path}
                        className="flex items-center gap-1.5 rounded px-1.5 py-1 text-xs text-zinc-300 hover:bg-zinc-900"
                      >
                        {diffSource === 'uncommitted' && (
                          <input
                            type="checkbox"
                            checked={Boolean(c.isStaged)}
                            onChange={() => void toggleStage(c.path, Boolean(c.isStaged))}
                            title={c.isStaged ? 'Unstage file' : 'Stage file'}
                            className="h-3 w-3 shrink-0 accent-indigo-500"
                          />
                        )}
                        <button
                          onClick={() =>
                            diffSource === 'commits' && selectedCommit
                              ? void openGitDiff(cwd, c.path, `${selectedCommit.sha}^`, selectedCommit.sha)
                              : void openGitDiff(cwd, c.path)
                          }
                          className="flex min-w-0 flex-1 items-center gap-1.5 text-left"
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
                      </div>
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

      <div
        role="separator"
        aria-orientation="vertical"
        aria-label="Resize changes and files panel"
        aria-valuemin={MIN_RIGHT_PANEL_WIDTH}
        aria-valuemax={MAX_RIGHT_PANEL_WIDTH}
        aria-valuenow={width}
        tabIndex={0}
        onMouseDown={handleResizeStart}
        onDoubleClick={handleResizeReset}
        onKeyDown={handleResizeKeyDown}
        title="Drag to resize changes and files panel (double-click to reset)"
        className={`absolute top-0 left-0 z-20 h-full w-1.5 -translate-x-1/2 cursor-col-resize transition-colors focus:outline-none ${
          isResizing
            ? 'bg-indigo-500/70'
            : 'bg-transparent hover:bg-indigo-500/50 focus-visible:bg-indigo-500/60'
        }`}
      />
    </aside>
  );
}
