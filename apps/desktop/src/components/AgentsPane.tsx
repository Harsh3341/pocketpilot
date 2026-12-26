import { useEffect, useState } from 'react';
import { Archive, Bot, GitBranch, Play, Plus, RefreshCw, RotateCcw, ShieldCheck, Trash2, Users } from 'lucide-react';
import { useRuntimeStore } from '../store/useRuntimeStore';
import type { AgentTeamRunDto, CrossAgentReviewResultDto, GitWorktreeDto, WorkspaceCheckpointDto } from '../types';
import { SpecialistRegistry } from './SpecialistRegistry';

export function AgentsPane() {
  const { status, workspaces, sessions, activeSessionId, refreshAll, selectSession } = useRuntimeStore();
  const providers = status?.providers?.length ? status.providers : ['claude', 'codex'];
  const activeSession = sessions.find((s) => s.id === activeSessionId) ?? sessions[0] ?? null;
  const activeWorkspacePath = activeSession?.cwd ?? workspaces[0]?.rootPath ?? '';

  // Cross-Agent Review state
  const [reviewSourceId, setReviewSourceId] = useState(activeSession?.id ?? '');
  const [reviewerProvider, setReviewerProvider] = useState(
    providers.find((p) => p !== activeSession?.provider) ?? providers[0] ?? 'codex'
  );
  const [reviewInstructions, setReviewInstructions] = useState('');
  const [reviewBusy, setReviewBusy] = useState(false);

  // Agent Team state
  const [teamName, setTeamName] = useState('Feature Squad');
  const [teamGoal, setTeamGoal] = useState('');
  const [useWorktrees, setUseWorktrees] = useState(true);
  const [teamBusy, setTeamBusy] = useState(false);

  // Git Worktrees state
  const [worktrees, setWorktrees] = useState<GitWorktreeDto[]>([]);
  const [newBranch, setNewBranch] = useState('');
  const [wtBusy, setWtBusy] = useState(false);
  const [checkpoints, setCheckpoints] = useState<WorkspaceCheckpointDto[]>([]);
  const [checkpointLabel, setCheckpointLabel] = useState('Before changes');
  const [checkpointBusy, setCheckpointBusy] = useState(false);
  const [selectedCheckpointId, setSelectedCheckpointId] = useState('');
  const [selectedCheckpointFiles, setSelectedCheckpointFiles] = useState<string[]>([]);
  const [notice, setNotice] = useState<string | null>(null);

  useEffect(() => {
    if (!reviewSourceId && activeSession) setReviewSourceId(activeSession.id);
  }, [activeSession, reviewSourceId]);

  const loadWorktrees = async () => {
    if (!activeWorkspacePath || !window.pocketpilot) return;
    setWtBusy(true);
    try {
      const list = await window.pocketpilot.call<GitWorktreeDto[]>('worktrees.list', {
        repoPath: activeWorkspacePath,
      });
      setWorktrees(list);
    } catch {
      setWorktrees([]);
    } finally {
      setWtBusy(false);
    }
  };

  const loadCheckpoints = async () => {
    if (!activeWorkspacePath || !window.pocketpilot) return;
    try {
      const list = await window.pocketpilot.call<WorkspaceCheckpointDto[]>('checkpoints.list', {
        repoPath: activeWorkspacePath,
      });
      setCheckpoints(list);
      if (!list.some((item) => item.id === selectedCheckpointId)) setSelectedCheckpointId(list[0]?.id ?? '');
    } catch {
      setCheckpoints([]);
      setSelectedCheckpointId('');
    }
  };

  useEffect(() => {
    void loadWorktrees();
    void loadCheckpoints();
  }, [activeWorkspacePath]);

  useEffect(() => {
    setSelectedCheckpointFiles([]);
  }, [selectedCheckpointId, checkpoints]);

  const handleLaunchReview = async () => {
    if (!reviewSourceId || !window.pocketpilot) return;
    setReviewBusy(true);
    setNotice(null);
    try {
      const res = await window.pocketpilot.call<CrossAgentReviewResultDto>('orchestration.review', {
        sourceSessionId: reviewSourceId,
        reviewerProvider,
        instructions: reviewInstructions.trim() || undefined,
      });
      await refreshAll();
      await selectSession(res.reviewerSession.id);
    } catch (err) {
      setNotice(err instanceof Error ? err.message : String(err));
    } finally {
      setReviewBusy(false);
    }
  };

  const handleLaunchTeam = async () => {
    if (!activeWorkspacePath || !teamGoal.trim() || !window.pocketpilot) return;
    setTeamBusy(true);
    setNotice(null);
    try {
      const primary = providers[0] ?? 'claude';
      const secondary = providers[1] ?? primary;
      const res = await window.pocketpilot.call<AgentTeamRunDto>('orchestration.team', {
        workspacePath: activeWorkspacePath,
        teamName: teamName.trim() || 'Agent Team',
        members: [
          {
            role: 'Implementer',
            provider: primary,
            prompt: `Implement the following goal:\n${teamGoal.trim()}`,
            useWorktree: useWorktrees,
          },
          {
            role: 'Tester',
            provider: secondary,
            prompt: `Write comprehensive tests and edge-case checks for:\n${teamGoal.trim()}`,
            useWorktree: useWorktrees,
          },
        ],
      });
      setTeamGoal('');
      await refreshAll();
      await loadWorktrees();
      if (res.members[0]) {
        await selectSession(res.members[0].session.id);
      }
    } catch (err) {
      setNotice(err instanceof Error ? err.message : String(err));
    } finally {
      setTeamBusy(false);
    }
  };

  const handleCreateWorktree = async () => {
    if (!activeWorkspacePath || !newBranch.trim() || !window.pocketpilot) return;
    setWtBusy(true);
    setNotice(null);
    try {
      const wt = await window.pocketpilot.call<GitWorktreeDto>('worktrees.create', {
        repoPath: activeWorkspacePath,
        branchName: newBranch.trim(),
      });
      setNewBranch('');
      setNotice(`Created isolated worktree at ${wt.path}`);
      await loadWorktrees();
    } catch (err) {
      setNotice(err instanceof Error ? err.message : String(err));
    } finally {
      setWtBusy(false);
    }
  };

  const handleRemoveWorktree = async (wtPath: string) => {
    if (!activeWorkspacePath || !window.pocketpilot) return;
    const confirmed = window.confirm(
      `Remove this Git worktree?\n\n${wtPath}\n\nGit will block removal while tracked or untracked changes remain.`
    );
    if (!confirmed) return;

    setWtBusy(true);
    setNotice(null);
    try {
      await window.pocketpilot.call('worktrees.remove', {
        repoPath: activeWorkspacePath,
        worktreePath: wtPath,
        force: false,
      });
      await loadWorktrees();
    } catch (err) {
      const message = err instanceof Error ? err.message : String(err);
      const isDirty = /modified|untracked|contains changes|is dirty|use --force/i.test(message);
      setNotice(isDirty
        ? `Git refused to remove this worktree because it contains uncommitted changes. Commit or move the changes, then try again. (${message})`
        : message);
    } finally {
      setWtBusy(false);
    }
  };

  const handleCreateCheckpoint = async () => {
    if (!activeWorkspacePath || !checkpointLabel.trim() || !window.pocketpilot) return;
    setCheckpointBusy(true);
    setNotice(null);
    try {
      const checkpoint = await window.pocketpilot.call<WorkspaceCheckpointDto>('checkpoints.create', {
        repoPath: activeWorkspacePath,
        label: checkpointLabel.trim(),
      });
      setCheckpoints((current) => [checkpoint, ...current]);
      setSelectedCheckpointId(checkpoint.id);
      setNotice(`Checkpoint “${checkpoint.label}” saved with ${checkpoint.files.length} file${checkpoint.files.length === 1 ? '' : 's'}.`);
    } catch (err) {
      setNotice(err instanceof Error ? err.message : String(err));
    } finally {
      setCheckpointBusy(false);
    }
  };

  const handleRestoreCheckpointFiles = async () => {
    const checkpoint = checkpoints.find((item) => item.id === selectedCheckpointId);
    if (!checkpoint || selectedCheckpointFiles.length === 0 || !window.pocketpilot) return;
    const confirmed = window.confirm(
      `Restore ${selectedCheckpointFiles.length} selected file${selectedCheckpointFiles.length === 1 ? '' : 's'} from “${checkpoint.label}”?\n\nCurrent contents of those files will be replaced.`
    );
    if (!confirmed) return;

    setCheckpointBusy(true);
    setNotice(null);
    try {
      await window.pocketpilot.call('checkpoints.restore', {
        repoPath: activeWorkspacePath,
        checkpointId: checkpoint.id,
        files: selectedCheckpointFiles,
      });
      setNotice(`Restored ${selectedCheckpointFiles.length} selected file${selectedCheckpointFiles.length === 1 ? '' : 's'} from “${checkpoint.label}”.`);
    } catch (err) {
      setNotice(err instanceof Error ? err.message : String(err));
    } finally {
      setCheckpointBusy(false);
    }
  };

  return (
    <div className="flex h-full flex-col">
      <div className="border-b border-zinc-800 px-5 py-3">
        <h2 className="text-sm font-semibold text-zinc-100">Agents, Teams & Git Worktrees</h2>
        <p className="text-xs text-zinc-400">
          Orchestrate cross-agent code reviews, parallel agent teams, and isolated Git worktrees across Claude Code, Codex, and ACP providers.
        </p>
      </div>

      <div className="flex-1 overflow-y-auto p-5 space-y-5 max-w-3xl">
        <SpecialistRegistry />
        {notice && (
          <div className="rounded-lg border border-amber-500/30 bg-amber-500/10 px-3 py-2 text-xs text-amber-200">
            {notice}
          </div>
        )}

        {/* Cross-Agent Review */}
        <section className="rounded-xl border border-zinc-800 bg-zinc-900/50 p-4 space-y-3">
          <div className="flex items-center gap-2 text-sm font-medium text-zinc-100">
            <ShieldCheck className="h-4 w-4 text-emerald-400" />
            Cross-Agent Review
          </div>
          <p className="text-xs text-zinc-400">
            Have a second independent provider review the uncommitted Git diff from an active session.
          </p>
          <div className="grid grid-cols-2 gap-3">
            <div>
              <label className="block text-[11px] text-zinc-400 mb-1">Source Session</label>
              <select
                value={reviewSourceId}
                onChange={(e) => setReviewSourceId(e.target.value)}
                className="w-full rounded-md border border-zinc-700 bg-zinc-950 px-2.5 py-1.5 text-xs text-zinc-100"
              >
                {sessions.length === 0 ? (
                  <option value="">No sessions yet</option>
                ) : (
                  sessions.map((s) => (
                    <option key={s.id} value={s.id}>
                      [{s.provider}] {s.title}
                    </option>
                  ))
                )}
              </select>
            </div>
            <div>
              <label className="block text-[11px] text-zinc-400 mb-1">Reviewer Provider</label>
              <select
                value={reviewerProvider}
                onChange={(e) => setReviewerProvider(e.target.value)}
                className="w-full rounded-md border border-zinc-700 bg-zinc-950 px-2.5 py-1.5 text-xs text-zinc-100"
              >
                {providers.map((p) => (
                  <option key={p} value={p}>
                    {p}
                  </option>
                ))}
              </select>
            </div>
          </div>
          <input
            type="text"
            value={reviewInstructions}
            onChange={(e) => setReviewInstructions(e.target.value)}
            placeholder="Optional focus (e.g., check concurrency & error handling)"
            className="w-full rounded-md border border-zinc-700 bg-zinc-950 px-2.5 py-1.5 text-xs text-zinc-100 placeholder:text-zinc-500"
          />
          <button
            onClick={() => void handleLaunchReview()}
            disabled={!reviewSourceId || reviewBusy}
            className="inline-flex items-center gap-1.5 rounded-md bg-emerald-600 px-3 py-1.5 text-xs font-medium text-white hover:bg-emerald-500 disabled:opacity-40"
          >
            <Play className="h-3.5 w-3.5" />
            {reviewBusy ? 'Starting Review…' : 'Start Independent Review'}
          </button>
        </section>

        {/* Agent Team Launcher */}
        <section className="rounded-xl border border-zinc-800 bg-zinc-900/50 p-4 space-y-3">
          <div className="flex items-center gap-2 text-sm font-medium text-zinc-100">
            <Users className="h-4 w-4 text-indigo-400" />
            Parallel Agent Team
          </div>
          <p className="text-xs text-zinc-400">
            Spawn an Implementer and Tester in parallel on <code className="text-zinc-300">{activeWorkspacePath || '(open a workspace first)'}</code>.
          </p>
          <div className="grid grid-cols-2 gap-3">
            <input
              type="text"
              value={teamName}
              onChange={(e) => setTeamName(e.target.value)}
              placeholder="Team name"
              className="rounded-md border border-zinc-700 bg-zinc-950 px-2.5 py-1.5 text-xs text-zinc-100"
            />
            <label className="flex items-center gap-2 text-xs text-zinc-300">
              <input
                type="checkbox"
                checked={useWorktrees}
                onChange={(e) => setUseWorktrees(e.target.checked)}
                className="rounded border-zinc-700"
              />
              Isolate each agent in its own Git worktree
            </label>
          </div>
          <textarea
            value={teamGoal}
            onChange={(e) => setTeamGoal(e.target.value)}
            rows={3}
            placeholder="Describe the feature or task for the agent team…"
            className="w-full rounded-md border border-zinc-700 bg-zinc-950 px-2.5 py-1.5 text-xs text-zinc-100 placeholder:text-zinc-500"
          />
          <button
            onClick={() => void handleLaunchTeam()}
            disabled={!activeWorkspacePath || !teamGoal.trim() || teamBusy}
            className="inline-flex items-center gap-1.5 rounded-md bg-indigo-600 px-3 py-1.5 text-xs font-medium text-white hover:bg-indigo-500 disabled:opacity-40"
          >
            <Bot className="h-3.5 w-3.5" />
            {teamBusy ? 'Launching Team…' : 'Launch Agent Team'}
          </button>
        </section>

        {/* Workspace Checkpoints */}
        <section className="rounded-xl border border-zinc-800 bg-zinc-900/50 p-4 space-y-3">
          <div className="flex items-center gap-2 text-sm font-medium text-zinc-100">
            <Archive className="h-4 w-4 text-amber-400" />
            Workspace Checkpoints
          </div>
          <p className="text-xs text-zinc-400">
            Save a durable snapshot of tracked and non-ignored files, then restore selected files later. Creating a checkpoint leaves your working tree and Git index untouched.
          </p>
          <div className="flex gap-2">
            <input
              type="text"
              value={checkpointLabel}
              onChange={(event) => setCheckpointLabel(event.target.value)}
              placeholder="Checkpoint name"
              className="flex-1 rounded-md border border-zinc-700 bg-zinc-950 px-2.5 py-1.5 text-xs text-zinc-100 placeholder:text-zinc-500"
            />
            <button
              onClick={() => void handleCreateCheckpoint()}
              disabled={!activeWorkspacePath || !checkpointLabel.trim() || checkpointBusy}
              className="inline-flex items-center gap-1 rounded-md bg-amber-600 px-3 py-1.5 text-xs font-medium text-white hover:bg-amber-500 disabled:opacity-40"
            >
              <Archive className="h-3.5 w-3.5" />
              {checkpointBusy ? 'Saving…' : 'Save Checkpoint'}
            </button>
          </div>

          {checkpoints.length === 0 ? (
            <div className="text-xs text-zinc-500">No checkpoints saved for this Git repository.</div>
          ) : (
            <>
              <select
                value={selectedCheckpointId}
                onChange={(event) => setSelectedCheckpointId(event.target.value)}
                className="w-full rounded-md border border-zinc-700 bg-zinc-950 px-2.5 py-1.5 text-xs text-zinc-100"
              >
                {checkpoints.map((checkpoint) => (
                  <option key={checkpoint.id} value={checkpoint.id}>
                    {checkpoint.label} · {new Date(checkpoint.createdAt).toLocaleString()} · {checkpoint.branch}
                  </option>
                ))}
              </select>
              <div className="flex items-center justify-between text-[11px] text-zinc-400">
                <span>{selectedCheckpointFiles.length} of {checkpoints.find((item) => item.id === selectedCheckpointId)?.files.length ?? 0} files selected · up to 500 per restore</span>
                <button
                  onClick={() => {
                    const checkpoint = checkpoints.find((item) => item.id === selectedCheckpointId);
                    setSelectedCheckpointFiles((current) => current.length === checkpoint?.files.length ? [] : checkpoint?.files ?? []);
                  }}
                  className="rounded px-2 py-1 hover:bg-zinc-800 hover:text-zinc-100"
                >
                  {selectedCheckpointFiles.length === (checkpoints.find((item) => item.id === selectedCheckpointId)?.files.length ?? 0) ? 'Clear selection' : 'Select all'}
                </button>
              </div>
              <div className="max-h-56 space-y-1 overflow-y-auto rounded-lg border border-zinc-800 bg-zinc-950/70 p-2">
                {(checkpoints.find((item) => item.id === selectedCheckpointId)?.files ?? []).map((file) => (
                  <label key={file} className="flex items-center gap-2 rounded px-1.5 py-1 text-xs text-zinc-300 hover:bg-zinc-900">
                    <input
                      type="checkbox"
                      checked={selectedCheckpointFiles.includes(file)}
                      disabled={!selectedCheckpointFiles.includes(file) && selectedCheckpointFiles.length >= 500}
                      onChange={(event) => setSelectedCheckpointFiles((current) => event.target.checked
                        ? [...current, file]
                        : current.filter((item) => item !== file))}
                      className="rounded border-zinc-700"
                    />
                    <span className="truncate font-mono">{file}</span>
                  </label>
                ))}
              </div>
              <button
                onClick={() => void handleRestoreCheckpointFiles()}
                disabled={!selectedCheckpointFiles.length || checkpointBusy}
                className="inline-flex items-center gap-1.5 rounded-md bg-zinc-800 px-3 py-1.5 text-xs font-medium text-zinc-100 hover:bg-zinc-700 disabled:opacity-40"
              >
                <RotateCcw className="h-3.5 w-3.5" />
                Restore selected files
              </button>
            </>
          )}
        </section>

        {/* Git Worktrees */}
        <section className="rounded-xl border border-zinc-800 bg-zinc-900/50 p-4 space-y-3">
          <div className="flex items-center justify-between">
            <div className="flex items-center gap-2 text-sm font-medium text-zinc-100">
              <GitBranch className="h-4 w-4 text-sky-400" />
              Git Worktrees
            </div>
            <button
              onClick={() => void loadWorktrees()}
              className="rounded p-1 text-zinc-400 hover:bg-zinc-800 hover:text-zinc-100"
              title="Refresh worktrees"
            >
              <RefreshCw className={`h-3.5 w-3.5 ${wtBusy ? 'animate-spin' : ''}`} />
            </button>
          </div>

          <div className="flex gap-2">
            <input
              type="text"
              value={newBranch}
              onChange={(e) => setNewBranch(e.target.value)}
              placeholder="New branch name (e.g., F-auth-fix)"
              className="flex-1 rounded-md border border-zinc-700 bg-zinc-950 px-2.5 py-1.5 text-xs text-zinc-100 placeholder:text-zinc-500"
            />
            <button
              onClick={() => void handleCreateWorktree()}
              disabled={!activeWorkspacePath || !newBranch.trim() || wtBusy}
              className="inline-flex items-center gap-1 rounded-md bg-zinc-800 px-3 py-1.5 text-xs font-medium text-zinc-100 hover:bg-zinc-700 disabled:opacity-40"
            >
              <Plus className="h-3.5 w-3.5" />
              Create Worktree
            </button>
          </div>

          <div className="space-y-1.5">
            {worktrees.length === 0 ? (
              <div className="text-xs text-zinc-500">No Git worktrees detected for the current workspace.</div>
            ) : (
              worktrees.map((wt) => (
                <div
                  key={wt.path}
                  className="flex items-center justify-between rounded-lg border border-zinc-800 bg-zinc-950/70 px-3 py-2 text-xs"
                >
                  <div className="min-w-0">
                    <div className="flex items-center gap-2">
                      <span className="font-medium text-zinc-100">{wt.branch ?? '(detached)'}</span>
                      {wt.isMain && (
                        <span className="rounded bg-zinc-800 px-1.5 py-0.5 text-[10px] text-zinc-400">
                          main
                        </span>
                      )}
                    </div>
                    <div className="truncate font-mono text-[11px] text-zinc-500">{wt.path}</div>
                  </div>
                  {!wt.isMain && (
                    <button
                      onClick={() => void handleRemoveWorktree(wt.path)}
                      className="ml-2 rounded p-1 text-zinc-400 hover:bg-rose-500/15 hover:text-rose-300"
                      title="Remove worktree"
                    >
                      <Trash2 className="h-3.5 w-3.5" />
                    </button>
                  )}
                </div>
              ))
            )}
          </div>
        </section>
      </div>
    </div>
  );
}
