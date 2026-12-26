import { useMemo } from 'react';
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
  const pendingDecisions = useRuntimeStore((state) => state.pendingDecisions);
  const selectSession = useRuntimeStore((state) => state.selectSession);
  const setActiveTab = useRuntimeStore((state) => state.setActiveTab);
  const openNewTaskModal = useRuntimeStore((state) => state.openNewTaskModal);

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
