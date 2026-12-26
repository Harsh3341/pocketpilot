import { useCallback, useEffect, useState } from 'react';
import { useRuntimeStore } from '../store/useRuntimeStore';

type Mission = {
  id: string;
  workspacePath: string;
  goal: string;
  status: string;
  mode: string;
  createdAt: string;
  updatedAt: string;
  tasks: { id: string; name: string; role: string; status: string; summary?: string | null; attempts: { number: number; provider: string; status: string; sessionId?: string | null; worktreePath?: string | null; failure?: string | null }[] }[];
};

export function MissionsPane() {
  const workspaces = useRuntimeStore((state) => state.workspaces);
  const sessions = useRuntimeStore((state) => state.sessions);
  const activeSessionId = useRuntimeStore((state) => state.activeSessionId);
  const connected = useRuntimeStore((state) => state.connected);
  const [missions, setMissions] = useState<Mission[]>([]);
  const [workspacePath, setWorkspacePath] = useState('');
  const [goal, setGoal] = useState('');
  const [mode, setMode] = useState<'Auto' | 'Manual'>('Auto');
  const [busy, setBusy] = useState(false);
  const [missionActionId, setMissionActionId] = useState<string | null>(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);
  const [success, setSuccess] = useState<string | null>(null);
  const [diffByMission, setDiffByMission] = useState<Record<string, string>>({});
  const activeSession = sessions.find((session) => session.id === activeSessionId);

  useEffect(() => {
    if (!workspacePath && workspaces[0]) setWorkspacePath(workspaces[0].rootPath);
  }, [workspacePath, workspaces]);

  const refresh = useCallback(async () => {
    if (!window.pocketpilot) { setLoading(false); setError('PocketPilot runtime is unavailable.'); return; }
    try {
      const data = await window.pocketpilot.call<Mission[]>('missions.list', {});
      setMissions(data);
      setError(null);
    } catch (err) {
      setError(err instanceof Error ? err.message : String(err));
    } finally {
      setLoading(false);
    }
  }, []);

  useEffect(() => { void refresh(); }, [refresh]);
  useEffect(() => { if (connected) void refresh(); }, [connected, refresh]);
  useEffect(() => {
    if (!missions.some((mission) => mission.tasks.some((task) => task.status === 'Running'))) return;
    const timer = window.setInterval(() => { void refresh(); }, 1500);
    return () => window.clearInterval(timer);
  }, [missions, refresh]);

  const createMission = async () => {
    if (!goal.trim() || !workspacePath || !window.pocketpilot) return;
    setBusy(true);
    try {
      const mission = await window.pocketpilot.call<Mission>('missions.create', {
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
      setGoal('');
      await refresh();
    } catch (err) {
      setError(err instanceof Error ? err.message : String(err));
    } finally {
      setBusy(false);
    }
  };

  const wrapActiveSession = async () => {
    if (!activeSession || !window.pocketpilot) return;
    const sessionGoal = goal.trim() || activeSession.title.trim();
    if (!sessionGoal) {
      setError('Enter a mission goal before wrapping this session.');
      return;
    }
    setBusy(true);
    setError(null);
    setSuccess(null);
    try {
      const mission = await window.pocketpilot.call<Mission>('missions.wrapSession', {
        sessionId: activeSession.id,
        workspacePath: activeSession.cwd,
        goal: sessionGoal,
        mode,
      });
      setGoal('');
      await refresh();
      setSuccess(`Wrapped “${activeSession.title}” into mission “${mission.goal}”. The existing session and turn history are preserved.`);
    } catch (err) {
      setError(err instanceof Error ? err.message : String(err));
    } finally {
      setBusy(false);
    }
  };

  const setMissionPaused = async (mission: Mission, paused: boolean) => {
    if (missionActionId || !window.pocketpilot) return;
    setMissionActionId(mission.id);
    setError(null);
    try {
      await window.pocketpilot.call(paused ? 'missions.pause' : 'missions.resume', { missionId: mission.id });
      await refresh();
    } catch (err) {
      setError(err instanceof Error ? err.message : String(err));
    } finally {
      setMissionActionId(null);
    }
  };

  return (
    <section className="h-full overflow-auto bg-[var(--surface-base)] p-6 text-[var(--content-primary)]">
      <div className="mx-auto max-w-4xl">
        <p className="text-xs font-semibold uppercase tracking-[0.16em] text-[var(--content-secondary)]">Mission control</p>
        <h1 className="mt-2 text-2xl font-semibold">What should PocketPilot work on?</h1>
        <div className="mt-6 rounded-xl border border-[var(--border-subtle)] bg-[var(--surface-raised)] p-4">
          <textarea aria-label="Mission goal" value={goal} onChange={(event) => setGoal(event.target.value)}
            placeholder="Describe a feature, bug or investigation…" rows={3}
            className="w-full resize-y bg-transparent text-sm outline-none placeholder:text-[var(--content-secondary)]" />
          <div className="mt-3 flex flex-wrap items-center justify-between gap-3 border-t border-[var(--border-subtle)] pt-3">
            <select aria-label="Mission workspace" value={workspacePath} onChange={(event) => setWorkspacePath(event.target.value)}
              className="max-w-full bg-transparent text-xs text-[var(--content-secondary)] outline-none">
              {workspaces.map((workspace) => <option key={workspace.id} value={workspace.rootPath}>{workspace.name}</option>)}
            </select>
            <select aria-label="Mission execution mode" value={mode} onChange={(event) => setMode(event.target.value as 'Auto' | 'Manual')}
              className="bg-transparent text-xs text-[var(--content-secondary)] outline-none">
              <option value="Auto">Auto schedule</option>
              <option value="Manual">Manual task starts</option>
            </select>
            <button disabled={busy || !goal.trim() || !workspacePath} onClick={() => void createMission()}
              className="rounded-md bg-[var(--brand)] px-4 py-2 text-xs font-semibold text-white disabled:opacity-50">
              {busy ? 'Creating…' : 'Create mission'}
            </button>
          </div>
        </div>
        <div className="mt-3 flex flex-wrap items-center justify-between gap-3 rounded-xl border border-[var(--border-subtle)] bg-[var(--surface-raised)] px-4 py-3">
          <div className="min-w-0">
            <p className="text-xs font-medium">Wrap active session into a mission</p>
            <p className="mt-1 truncate text-[11px] text-[var(--content-secondary)]">
              {activeSession ? `${activeSession.title} · ${activeSession.cwd}` : 'Select or open a session in Chat first.'}
            </p>
          </div>
          <button disabled={busy || !activeSession || !connected} onClick={() => void wrapActiveSession()}
            className="rounded-md border border-[var(--border-subtle)] px-3 py-2 text-xs font-semibold hover:border-[var(--brand)] disabled:opacity-50">
            {busy ? 'Wrapping…' : 'Wrap active session'}
          </button>
        </div>
        {error && <p role="alert" className="mt-3 text-xs text-rose-400">{error}</p>}
        {success && <p role="status" className="mt-3 text-xs text-emerald-400">{success}</p>}
        {!connected && <p role="status" className="mt-3 text-xs text-amber-300">Runtime disconnected. Missions will refresh after it reconnects.</p>}
        {workspaces.length === 0 && <p role="status" className="mt-3 text-xs text-amber-300">Open a project before creating a mission.</p>}
        <div className="mt-8 flex items-center justify-between">
          <h2 className="text-sm font-semibold">Recent missions</h2>
          <button onClick={() => void refresh()} className="text-xs text-[var(--content-secondary)] hover:text-[var(--content-primary)]">Refresh</button>
        </div>
        {loading ? <p role="status" className="mt-3 text-xs text-[var(--content-secondary)]">Loading missions…</p> : missions.length === 0 ? (
          <div className="mt-3 rounded-xl border border-dashed border-[var(--border-subtle)] p-8 text-center text-xs text-[var(--content-secondary)]">
            Your missions will appear here. Start with a small goal to try the workflow.
          </div>
        ) : <ul className="mt-3 space-y-2">{missions.map((mission) => (
          <li key={mission.id} className="rounded-lg border border-[var(--border-subtle)] bg-[var(--surface-raised)] p-4">
            <div className="flex items-start justify-between gap-3">
              <p className="text-sm font-medium">{mission.goal}</p>
              <div className="flex shrink-0 items-center gap-2">
                <span className="rounded-full border border-[var(--border-subtle)] px-2 py-1 text-[10px] text-[var(--content-secondary)]">{mission.status}</span>
                {mission.status === 'Running' && <button disabled={missionActionId !== null} onClick={() => void setMissionPaused(mission, true)}
                  className="rounded border border-[var(--border-subtle)] px-2 py-1 text-[10px] hover:border-[var(--brand)] disabled:opacity-50">
                  {missionActionId === mission.id ? 'Pausing…' : 'Pause'}
                </button>}
                {mission.status === 'Paused' && <button disabled={missionActionId !== null} onClick={() => void setMissionPaused(mission, false)}
                  className="rounded border border-[var(--border-subtle)] px-2 py-1 text-[10px] hover:border-[var(--brand)] disabled:opacity-50">
                  {missionActionId === mission.id ? 'Resuming…' : 'Resume'}
                </button>}
              </div>
            </div>
            <p className="mt-2 truncate text-[11px] text-[var(--content-secondary)]">{mission.workspacePath}</p>
            {mission.tasks.length > 0 && <ul className="mt-3 space-y-1 border-t border-[var(--border-subtle)] pt-3">
              {mission.tasks.map((task) => <li key={task.id} className="flex items-center gap-2 text-xs">
                <span aria-hidden="true" className={task.status === 'Completed' ? 'text-emerald-400' : 'text-[var(--content-secondary)]'}>
                  {task.status === 'Completed' ? '✓' : '○'}
                </span>
                <span className="min-w-0 flex-1 truncate">{task.name}</span>
                <span className="text-[10px] text-[var(--content-secondary)]">{task.role} · {task.status}</span>
                {(task.status === 'Pending' || task.status === 'Failed' || task.status === 'Cancelled') && <button onClick={async () => {
                  try {
                    if (!window.pocketpilot) throw new Error('PocketPilot runtime is unavailable.');
                    await window.pocketpilot.call('missions.tasks.start', { missionId: mission.id, taskId: task.id, useWorktree: true });
                    await refresh();
                  } catch (err) { setError(err instanceof Error ? err.message : String(err)); }
                }} className="rounded border border-[var(--border-subtle)] px-2 py-1 text-[10px] hover:border-[var(--brand)]">Start</button>}
                {task.status === 'Running' && <button onClick={async () => {
                  try {
                    if (!window.pocketpilot) throw new Error('PocketPilot runtime is unavailable.');
                    await window.pocketpilot.call('missions.tasks.cancel', { missionId: mission.id, taskId: task.id });
                    await refresh();
                  } catch (err) { setError(err instanceof Error ? err.message : String(err)); }
                }} className="rounded border border-rose-500/40 px-2 py-1 text-[10px] text-rose-300 hover:bg-rose-500/10">Stop</button>}
                {task.attempts.length > 0 && <span className="text-[10px] text-[var(--content-secondary)]">Attempt {task.attempts.at(-1)?.number} · {task.attempts.at(-1)?.provider}</span>}
              </li>)}
            </ul>}
            {mission.tasks.some((task) => task.attempts.length > 0) && <ol aria-label={`Activity for ${mission.goal}`} className="mt-3 space-y-1 border-t border-[var(--border-subtle)] pt-3">
              {mission.tasks.flatMap((task) => task.attempts.map((attempt) => <li key={attempt.number + task.id} className="text-[10px] text-[var(--content-secondary)]">
                {task.name} · Attempt {attempt.number} · {attempt.provider} · {attempt.status}{attempt.failure ? ` · ${attempt.failure}` : ''}
              </li>))}
            </ol>}
            {mission.tasks.some((task) => task.attempts.some((attempt) => attempt.worktreePath)) && <button onClick={async () => {
              try {
                if (!window.pocketpilot) throw new Error('PocketPilot runtime is unavailable.');
                const diff = await window.pocketpilot.call<string>('missions.diff', { missionId: mission.id });
                setDiffByMission((current) => ({ ...current, [mission.id]: diff }));
              } catch (err) { setError(err instanceof Error ? err.message : String(err)); }
            }} className="mt-3 rounded border border-[var(--border-subtle)] px-2.5 py-1.5 text-xs hover:border-[var(--brand)]">Inspect changes</button>}
            {diffByMission[mission.id] && <pre className="mt-2 max-h-72 overflow-auto rounded-md bg-[var(--surface-base)] p-3 text-[10px] leading-relaxed text-[var(--content-secondary)]">{diffByMission[mission.id]}</pre>}
          </li>
        ))}</ul>}
      </div>
    </section>
  );
}
