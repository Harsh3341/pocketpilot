import { useMemo, useState } from 'react';

type BoardMission = {
  id: string;
  goal: string;
  workspacePath: string;
  status: string;
  tasks: readonly { status: string }[];
};

const columns = ['Ready', 'Running', 'Needs attention', 'Completed'] as const;
type Column = typeof columns[number];

function columnFor(status: string): Column {
  if (status === 'Running') return 'Running';
  if (status === 'Completed') return 'Completed';
  if (['Paused', 'Failed', 'Cancelled', 'Blocked'].includes(status)) return 'Needs attention';
  return 'Ready';
}

/** A workspace-wide overview of the missions already loaded by Mission control. */
export function MissionBoard({ missions }: { missions: readonly BoardMission[] }) {
  const [workspace, setWorkspace] = useState('');
  const [query, setQuery] = useState('');
  const [open, setOpen] = useState(false);
  const workspaces = useMemo(() => [...new Set(missions.map((mission) => mission.workspacePath))].sort(), [missions]);
  const visible = useMemo(() => missions.filter((mission) =>
    (!workspace || mission.workspacePath === workspace) &&
    (!query.trim() || `${mission.goal} ${mission.workspacePath} ${mission.status}`.toLowerCase().includes(query.trim().toLowerCase()))
  ), [missions, workspace, query]);

  const focusMission = (id: string) => {
    const card = document.getElementById(`mission-card-${id}`);
    if (!card) return;
    const group = card.closest('details');
    if (group) group.open = true;
    card.scrollIntoView({ block: 'start' });
    card.focus({ preventScroll: true });
  };

  if (!missions.length) return null;
  return <section className="mt-6 rounded-xl border border-[var(--border-subtle)] bg-[var(--surface-raised)]">
    <button type="button" aria-expanded={open} aria-controls="mission-board-content" onClick={() => setOpen(!open)}
      className="flex w-full items-center justify-between gap-2 px-4 py-3 text-left text-sm font-semibold focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-[var(--focus-ring)]">
      Cross-mission board <span className="text-xs font-normal text-[var(--content-secondary)]">{open ? 'Collapse' : 'Expand'} · {missions.length} missions</span>
    </button>
    {open && <div id="mission-board-content" className="space-y-3 border-t border-[var(--border-subtle)] p-3">
      <div className="flex flex-wrap gap-2">
        <input aria-label="Filter mission board" value={query} onChange={(event) => setQuery(event.target.value)} placeholder="Search missions"
          className="min-w-0 flex-1 rounded border border-[var(--border-subtle)] bg-[var(--surface-base)] px-2 py-1.5 text-xs" />
        <select aria-label="Filter board by workspace" value={workspace} onChange={(event) => setWorkspace(event.target.value)}
          className="max-w-full rounded border border-[var(--border-subtle)] bg-[var(--surface-base)] px-2 py-1.5 text-xs">
          <option value="">All workspaces</option>
          {workspaces.map((path) => <option key={path} value={path}>{path}</option>)}
        </select>
      </div>
      {!visible.length && <p role="status" className="text-xs text-[var(--content-secondary)]">No missions match these filters.</p>}
      <div className="grid gap-2 sm:grid-cols-2 xl:grid-cols-4">
        {columns.map((column) => {
          const items = visible.filter((mission) => columnFor(mission.status) === column);
          return <div key={column} className="min-w-0 space-y-2 rounded-lg border border-[var(--border-subtle)] bg-[var(--surface-base)] p-2">
            <h3 className="text-xs font-semibold">{column} <span className="text-[var(--content-secondary)]">({items.length})</span></h3>
            {items.map((mission) => <button key={mission.id} type="button" onClick={() => focusMission(mission.id)}
              className="block w-full rounded border border-[var(--border-subtle)] p-2 text-left text-xs hover:border-[var(--brand)] focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-[var(--focus-ring)]">
              <span className="block break-words font-medium">{mission.goal}</span>
              <span className="mt-1 block truncate text-[var(--content-secondary)]" title={mission.workspacePath}>{mission.workspacePath}</span>
              <span className="mt-1 block text-[var(--content-secondary)]">{mission.status} · {mission.tasks.filter((task) => task.status === 'Completed').length}/{mission.tasks.length} tasks</span>
            </button>)}
          </div>;
        })}
      </div>
    </div>}
  </section>;
}
