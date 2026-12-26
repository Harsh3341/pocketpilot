import { useEffect, useMemo, useState } from 'react';
import { useRuntimeStore } from '../store/useRuntimeStore';

function formatRecentDate(value: string): string {
  const date = new Date(value);
  if (Number.isNaN(date.getTime())) return 'Recently';

  const elapsed = Date.now() - date.getTime();
  if (elapsed < 60_000) return 'Just now';
  if (elapsed < 3_600_000) return `${Math.floor(elapsed / 60_000)}m ago`;
  if (elapsed < 86_400_000) return `${Math.floor(elapsed / 3_600_000)}h ago`;
  if (elapsed < 604_800_000) return `${Math.floor(elapsed / 86_400_000)}d ago`;
  return date.toLocaleDateString(undefined, { month: 'short', day: 'numeric' });
}

export function HomePane() {
  const workspaces = useRuntimeStore((state) => state.workspaces);
  const sessions = useRuntimeStore((state) => state.sessions);
  const status = useRuntimeStore((state) => state.status);
  const connected = useRuntimeStore((state) => state.connected);
  const pendingDecisions = useRuntimeStore((state) => state.pendingDecisions);
  const selectSession = useRuntimeStore((state) => state.selectSession);
  const setActiveTab = useRuntimeStore((state) => state.setActiveTab);
  const openNewTaskModal = useRuntimeStore((state) => state.openNewTaskModal);
  const [goal, setGoal] = useState('');
  const [workspacePath, setWorkspacePath] = useState('');
  const [mode, setMode] = useState<'Auto' | 'Manual'>('Auto');
  const [creating, setCreating] = useState(false);
  const [notice, setNotice] = useState<{ kind: 'error' | 'success'; text: string } | null>(null);

  useEffect(() => {
    if (!workspacePath && workspaces[0]) setWorkspacePath(workspaces[0].rootPath);
  }, [workspacePath, workspaces]);

  const recentSessions = useMemo(
    () => [...sessions].sort((a, b) => Date.parse(b.updatedAt) - Date.parse(a.updatedAt)).slice(0, 5),
    [sessions],
  );
  const recentWorkspaces = useMemo(
    () => [...workspaces].sort((a, b) => Date.parse(b.createdAt) - Date.parse(a.createdAt)).slice(0, 4),
    [workspaces],
  );
  const workspaceName = (workspaceId: string) => workspaces.find((item) => item.id === workspaceId)?.name;

  const openSession = (sessionId: string) => {
    void selectSession(sessionId);
    setActiveTab('chat');
  };

  const createMission = async () => {
    if (!goal.trim() || !workspacePath || !window.pocketpilot) return;
    setCreating(true);
    setNotice(null);
    try {
      const mission = await window.pocketpilot.call<{ id: string }>('missions.create', {
        workspacePath,
        goal: goal.trim(),
        mode,
        requestId: crypto.randomUUID(),
      });
      await window.pocketpilot.call('missions.tasks.add', {
        missionId: mission.id,
        name: 'Implement request',
        role: 'implementer',
        writeScope: [],
        requiredChecks: [],
      });
      setNotice({ kind: 'success', text: 'Mission created. Review its plan and start the first task in Mission Control.' });
      setGoal('');
      setActiveTab('missions');
    } catch (error) {
      setNotice({ kind: 'error', text: error instanceof Error ? error.message : String(error) });
    } finally {
      setCreating(false);
    }
  };

  return (
    <section className="h-full overflow-auto bg-[var(--surface-base)] px-5 py-8 text-[var(--content-primary)] sm:px-8 sm:py-10">
      <div className="mx-auto max-w-5xl">
        <header className="flex flex-col gap-6 sm:flex-row sm:items-end sm:justify-between">
          <div>
            <p className="text-xs font-semibold uppercase tracking-[0.16em] text-[var(--content-secondary)]">PocketPilot</p>
            <h1 className="mt-2 text-3xl font-semibold tracking-tight">Good to have you back.</h1>
            <p className="mt-2 max-w-xl text-sm text-[var(--content-secondary)]">Pick up where you left off, or give your agents a new mission.</p>
          </div>
          <button
            type="button"
            onClick={() => setActiveTab('missions')}
            className="inline-flex min-h-11 shrink-0 items-center justify-center gap-2 rounded-lg bg-[var(--brand)] px-5 py-3 text-sm font-semibold text-white shadow-sm transition hover:brightness-110 focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-[var(--focus-ring)] focus-visible:ring-offset-2 focus-visible:ring-offset-[var(--surface-base)]"
          >
            <span aria-hidden="true" className="text-lg leading-none">+</span>
            Start a new mission
          </button>
        </header>

        <section aria-labelledby="home-composer-heading" className="mt-8 rounded-2xl border border-[var(--border-subtle)] bg-[var(--surface-raised)] p-4 shadow-sm sm:p-5">
          <div className="flex flex-col gap-2 sm:flex-row sm:items-start sm:justify-between">
            <div>
              <h2 id="home-composer-heading" className="text-base font-semibold">What would you like to accomplish?</h2>
              <p className="mt-1 text-xs text-[var(--content-secondary)]">Describe the outcome. PocketPilot will create a mission you can review before dispatch.</p>
            </div>
            {!status?.providers.length && (
              <button type="button" onClick={() => setActiveTab('connections')} className="min-h-9 shrink-0 rounded-lg border border-[var(--border-subtle)] px-3 text-xs font-semibold hover:border-[var(--brand)] focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-[var(--focus-ring)]">
                Set up an agent
              </button>
            )}
          </div>
          <textarea
            aria-label="Mission goal"
            value={goal}
            onChange={(event) => setGoal(event.target.value)}
            placeholder="For example, add password reset to the account settings flow and verify it with tests."
            rows={3}
            className="mt-4 w-full resize-y rounded-lg border border-[var(--border-subtle)] bg-[var(--surface-base)] px-3 py-3 text-sm outline-none placeholder:text-[var(--content-secondary)] focus-visible:ring-2 focus-visible:ring-[var(--focus-ring)]"
          />
          <div className="mt-3 flex flex-col gap-3 border-t border-[var(--border-subtle)] pt-3 sm:flex-row sm:items-center">
            {workspaces.length > 0 ? (
              <label className="flex min-w-0 flex-1 items-center gap-2 text-xs text-[var(--content-secondary)]">
                <span className="shrink-0">Project</span>
                <select aria-label="Mission project" value={workspacePath} onChange={(event) => setWorkspacePath(event.target.value)} className="min-h-10 min-w-0 flex-1 rounded-md border border-[var(--border-subtle)] bg-[var(--surface-base)] px-2 text-[var(--content-primary)] outline-none focus-visible:ring-2 focus-visible:ring-[var(--focus-ring)]">
                  {workspaces.map((workspace) => <option key={workspace.id} value={workspace.rootPath}>{workspace.name}</option>)}
                </select>
              </label>
            ) : (
              <div className="min-w-0 flex-1 text-xs text-[var(--content-secondary)]">
                <p className="font-medium text-[var(--content-primary)]">Choose a project folder to begin.</p>
                <p className="mt-1">Open Mission Control to select a workspace and create your first mission.</p>
              </div>
            )}
            <label className="flex min-h-10 items-center gap-2 text-xs text-[var(--content-secondary)]">
              <span>Run mode</span>
              <select aria-label="Mission run mode" value={mode} onChange={(event) => setMode(event.target.value as 'Auto' | 'Manual')} className="min-h-10 rounded-md border border-[var(--border-subtle)] bg-[var(--surface-base)] px-2 text-[var(--content-primary)] outline-none focus-visible:ring-2 focus-visible:ring-[var(--focus-ring)]">
                <option value="Auto">Auto schedule</option>
                <option value="Manual">Manual start</option>
              </select>
            </label>
            <button type="button" disabled={!connected || !goal.trim() || !workspacePath || creating || !status?.providers.length} onClick={() => void createMission()} className="min-h-10 rounded-lg bg-[var(--brand)] px-5 text-sm font-semibold text-white transition hover:brightness-110 focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-[var(--focus-ring)] disabled:cursor-not-allowed disabled:opacity-50">
              {creating ? 'Creating…' : 'Create mission'}
            </button>
          </div>
          {!connected && <p role="status" className="mt-3 text-xs text-[var(--content-secondary)]">Connecting to the local runtime…</p>}
          {connected && !status?.providers.length && <p role="status" className="mt-3 text-xs text-[var(--content-secondary)]">No agent provider is available yet. Set up a provider to create missions.</p>}
          {notice && <p role={notice.kind === 'error' ? 'alert' : 'status'} className={`mt-3 text-xs ${notice.kind === 'error' ? 'text-rose-300' : 'text-emerald-300'}`}>{notice.text}</p>}
        </section>

        {pendingDecisions.length > 0 && (
          <button
            type="button"
            onClick={() => setActiveTab('inbox')}
            className="mt-8 flex w-full items-center justify-between gap-4 rounded-xl border border-amber-400/30 bg-amber-400/10 px-4 py-3 text-left transition hover:border-amber-400/50 focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-[var(--focus-ring)]"
          >
            <span className="min-w-0">
              <span className="block text-sm font-semibold">Needs your attention</span>
              <span className="mt-0.5 block truncate text-xs text-[var(--content-secondary)]">
                {pendingDecisions.length} pending {pendingDecisions.length === 1 ? 'approval or question' : 'approvals or questions'}
              </span>
            </span>
            <span aria-hidden="true" className="shrink-0 text-lg text-amber-300">→</span>
          </button>
        )}

        <div className="mt-9 grid gap-8 lg:grid-cols-[minmax(0,1.55fr)_minmax(250px,0.85fr)]">
          <section aria-labelledby="recent-sessions-heading">
            <div className="mb-3 flex items-center justify-between gap-3">
              <h2 id="recent-sessions-heading" className="text-sm font-semibold">Recent sessions</h2>
              {sessions.length > 5 && <span className="text-xs text-[var(--content-secondary)]">Showing 5 of {sessions.length}</span>}
            </div>
            {recentSessions.length === 0 ? (
              <div className="rounded-xl border border-dashed border-[var(--border-subtle)] px-5 py-8 text-center">
                <p className="text-sm font-medium">Your workspace starts here</p>
                <p className="mt-1 text-xs text-[var(--content-secondary)]">Start a mission to create your first session.</p>
              </div>
            ) : (
              <ul className="divide-y divide-[var(--border-subtle)] overflow-hidden rounded-xl border border-[var(--border-subtle)] bg-[var(--surface-raised)]">
                {recentSessions.map((session) => (
                  <li key={session.id}>
                    <button
                      type="button"
                      onClick={() => openSession(session.id)}
                      className="flex min-h-[68px] w-full items-center gap-3 px-4 py-3 text-left transition hover:bg-[var(--surface-overlay)] focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-inset focus-visible:ring-[var(--focus-ring)]"
                    >
                      <span aria-hidden="true" className="flex h-9 w-9 shrink-0 items-center justify-center rounded-lg border border-[var(--border-subtle)] bg-[var(--surface-overlay)] text-xs font-semibold text-[var(--brand)]">
                        {session.provider.slice(0, 1).toUpperCase()}
                      </span>
                      <span className="min-w-0 flex-1">
                        <span className="block truncate text-sm font-medium">{session.title || 'Untitled session'}</span>
                        <span className="mt-0.5 block truncate text-xs text-[var(--content-secondary)]">
                          {workspaceName(session.workspaceId) ?? session.cwd} · {session.provider}
                        </span>
                      </span>
                      <span className="shrink-0 text-[11px] text-[var(--content-secondary)]">{formatRecentDate(session.updatedAt)}</span>
                    </button>
                  </li>
                ))}
              </ul>
            )}
          </section>

          <section aria-labelledby="projects-heading">
            <div className="mb-3 flex items-center justify-between gap-3">
              <h2 id="projects-heading" className="text-sm font-semibold">Projects</h2>
              <span className="text-xs text-[var(--content-secondary)]">{workspaces.length}</span>
            </div>
            {recentWorkspaces.length === 0 ? (
              <div className="rounded-xl border border-dashed border-[var(--border-subtle)] px-4 py-6 text-center text-xs text-[var(--content-secondary)]">
                Projects appear here when you start a mission in a folder.
              </div>
            ) : (
              <ul className="space-y-2">
                {recentWorkspaces.map((workspace) => {
                  const projectSessions = sessions.filter((session) => session.workspaceId === workspace.id);
                  return (
                    <li key={workspace.id}>
                      <button
                        type="button"
                        onClick={() => openNewTaskModal(workspace.rootPath)}
                        className="flex min-h-[64px] w-full items-center gap-3 rounded-xl border border-[var(--border-subtle)] bg-[var(--surface-raised)] px-3 py-3 text-left transition hover:border-[var(--brand)] focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-[var(--focus-ring)]"
                      >
                        <span aria-hidden="true" className="flex h-9 w-9 shrink-0 items-center justify-center rounded-lg bg-[var(--surface-overlay)] text-[var(--content-secondary)]">⌘</span>
                        <span className="min-w-0 flex-1">
                          <span className="block truncate text-sm font-medium">{workspace.name}</span>
                          <span className="mt-0.5 block truncate text-[11px] text-[var(--content-secondary)]">{workspace.rootPath}</span>
                        </span>
                        <span className="shrink-0 text-[11px] text-[var(--content-secondary)]">{projectSessions.length} {projectSessions.length === 1 ? 'session' : 'sessions'}</span>
                      </button>
                    </li>
                  );
                })}
              </ul>
            )}
          </section>
        </div>
      </div>
    </section>
  );
}
