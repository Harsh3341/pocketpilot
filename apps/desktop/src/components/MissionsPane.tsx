import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { useRuntimeStore } from '../store/useRuntimeStore';
import { ChatPane } from './ChatPane';
import { PlanPane } from './PlanPane';
import { ReviewPane } from './ReviewPane';
import { MissionPlanPreview } from './MissionPlanPreview';
import { MissionHistory } from './MissionHistory';
import { MissionBoard } from './MissionBoard';
import { MissionExecutionModeSelect, MissionPlanApproval, type MissionExecutionMode } from './MissionExecutionControls';
import { MissionContextPanel } from './MissionContextPanel';
import type { CrossAgentReviewResultDto } from '../types';

type MissionPage = 'Overview' | 'Plan' | 'Changes' | 'Review';

type Mission = {
  id: string;
  sourceSessionId?: string | null;
  error?: string | null;
  workspacePath: string;
  goal: string;
  status: string;
  mode: string;
  planFingerprint?: string | null;
  maxConcurrency: number;
  createdAt: string;
  updatedAt: string;
  baseCommit?: string | null;
  baselineChanges?: { path: string; status: string; additions: number; deletions: number; isStaged?: boolean }[];
  baselineCapturedAt?: string | null;
  currentCandidate?: MissionCandidate | null;
  integrationCandidate?: { workingDirectory?: string | null; status: string; createdAt: string; files: { path: string; status: string }[]; error?: string | null } | null;
  verificationChecks?: VerificationCheck[];
  events: MissionEvent[];
  tasks: {
    id: string;
    name: string;
    role: string;
    status: string;
    dependsOn?: string[];
    writeScope?: string[];
    requiredChecks?: string[];
    summary?: string | null;
    attempts: { number: number; usage?: { inputTokens: number; outputTokens: number } | null; provider: string; status: string; startedAt?: string; completedAt?: string | null; sessionId?: string | null; worktreePath?: string | null; failure?: string | null; changedFiles?: { path: string; status: string; additions?: number | null; deletions?: number | null }[] }[];
  }[];
};

type MissionCandidate = {
  candidateId: string;
  executionTarget: string;
  workingDirectory: string;
  commit?: string | null;
  diffHash: string;
  capturedAt: string;
};

type VerificationCheck = {
  id: string;
  candidateId: string;
  command: string;
  workingDirectory: string;
  status: 'Passed' | 'Failed' | 'Skipped' | 'Unrun';
  exitCode?: number | null;
  startedAt?: string | null;
  completedAt?: string | null;
  recordedAt: string;
  sanitizedOutput?: string | null;
};

type MissionEvent = {
  sequence: number;
  kind: string;
  status: string;
  message: string;
  createdAt: string;
  taskId?: string | null;
};

type MissionEventBatch = {
  events: MissionEvent[];
  latestSequence: number;
  requiresSnapshot: boolean;
};

type ScopeConflict = { firstTaskId: string; secondTaskId: string; paths: string[] };

function getScopeConflicts(tasks: Mission['tasks']): ScopeConflict[] {
  const byId = new Map(tasks.map((task) => [task.id, task]));
  const ancestors = new Map<string, Set<string>>();
  for (const task of tasks) {
    const reachable = new Set<string>();
    const visit = (id: string) => {
      const parent = byId.get(id);
      if (!parent) return;
      for (const dependency of parent.dependsOn ?? []) {
        if (reachable.has(dependency)) continue;
        reachable.add(dependency);
        visit(dependency);
      }
    };
    visit(task.id);
    ancestors.set(task.id, reachable);
  }

  const normalize = (path: string) => {
    const segments: string[] = [];
    for (const segment of path.trim().replaceAll('\\', '/').split('/')) {
      if (!segment || segment === '.') continue;
      if (segment === '..') segments.pop();
      else segments.push(segment);
    }
    return segments.join('/');
  };
  const overlaps = (first: string, second: string) => {
    const left = first.toLocaleLowerCase();
    const right = second.toLocaleLowerCase();
    return left === right || left.startsWith(`${right}/`) || right.startsWith(`${left}/`);
  };
  const conflicts: ScopeConflict[] = [];
  for (let firstIndex = 0; firstIndex < tasks.length; firstIndex += 1) {
    const first = tasks[firstIndex];
    for (let secondIndex = firstIndex + 1; secondIndex < tasks.length; secondIndex += 1) {
      const second = tasks[secondIndex];
      if (ancestors.get(first.id)?.has(second.id) || ancestors.get(second.id)?.has(first.id)) continue;
      const paths = [...new Set((first.writeScope ?? []).flatMap((firstPath) => (second.writeScope ?? [])
        .map((secondPath) => ({ first: normalize(firstPath), second: normalize(secondPath) }))
        .filter(({ first: left, second: right }) => left && right && overlaps(left, right))
        .map(({ first: left, second: right }) => left.length >= right.length ? left : right)))];
      if (paths.length) conflicts.push({ firstTaskId: first.id, secondTaskId: second.id, paths });
    }
  }
  return conflicts;
}

function formatEventTime(value: string) {
  const date = new Date(value);
  return Number.isNaN(date.getTime()) ? value : date.toLocaleString();
}

function formatElapsed(startedAt?: string, completedAt?: string | null): string {
  if (!startedAt) return 'Not started';
  const started = Date.parse(startedAt);
  const ended = completedAt ? Date.parse(completedAt) : Date.now();
  if (Number.isNaN(started) || Number.isNaN(ended) || ended < started) return 'Unknown duration';
  const totalSeconds = Math.floor((ended - started) / 1000);
  const minutes = Math.floor(totalSeconds / 60);
  const seconds = totalSeconds % 60;
  return `${minutes}m ${seconds}s${completedAt ? '' : ' · running'}`;
}

export function MissionsPane({ focusMission = null }: { focusMission?: { id: string; request: number } | null }) {
  const handledMissionFocus = useRef<{ id: string; request: number } | null>(null);
  const selectSession = useRuntimeStore((state) => state.selectSession);
  const missionPlannerEnabled = useRuntimeStore((state) => state.status?.missionPlannerEnabled === true);
  const setActiveTab = useRuntimeStore((state) => state.setActiveTab);
  const [pageByMission, setPageByMission] = useState<Record<string, MissionPage>>({});
  const [embeddedSessionByMission, setEmbeddedSessionByMission] = useState<Record<string, string>>({});
  const workspaces = useRuntimeStore((state) => state.workspaces);
  const sessions = useRuntimeStore((state) => state.sessions);
  const activeSessionId = useRuntimeStore((state) => state.activeSessionId);
  const connected = useRuntimeStore((state) => state.connected);
  const runtimeStatus = useRuntimeStore((state) => state.status);
  const [missions, setMissions] = useState<Mission[]>([]);
  const missionEventCursors = useRef<Record<string, number>>({});
  const missionEventHistory = useRef<Record<string, MissionEvent[]>>({});
  const [workspacePath, setWorkspacePath] = useState('');
  const [goal, setGoal] = useState('');
  const [mode, setMode] = useState<MissionExecutionMode>('Auto');
  const [maxConcurrency, setMaxConcurrency] = useState(1);
  const [busy, setBusy] = useState(false);
  const [missionActionId, setMissionActionId] = useState<string | null>(null);
  const [verificationSavingId, setVerificationSavingId] = useState<string | null>(null);
  const [runningVerification, setRunningVerification] = useState<{ missionId: string; command: string; operationId: string } | null>(null);
  const [integrationSavingId, setIntegrationSavingId] = useState<string | null>(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);
  const [success, setSuccess] = useState<string | null>(null);
  const [diffByMission, setDiffByMission] = useState<Record<string, string>>({});
  const [executionChoiceByMission, setExecutionChoiceByMission] = useState<Record<string, 'worktree' | 'main'>>({});
  const [providerOverrideByTask, setProviderOverrideByTask] = useState<Record<string, string>>({});
  const [reviewPages, setReviewPages] = useState<Record<string, number>>({});
  const [selectedTaskByMission, setSelectedTaskByMission] = useState<Record<string, string>>({});
  const [verificationDraftByMission, setVerificationDraftByMission] = useState<Record<string, { command: string; status: VerificationCheck['status']; exitCode: string; output: string }>>({});
  const [taskDraftByMission, setTaskDraftByMission] = useState<Record<string, { name: string; role: string; dependsOn: string[]; writeScope: string; requiredChecks: string }>>({});
  const [initialTaskWriteScope, setInitialTaskWriteScope] = useState('');
  const activeSession = sessions.find((session) => session.id === activeSessionId);
  const missionGroups = useMemo(() => {
    const groups = new Map<string, { path: string; label: string; missions: Mission[] }>();
    for (const mission of missions) {
      const path = mission.workspacePath;
      const workspace = workspaces.find((item) => item.rootPath === path);
      const folderName = path.split(/[\\/]/).filter(Boolean).at(-1);
      const label = workspace?.name || folderName || path;
      const group = groups.get(path);
      if (group) group.missions.push(mission);
      else groups.set(path, { path, label, missions: [mission] });
    }
    return [...groups.values()];
  }, [missions, workspaces]);

  const getExecutionChoice = (mission: Mission): 'worktree' | 'main' => {
    const attempts = mission.tasks.flatMap((task) => task.attempts);
    if (attempts.some((attempt) => attempt.worktreePath)) return 'worktree';
    if (attempts.some((attempt) => attempt.sessionId && !attempt.worktreePath)) return 'main';
    return executionChoiceByMission[mission.id] ?? (mission.baselineCapturedAt && !mission.baseCommit ? 'main' : 'worktree');
  };

  const isExecutionChoiceLocked = (mission: Mission) => mission.tasks.some((task) => task.attempts.some((attempt) =>
    Boolean(attempt.worktreePath) || Boolean(attempt.sessionId && !attempt.worktreePath)));

  const getTaskBlockers = (mission: Mission, task: Mission['tasks'][number]) => (task.dependsOn ?? [])
    .map((dependencyId) => mission.tasks.find((candidate) => candidate.id === dependencyId))
    .filter((dependency): dependency is Mission['tasks'][number] => Boolean(dependency && dependency.status !== 'Completed'));

  const getSelectedTask = (mission: Mission) => mission.tasks.find((task) => task.id === selectedTaskByMission[mission.id]) ?? mission.tasks[0];

  useEffect(() => {
    if (!workspacePath && workspaces[0]) setWorkspacePath(workspaces[0].rootPath);
  }, [workspacePath, workspaces]);

  const refresh = useCallback(async () => {
    const runtimeBridge = window.pocketpilot;
    if (!runtimeBridge) { setLoading(false); setError('PocketPilot runtime is unavailable.'); return; }
    try {
      const data = await runtimeBridge.call<Mission[]>('missions.list', {});
      const synchronized = await Promise.all(data.map(async (mission) => {
        const afterSequence = missionEventCursors.current[mission.id] ?? 0;
        const batch = await runtimeBridge.call<MissionEventBatch>('missions.events', { missionId: mission.id, afterSequence });
        if (batch.requiresSnapshot) {
          const snapshot = await runtimeBridge.call<Mission | null>('missions.get', { missionId: mission.id });
          if (!snapshot) return null;
          missionEventHistory.current[mission.id] = snapshot.events ?? [];
          missionEventCursors.current[mission.id] = snapshot.events?.at(-1)?.sequence ?? 0;
          return snapshot;
        }

        const known = missionEventHistory.current[mission.id] ?? [];
        const unseen = batch.events.filter((event) => event.sequence > afterSequence);
        const bySequence = new Map([...known, ...unseen].map((event) => [event.sequence, event]));
        const events = [...bySequence.values()].sort((left, right) => left.sequence - right.sequence);
        missionEventHistory.current[mission.id] = events;
        missionEventCursors.current[mission.id] = Math.max(afterSequence, batch.latestSequence);
        return { ...mission, events };
      }));
      setMissions(synchronized.filter((mission): mission is Mission => mission !== null));
      setError(null);
    } catch (err) {
      setError(err instanceof Error ? err.message : String(err));
    } finally {
      setLoading(false);
    }
  }, []);

  useEffect(() => { void refresh(); }, [refresh]);
  useEffect(() => {
    if (!focusMission || handledMissionFocus.current === focusMission || !missions.some((mission) => mission.id === focusMission.id)) return;
    const frame = requestAnimationFrame(() => {
      const card = document.getElementById('mission-card-' + focusMission.id);
      if (!card) return;
      const group = card.closest('details');
      if (group) group.open = true;
      card.scrollIntoView({ block: 'start' });
      card.focus({ preventScroll: true });
      handledMissionFocus.current = focusMission;
    });
    return () => cancelAnimationFrame(frame);
  }, [focusMission, missions]);
  useEffect(() => { if (connected) void refresh(); }, [connected, refresh]);
  useEffect(() => {
    if (!missions.some((mission) => mission.tasks.some((task) => task.status === 'Running'))) return;
    const timer = window.setInterval(() => { void refresh(); }, 1500);
    return () => window.clearInterval(timer);
  }, [missions, refresh]);
  useEffect(() => {
    if (!missions.some((mission) => (mission.verificationChecks?.length ?? 0) > 0)) return;
    const timer = window.setInterval(() => { void refresh(); }, 3000);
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
        maxConcurrency,
        requestId: crypto.randomUUID(),
      });
      await window.pocketpilot.call('missions.tasks.add', {
        missionId: mission.id,
        name: 'Implement request',
        role: 'implementer',
        writeScope: initialTaskWriteScope.split(/\r?\n/).map((path) => path.trim()).filter(Boolean),
        requiredChecks: [],
      });
      setGoal('');
      setInitialTaskWriteScope('');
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
            <MissionExecutionModeSelect value={mode} onChange={setMode} />
            <select aria-label="Maximum parallel tasks" value={maxConcurrency} onChange={(event) => setMaxConcurrency(Number(event.target.value))}
              className="bg-transparent text-xs text-[var(--content-secondary)] outline-none">
              {[1, 2, 3, 4].map((count) => <option key={count} value={count}>{count} parallel task{count === 1 ? '' : 's'}</option>)}
            </select>
            <button disabled={busy || !goal.trim() || !workspacePath} onClick={() => void createMission()}
              className="rounded-md bg-[var(--brand)] px-4 py-2 text-xs font-semibold text-white disabled:opacity-50">
              {busy ? 'Creating…' : 'Create mission'}
            </button>
          </div>
          <label className="mt-3 block border-t border-[var(--border-subtle)] pt-3 text-[10px] text-[var(--content-secondary)]">
            Initial task write scope, one workspace-relative path per line
            <textarea aria-label="Initial task write scope" rows={2} value={initialTaskWriteScope} onChange={(event) => setInitialTaskWriteScope(event.target.value)}
              placeholder="Optional paths, for example src/ and tests/" className="mt-1 w-full resize-y rounded border border-[var(--border-subtle)] bg-[var(--surface-base)] px-2 py-1.5 text-xs text-[var(--content-primary)] focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-[var(--focus-ring)]" />
          </label>
        </div>
        <div className="mt-3 flex flex-wrap items-center justify-between gap-3 rounded-xl border border-[var(--border-subtle)] bg-[var(--surface-raised)] px-4 py-3">
          <div className="min-w-0">
            <p className="text-xs font-medium">Wrap active session into a mission</p>
            <p className="mt-1 truncate text-[11px] text-[var(--content-secondary)]">
              {activeSession ? `${activeSession.title} · ${activeSession.cwd}` : 'Select or open a session in Chat first.'}
            </p>
          </div>
          <button disabled={busy || !activeSession || !connected || (mode !== 'Auto' && mode !== 'Manual')} onClick={() => void wrapActiveSession()}
            className="rounded-md border border-[var(--border-subtle)] px-3 py-2 text-xs font-semibold hover:border-[var(--brand)] disabled:opacity-50">
            {busy ? 'Wrapping…' : 'Wrap active session'}
          </button>
          {(mode === 'Debate' || mode === 'Autopilot') && <p className="w-full text-xs text-[var(--content-secondary)]">Create a new mission to use {mode}.</p>}
        </div>
        {error && <p role="alert" className="mt-3 text-xs text-rose-400">{error}</p>}
        {success && <p role="status" className="mt-3 text-xs text-emerald-400">{success}</p>}
        {!connected && <p role="status" className="mt-3 text-xs text-amber-300">Runtime disconnected. Missions will refresh after it reconnects.</p>}
        {workspaces.length === 0 && <p role="status" className="mt-3 text-xs text-amber-300">Open a project before creating a mission.</p>}
        <MissionBoard missions={missions} />
        <div className="mt-8 flex items-center justify-between">
          <h2 className="text-sm font-semibold">Recent missions</h2>
          <button onClick={() => void refresh()} className="text-xs text-[var(--content-secondary)] hover:text-[var(--content-primary)]">Refresh</button>
        </div>
        {loading ? <p role="status" className="mt-3 text-xs text-[var(--content-secondary)]">Loading missions…</p> : missions.length === 0 ? (
          <div className="mt-3 rounded-xl border border-dashed border-[var(--border-subtle)] p-8 text-center text-xs text-[var(--content-secondary)]">
            Your missions will appear here. Start with a small goal to try the workflow.
          </div>
        ) : <div className="mt-3 space-y-3">{missionGroups.map((group) => (
          <details key={group.path} open className="rounded-xl border border-[var(--border-subtle)] bg-[var(--surface-raised)]">
            <summary className="flex cursor-pointer list-none items-center justify-between gap-3 rounded-xl px-4 py-3 focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-inset focus-visible:ring-[var(--focus-ring)]">
              <span className="min-w-0">
                <span className="block truncate text-xs font-semibold">{group.label}</span>
                <span className="mt-0.5 block truncate text-[10px] text-[var(--content-secondary)]">{group.path}</span>
              </span>
              <span className="shrink-0 rounded-full border border-[var(--border-subtle)] px-2 py-1 text-[10px] text-[var(--content-secondary)]">
                {group.missions.length} {group.missions.length === 1 ? 'mission' : 'missions'}
              </span>
            </summary>
            <ul className="space-y-2 border-t border-[var(--border-subtle)] p-3">{group.missions.map((mission) => (
          <li key={mission.id} id={'mission-card-' + mission.id} tabIndex={-1} className="rounded-lg border border-[var(--border-subtle)] bg-[var(--surface-base)] p-4 focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-[var(--focus-ring)]">
            <div className="flex items-start justify-between gap-3">
              <p className="text-sm font-medium">{mission.goal}</p>
              <div className="flex shrink-0 items-center gap-2">
                <span className="rounded-full border border-[var(--border-subtle)] px-2 py-1 text-[10px] text-[var(--content-secondary)]">{mission.status}</span>
                {mission.status === 'Running' && <button disabled={missionActionId !== null} onClick={() => void setMissionPaused(mission, true)}
                  className="rounded border border-[var(--border-subtle)] px-2 py-1 text-[10px] hover:border-[var(--brand)] disabled:opacity-50">
                  {missionActionId === mission.id ? 'Pausing…' : 'Pause'}
                </button>}
                {mission.status === 'Paused' && (mission.mode !== 'Autopilot' ||
                  (Boolean(mission.planFingerprint) && [...mission.events].reverse().find((event) => event.kind === 'PlanApproved')?.message === mission.planFingerprint)) &&
                  <button disabled={missionActionId !== null} onClick={() => void setMissionPaused(mission, false)}
                  className="rounded border border-[var(--border-subtle)] px-2 py-1 text-[10px] hover:border-[var(--brand)] disabled:opacity-50">
                  {missionActionId === mission.id ? 'Resuming…' : 'Resume'}
                </button>}
              </div>
            </div>
            <p className="mt-2 truncate text-[11px] text-[var(--content-secondary)]">{mission.workspacePath}</p>
            <MissionPlanApproval mission={mission} onChanged={refresh} />
            <nav aria-label="Mission workspace" className="mt-3 flex flex-wrap gap-1 border-b border-[var(--border-subtle)]">
              {(['Overview', 'Plan', 'Changes', 'Review'] as const).map((page) => (
                <button key={page} type="button" aria-current={(pageByMission[mission.id] ?? 'Overview') === page ? 'page' : undefined}
                  onClick={() => setPageByMission((current) => ({ ...current, [mission.id]: page }))}
                  className={`border-b-2 px-3 py-2 text-xs font-medium ${(pageByMission[mission.id] ?? 'Overview') === page ? 'border-[var(--brand)]' : 'border-transparent text-[var(--content-secondary)]'}`}>
                  {page}
                </button>
              ))}
            </nav>
            {(pageByMission[mission.id] ?? 'Overview') === 'Overview' && <section aria-label="Mission overview" className="mt-3 space-y-2 text-xs">
              <p><strong>Current activity</strong> · {mission.tasks.filter((task) => task.status === 'Running').map((task) => task.name).join(', ') || 'No task running'}</p>
              <p><strong>Blocker</strong> · {mission.error || mission.tasks.filter((task) => task.status === 'Failed' || task.status === 'Blocked').map((task) => task.summary || task.name).join(', ') || 'None reported'}</p>
              <p><strong>Next action</strong> · {mission.tasks.some((task) => task.status === 'Running') ? 'Monitor the running task' : mission.tasks.some((task) => task.status === 'Pending' || task.status === 'Failed' || task.status === 'Cancelled') ? 'Open Plan to inspect and start a task' : 'Open Review to inspect the candidate and checks'}</p>
              <button type="button" className="rounded border px-2 py-1" onClick={() => setPageByMission((current) => ({ ...current, [mission.id]: 'Plan' }))}>Open plan</button>
              {mission.sourceSessionId && <button type="button" className="ml-2 rounded border px-2 py-1" onClick={async () => {
                await selectSession(mission.sourceSessionId!);
                setActiveTab('missions');
                setEmbeddedSessionByMission((current) => ({ ...current, [mission.id]: mission.sourceSessionId! }));
              }}>Open conversation</button>}
              {mission.sourceSessionId && activeSessionId === mission.sourceSessionId && embeddedSessionByMission[mission.id] === mission.sourceSessionId &&
                <div className="h-96 overflow-auto rounded border">
                  <p className="p-2 text-[var(--content-secondary)]">Enter queues a follow-up. Ctrl+Enter steers the active turn.</p>
                  <ChatPane />
                </div>}
              <MissionContextPanel key={mission.id} missionId={mission.id} tasks={mission.tasks} />
            </section>}
            {pageByMission[mission.id] === 'Changes' && <div>
            <details className="mt-3 border-t border-[var(--border-subtle)] pt-3">
              <summary className="cursor-pointer text-xs font-medium text-[var(--content-secondary)] focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-[var(--focus-ring)]">
                Workspace baseline <span className="ml-1 text-[10px]">({mission.baselineCapturedAt ? `${mission.baselineChanges?.length ?? 0} pre-existing paths` : 'not captured yet'})</span>
              </summary>
              {mission.baselineCapturedAt ? <div className="mt-2 space-y-2 text-[10px] text-[var(--content-secondary)]">
                <p>These workspace changes were present before mission work began.</p>
                <p>
                  Pinned base commit{' '}
                  {mission.baseCommit ? <code title={mission.baseCommit} className="rounded bg-[var(--surface-overlay)] px-1 py-0.5 font-mono text-[var(--content-primary)]">{mission.baseCommit.slice(0, 12)}</code> : <span>unavailable (no Git commit)</span>}
                  {' · '}Captured <time dateTime={mission.baselineCapturedAt}>{formatEventTime(mission.baselineCapturedAt)}</time>
                </p>
                {(mission.baselineChanges?.length ?? 0) > 0 ? <ul aria-label={`Pre-existing workspace paths for ${mission.goal}`} className="max-h-36 space-y-1 overflow-auto rounded bg-[var(--surface-base)] p-2">
                  {mission.baselineChanges!.map((change) => <li key={`${change.path}:${change.status}`} className="flex min-w-0 items-center gap-2">
                    <span className="shrink-0 rounded border border-[var(--border-subtle)] px-1 py-0.5 font-mono">{change.status}</span>
                    <code className="min-w-0 break-all font-mono">{change.path}</code>
                  </li>)}
                </ul> : <p>No pre-existing changed paths were found.</p>}
              </div> : <p className="mt-2 text-[10px] text-[var(--content-secondary)]">PocketPilot captures the commit and changed paths before the first task starts.</p>}
            </details>
            <button onClick={async () => {
              try {
                if (!window.pocketpilot) throw new Error('PocketPilot runtime is unavailable.');
                const diff = await window.pocketpilot.call<string>('missions.diff', { missionId: mission.id });
                setDiffByMission((current) => ({ ...current, [mission.id]: diff }));
              } catch (err) { setError(err instanceof Error ? err.message : String(err)); }
            }} className="mt-3 rounded border px-2.5 py-1.5 text-xs">Inspect changes</button>
            {diffByMission[mission.id] && <pre className="mt-2 max-h-72 overflow-auto whitespace-pre-wrap rounded bg-[var(--surface-base)] p-3 text-[10px]">{diffByMission[mission.id]}</pre>}
            </div>}
            {pageByMission[mission.id] === 'Plan' && <div>
            {mission.mode === 'Debate' && <p className="mt-3 rounded border border-[var(--border-subtle)] p-2 text-xs text-[var(--content-secondary)]">
              Add two independent proposal tasks and choose a different provider for each before starting them.
            </p>}
            {missionPlannerEnabled
              ? <MissionPlanPreview key={mission.id} missionId={mission.id} onApplied={refresh} />
              : <p className="mt-3 text-xs text-[var(--content-secondary)]">The optional plan preview is disabled. Manual task planning remains available. Set POCKETPILOT_MISSION_PLANNER_ENABLED=1 and restart the runtime to enable previews.</p>}
            {mission.sourceSessionId && activeSessionId === mission.sourceSessionId && embeddedSessionByMission[mission.id] === mission.sourceSessionId && <div className="h-80"><PlanPane /></div>}
            <div className="mt-3 flex flex-wrap items-center gap-2 border-t border-[var(--border-subtle)] pt-3">
              <label htmlFor={`execution-target-${mission.id}`} className="text-[10px] font-medium text-[var(--content-secondary)]">Execution target</label>
              <select id={`execution-target-${mission.id}`} aria-describedby={`execution-target-help-${mission.id}`}
                value={getExecutionChoice(mission)} disabled={isExecutionChoiceLocked(mission)}
                onChange={(event) => setExecutionChoiceByMission((current) => ({ ...current, [mission.id]: event.target.value as 'worktree' | 'main' }))}
                className="rounded border border-[var(--border-subtle)] bg-[var(--surface-base)] px-2 py-1.5 text-[10px] disabled:opacity-70">
                <option value="worktree">Isolated Git worktree</option>
                <option value="main">Main workspace</option>
              </select>
              <span id={`execution-target-help-${mission.id}`} className="text-[10px] text-[var(--content-secondary)]">
                {isExecutionChoiceLocked(mission) ? 'Locked to this mission’s first execution target.' : getExecutionChoice(mission) === 'main' ? 'Runs directly in the project checkout. Main-workspace tasks run one at a time.' : 'Runs in separate Git worktrees, allowing independent tasks to run in parallel.'}
              </span>
            </div>
            {mission.tasks.length > 0 && <details className="mt-3 border-t border-[var(--border-subtle)] pt-3">
              <summary className="cursor-pointer text-xs font-medium focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-[var(--focus-ring)]">
                Plan &amp; dependencies <span className="ml-1 text-[10px] text-[var(--content-secondary)]">({mission.tasks.filter((task) => task.status === 'Completed').length}/{mission.tasks.length} complete)</span>
              </summary>
              {(() => {
                const selectedTask = getSelectedTask(mission);
                if (!selectedTask) return null;
                const scopeConflicts = getScopeConflicts(mission.tasks);
                const blockers = getTaskBlockers(mission, selectedTask);
                const lastAttempt = selectedTask.attempts.at(-1);
                const dependencyNames = (selectedTask.dependsOn ?? []).map((id) => mission.tasks.find((task) => task.id === id)?.name ?? id);
                return <div className="mt-3 grid gap-3 lg:grid-cols-[minmax(0,0.9fr)_minmax(0,1.1fr)]">
                  <section aria-label="Write-scope overlap analysis" className={`lg:col-span-2 rounded-lg border p-3 text-[10px] ${scopeConflicts.length ? 'border-amber-400/40 bg-amber-400/5' : 'border-[var(--border-subtle)] bg-[var(--surface-raised)]'}`}>
                    <h3 className="font-semibold text-[var(--content-primary)]">Parallel write-scope review</h3>
                    {scopeConflicts.length ? <ul className="mt-1 space-y-2 text-amber-100">
                      {scopeConflicts.map((conflict) => {
                        const first = mission.tasks.find((task) => task.id === conflict.firstTaskId);
                        const second = mission.tasks.find((task) => task.id === conflict.secondTaskId);
                        return <li key={`${conflict.firstTaskId}:${conflict.secondTaskId}`}>
                          <p><span className="font-medium">{first?.name ?? conflict.firstTaskId}</span> and <span className="font-medium">{second?.name ?? conflict.secondTaskId}</span> have overlapping write scopes and are not dependency-ordered. Keep them sequential or revise their scopes before parallel execution.</p>
                          <ul className="mt-1 flex flex-wrap gap-1">{conflict.paths.map((path) => <li key={path} className="rounded border border-amber-300/30 px-1.5 py-0.5 font-mono">{path}</li>)}</ul>
                        </li>;
                      })}
                    </ul> : <p className="mt-1 text-[var(--content-secondary)]">No overlapping scopes between independent tasks. Tasks connected by dependencies are already ordered.</p>}
                  </section>
                  <ol aria-label={`Mission dependency graph for ${mission.goal}`} className="space-y-1 rounded-lg border border-[var(--border-subtle)] bg-[var(--surface-raised)] p-2">
                    {mission.tasks.map((task, index) => {
                      const taskBlockers = getTaskBlockers(mission, task);
                      const predecessors = (task.dependsOn ?? []).map((id) => mission.tasks.find((item) => item.id === id)?.name ?? id);
                      return <li key={task.id}>
                        <button type="button" aria-pressed={selectedTask.id === task.id}
                          onClick={() => setSelectedTaskByMission((current) => ({ ...current, [mission.id]: task.id }))}
                          className={`w-full rounded-md border px-2.5 py-2 text-left transition focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-[var(--focus-ring)] ${selectedTask.id === task.id ? 'border-[var(--brand)] bg-[var(--surface-overlay)]' : 'border-transparent hover:border-[var(--border-subtle)] hover:bg-[var(--surface-base)]'}`}>
                          <span className="flex min-w-0 items-center gap-2">
                            <span aria-hidden="true" className={`grid h-5 w-5 shrink-0 place-items-center rounded-full border text-[9px] ${task.status === 'Completed' ? 'border-emerald-400/50 text-emerald-300' : task.status === 'Failed' ? 'border-rose-400/50 text-rose-300' : 'border-[var(--border-subtle)] text-[var(--content-secondary)]'}`}>
                              {task.status === 'Completed' ? '✓' : String(index + 1)}
                            </span>
                            <span className="min-w-0 flex-1">
                              <span className="block truncate text-[11px] font-medium">{task.name}</span>
                              <span className="mt-0.5 block truncate text-[10px] text-[var(--content-secondary)]">{task.role} · {task.status}{predecessors.length ? ` · after ${predecessors.join(', ')}` : ' · no dependencies'}</span>
                            </span>
                            {taskBlockers.length > 0 && <span className="shrink-0 rounded-full border border-amber-400/40 px-1.5 py-0.5 text-[9px] text-amber-200">Blocked</span>}
                          </span>
                        </button>
                      </li>;
                    })}
                  </ol>
                  <section aria-label={`Details for ${selectedTask.name}`} aria-live="polite" className="min-w-0 rounded-lg border border-[var(--border-subtle)] bg-[var(--surface-raised)] p-3">
                    <div className="flex flex-wrap items-start justify-between gap-2">
                      <div className="min-w-0">
                        <h3 className="break-words text-xs font-semibold">{selectedTask.name}</h3>
                        <p className="mt-1 text-[10px] text-[var(--content-secondary)]">{selectedTask.role} · {selectedTask.status}</p>
                      </div>
                      {lastAttempt && <span className="shrink-0 rounded-full border border-[var(--border-subtle)] px-2 py-1 text-[9px] text-[var(--content-secondary)]">Attempt {lastAttempt.number} · {lastAttempt.provider}</span>}
                    </div>
                    <div className="mt-3 space-y-3 text-[10px]">
                      <div>
                        <h4 className="font-semibold text-[var(--content-primary)]">Dependencies</h4>
                        {dependencyNames.length === 0 ? <p className="mt-1 text-[var(--content-secondary)]">No prerequisites.</p> : <ul className="mt-1 space-y-1 text-[var(--content-secondary)]">
                          {dependencyNames.map((name, index) => {
                            const dependency = mission.tasks.find((task) => task.id === selectedTask.dependsOn?.[index]);
                            return <li key={`${selectedTask.dependsOn?.[index]}:${name}`} className="flex items-center gap-2">
                              <span aria-hidden="true">{dependency?.status === 'Completed' ? '✓' : '↳'}</span>
                              <span className="min-w-0 flex-1 break-words">{name}</span>
                              <span className="shrink-0">{dependency?.status ?? 'Missing'}</span>
                            </li>;
                          })}
                        </ul>}
                        <p className={`mt-1 ${blockers.length ? 'text-amber-200' : 'text-[var(--content-secondary)]'}`}>
                          {blockers.length ? `Blocked by ${blockers.map((task) => task.name).join(', ')}.` : selectedTask.status === 'Pending' ? 'Ready to start when scheduled.' : 'No unresolved dependencies.'}
                        </p>
                      </div>
                      <div>
                        <h4 className="font-semibold text-[var(--content-primary)]">Write scope</h4>
                        {(selectedTask.writeScope?.length ?? 0) ? <ul className="mt-1 space-y-1 text-[var(--content-secondary)]">{selectedTask.writeScope!.map((path) => <li key={path} className="break-all font-mono">{path}</li>)}</ul> : <p className="mt-1 text-[var(--content-secondary)]">No path restrictions recorded.</p>}
                      </div>
                      <div>
                        <h4 className="font-semibold text-[var(--content-primary)]">Required checks</h4>
                        {(selectedTask.requiredChecks?.length ?? 0) ? <ul className="mt-1 space-y-1 text-[var(--content-secondary)]">{selectedTask.requiredChecks!.map((check) => <li key={check} className="break-all font-mono">{check}</li>)}</ul> : <p className="mt-1 text-[var(--content-secondary)]">No required checks recorded.</p>}
                      </div>
                      <div>
                        <h4 className="font-semibold text-[var(--content-primary)]">Attempts &amp; elapsed time</h4>
                        {selectedTask.attempts.length ? <ol className="mt-1 space-y-1 text-[var(--content-secondary)]">{selectedTask.attempts.map((attempt) => <li key={`${selectedTask.id}:${attempt.number}`} className="break-words">Attempt {attempt.number} · {attempt.provider} · {attempt.status} · {formatElapsed(attempt.startedAt, attempt.completedAt)}{attempt.usage ? ` · ${attempt.usage.inputTokens} in / ${attempt.usage.outputTokens} out` : ' · Usage unknown'}{attempt.failure ? ` · ${attempt.failure}` : ''}</li>)}</ol> : <p className="mt-1 text-[var(--content-secondary)]">No attempts yet.</p>}
                      </div>
                      <div className="md:col-span-2">
                        <h4 className="font-semibold text-[var(--content-primary)]">Files changed by attempts</h4>
                        {selectedTask.attempts.some((attempt) => (attempt.changedFiles?.length ?? 0) > 0) ? <ul className="mt-1 space-y-1 text-[var(--content-secondary)]">{selectedTask.attempts.flatMap((attempt) => (attempt.changedFiles ?? []).map((file) => <li key={`${selectedTask.id}:${attempt.number}:${file.path}`} className="flex flex-wrap items-center gap-x-2 break-all">
                          <span className="shrink-0 rounded border border-[var(--border-subtle)] px-1.5 py-0.5 text-[10px]">{file.status}</span>
                          <span className="min-w-0 flex-1 font-mono">{file.path}</span>
                          <span className="shrink-0 text-[10px]">+{file.additions ?? '—'} −{file.deletions ?? '—'}</span>
                          <span className="sr-only">from attempt {attempt.number}</span>
                        </li>))}</ul> : <p className="mt-1 text-[var(--content-secondary)]">No changed paths captured yet.</p>}
                      </div>
                    </div>
                  </section>
                </div>;
              })()}
            </details>}
            {mission.tasks.length > 0 && <ul className="mt-3 space-y-1 border-t border-[var(--border-subtle)] pt-3">
              {mission.tasks.map((task) => <li key={task.id} className="flex items-center gap-2 text-xs">
                <span aria-hidden="true" className={task.status === 'Completed' ? 'text-emerald-400' : 'text-[var(--content-secondary)]'}>
                  {task.status === 'Completed' ? '✓' : '○'}
                </span>
                <span className="min-w-0 flex-1 truncate">{task.name}</span>
                <span className="text-[10px] text-[var(--content-secondary)]">{task.role} · {task.status}</span>
                <label className="sr-only" htmlFor={`provider-${task.id}`}>Provider for {task.name}</label>
                <select id={`provider-${task.id}`} aria-label={`Provider for ${task.name}`} disabled={task.status === 'Running' || (runtimeStatus?.providers.length ?? 0) === 0}
                  value={providerOverrideByTask[task.id] ?? ''}
                  onChange={(event) => setProviderOverrideByTask((current) => ({ ...current, [task.id]: event.target.value }))}
                  className="max-w-40 rounded border border-[var(--border-subtle)] bg-[var(--surface-base)] px-2 py-1 text-[10px] text-[var(--content-secondary)] disabled:opacity-60">
                  <option value="">Automatic role routing</option>
                  {(runtimeStatus?.providers ?? []).map((provider) => <option key={provider} value={provider}>{provider}</option>)}
                </select>
                {(task.status === 'Pending' || task.status === 'Failed' || task.status === 'Cancelled') && <button disabled={mission.status === 'Paused'}
                  title={mission.status === 'Paused' ? 'Resume this mission before starting a task.' : undefined}
                  onClick={async () => {
                  try {
                    if (!window.pocketpilot) throw new Error('PocketPilot runtime is unavailable.');
                    await window.pocketpilot.call('missions.tasks.start', { missionId: mission.id, taskId: task.id, provider: providerOverrideByTask[task.id] || undefined, useWorktree: getExecutionChoice(mission) === 'worktree' });
                    await refresh();
                  } catch (err) { setError(err instanceof Error ? err.message : String(err)); }
                }} className="rounded border border-[var(--border-subtle)] px-2 py-1 text-[10px] hover:border-[var(--brand)] disabled:opacity-50">Start</button>}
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
            <details className="mt-3 border-t border-[var(--border-subtle)] pt-3">
              <summary className="cursor-pointer text-xs text-[var(--content-secondary)] focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-[var(--focus-ring)]">Add a task</summary>
              <form className="mt-2 flex flex-wrap items-center gap-2" onSubmit={async (event) => {
                event.preventDefault();
                const taskDraft = taskDraftByMission[mission.id] ?? { name: '', role: 'implementer', dependsOn: [], writeScope: '', requiredChecks: '' };
                if (!window.pocketpilot || !taskDraft.name.trim()) return;
                try {
                  await window.pocketpilot.call('missions.tasks.add', {
                    missionId: mission.id,
                    name: taskDraft.name.trim(),
                    role: taskDraft.role,
                    dependsOn: taskDraft.dependsOn,
                    writeScope: taskDraft.writeScope.split(/\r?\n/).map((path) => path.trim()).filter(Boolean),
                    requiredChecks: taskDraft.requiredChecks.split(/\r?\n/).map((check) => check.trim()).filter(Boolean),
                  });
                  setTaskDraftByMission((current) => ({ ...current, [mission.id]: { name: '', role: 'implementer', dependsOn: [], writeScope: '', requiredChecks: '' } }));
                  await refresh();
                } catch (err) { setError(err instanceof Error ? err.message : String(err)); }
              }}>
                <label className="sr-only" htmlFor={`task-name-${mission.id}`}>Task name</label>
                <input id={`task-name-${mission.id}`} value={taskDraftByMission[mission.id]?.name ?? ''}
                  onChange={(event) => setTaskDraftByMission((current) => ({ ...current, [mission.id]: { ...(current[mission.id] ?? { name: '', role: 'implementer', dependsOn: [], writeScope: '', requiredChecks: '' }), name: event.target.value } }))}
                  placeholder="Task name" className="min-w-36 flex-1 rounded border border-[var(--border-subtle)] bg-[var(--surface-base)] px-2 py-1.5 text-xs outline-none focus-visible:ring-2 focus-visible:ring-[var(--focus-ring)]" />
                <label className="sr-only" htmlFor={`task-role-${mission.id}`}>Task role</label>
                <select id={`task-role-${mission.id}`} value={taskDraftByMission[mission.id]?.role ?? 'implementer'}
                  onChange={(event) => setTaskDraftByMission((current) => ({ ...current, [mission.id]: { ...(current[mission.id] ?? { name: '', role: 'implementer', dependsOn: [], writeScope: '', requiredChecks: '' }), role: event.target.value } }))}
                  className="rounded border border-[var(--border-subtle)] bg-[var(--surface-base)] px-2 py-1.5 text-xs">
                  <option value="architect">Architect</option><option value="implementer">Implementer</option><option value="tester">Tester</option><option value="reviewer">Reviewer</option><option value="integrator">Integrator</option>
                </select>
                {mission.tasks.length > 0 && <fieldset className="max-h-24 min-w-40 overflow-auto rounded border border-[var(--border-subtle)] px-2 py-1 text-xs">
                  <legend className="px-1 text-[10px] text-[var(--content-secondary)]">Depends on</legend>
                  {mission.tasks.map((task) => <label key={task.id} className="flex items-center gap-1.5 py-0.5">
                    <input type="checkbox" checked={taskDraftByMission[mission.id]?.dependsOn.includes(task.id) ?? false}
                      onChange={(event) => {
                        const checked = event.currentTarget.checked;
                        setTaskDraftByMission((current) => {
                          const draft = current[mission.id] ?? { name: '', role: 'implementer', dependsOn: [], writeScope: '', requiredChecks: '' };
                          const dependsOn = checked ? [...draft.dependsOn, task.id] : draft.dependsOn.filter((id) => id !== task.id);
                          return { ...current, [mission.id]: { ...draft, dependsOn } };
                        });
                      }} />
                    <span className="truncate">{task.name}</span>
                  </label>)}
                </fieldset>}
                <label className="sr-only" htmlFor={`task-scope-${mission.id}`}>Task write scope, one workspace-relative path per line</label>
                <textarea id={`task-scope-${mission.id}`} rows={2} value={taskDraftByMission[mission.id]?.writeScope ?? ''}
                  onChange={(event) => setTaskDraftByMission((current) => ({ ...current, [mission.id]: { ...(current[mission.id] ?? { name: '', role: 'implementer', dependsOn: [], writeScope: '', requiredChecks: '' }), writeScope: event.target.value } }))}
                  placeholder="Write scope paths, one per line" className="min-w-48 flex-1 resize-y rounded border border-[var(--border-subtle)] bg-[var(--surface-base)] px-2 py-1.5 text-xs focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-[var(--focus-ring)]" />
                <label className="sr-only" htmlFor={`task-checks-${mission.id}`}>Prepared verification checks, one command per line</label>
                <textarea id={`task-checks-${mission.id}`} rows={2} value={taskDraftByMission[mission.id]?.requiredChecks ?? ''}
                  onChange={(event) => setTaskDraftByMission((current) => ({ ...current, [mission.id]: { ...(current[mission.id] ?? { name: '', role: 'implementer', dependsOn: [], writeScope: '', requiredChecks: '' }), requiredChecks: event.target.value } }))}
                  placeholder="Optional prepared checks, one command per line" className="min-w-48 flex-1 resize-y rounded border border-[var(--border-subtle)] bg-[var(--surface-base)] px-2 py-1.5 text-xs focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-[var(--focus-ring)]" />
                <button type="submit" disabled={!taskDraftByMission[mission.id]?.name.trim() || busy} className="rounded bg-[var(--surface-overlay)] px-3 py-1.5 text-xs font-medium disabled:opacity-50">Add task</button>
              </form>
            </details>
            {mission.tasks.some((task) => task.attempts.length > 0) && <ol aria-label={`Activity for ${mission.goal}`} className="mt-3 space-y-1 border-t border-[var(--border-subtle)] pt-3">
              {mission.tasks.flatMap((task) => task.attempts.map((attempt) => <li key={attempt.number + task.id} className="text-[10px] text-[var(--content-secondary)]">
                {task.name} · Attempt {attempt.number} · {attempt.provider} · {attempt.status}{attempt.failure ? ` · ${attempt.failure}` : ''}
              </li>))}
            </ol>}
            </div>}
            {(pageByMission[mission.id] ?? 'Overview') === 'Overview' && mission.events?.length > 0 &&
              <MissionHistory goal={mission.goal} events={mission.events} />}
            {pageByMission[mission.id] === 'Review' && <div>
            <ReviewPane missionId={mission.id} />
            {(mission.sourceSessionId ?? mission.tasks.flatMap(task => task.attempts).find(attempt => attempt.sessionId)?.sessionId) && <div className="mt-3 flex flex-wrap gap-2">
              <label className="text-xs">Review page <input type="number" min={1} max={10000} defaultValue={1}
                className="w-20 rounded border px-2 py-1" onChange={event => {
                  const value = Number(event.target.value);
                  setReviewPages(current => ({ ...current, [mission.id]: Number.isInteger(value) && value > 0 ? value : 1 }));
                }} /></label>
              <select aria-label="Independent reviewer provider" value={providerOverrideByTask['review-' + mission.id] ?? ''}
                onChange={(event) => setProviderOverrideByTask((current) => ({ ...current, ['review-' + mission.id]: event.target.value }))}
                className="rounded border px-2 text-xs">
                <option value="">Choose reviewer</option>
                {(runtimeStatus?.providers ?? []).map((provider) => <option key={provider} value={provider}>{provider}</option>)}
              </select>
              <button type="button" disabled={!providerOverrideByTask['review-' + mission.id]} className="rounded border px-2 py-1 text-xs disabled:opacity-50" onClick={async () => {
                try {
                  if (!window.pocketpilot) throw new Error('PocketPilot runtime is unavailable.');
                  const result = await window.pocketpilot.call<CrossAgentReviewResultDto>('orchestration.review', {
                    sourceSessionId: mission.sourceSessionId ?? mission.tasks.flatMap(task => task.attempts).find(attempt => attempt.sessionId)?.sessionId,
                    missionId: mission.id, reviewerProvider: providerOverrideByTask['review-' + mission.id], reviewPage: reviewPages[mission.id] ?? 1
                  });
                  await useRuntimeStore.getState().refreshAll();
                  await selectSession(result.reviewerSession.id);
                } catch (err) { setError(err instanceof Error ? err.message : String(err)); }
              }}>Request independent review</button>
            </div>}
            <details className="mt-3 border-t border-[var(--border-subtle)] pt-3" open={(mission.verificationChecks?.length ?? 0) > 0}>
              <summary className="cursor-pointer text-xs font-medium text-[var(--content-secondary)] focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-[var(--focus-ring)]">
                Verification evidence <span className="ml-1 text-[10px]">({mission.verificationChecks?.length ?? 0})</span>
              </summary>
              <div className="mt-2 rounded-md border border-[var(--border-subtle)] bg-[var(--surface-raised)] p-2 text-[10px]">
                <div className="flex flex-wrap items-center gap-2">
                  <button type="button" disabled={mission.tasks.length === 0 || mission.tasks.some((task) => task.status !== 'Completed') || integrationSavingId !== null}
                    onClick={async () => {
                      if (!window.pocketpilot) return;
                      setIntegrationSavingId(mission.id);
                      setError(null);
                      try {
                        await window.pocketpilot.call('missions.integration.create', { missionId: mission.id });
                        await refresh();
                      } catch (err) { setError(err instanceof Error ? err.message : String(err)); }
                      finally { setIntegrationSavingId(null); }
                    }}
                    className="rounded border border-[var(--border-subtle)] bg-[var(--surface-overlay)] px-2.5 py-1.5 font-medium text-[var(--content-primary)] disabled:opacity-50">
                    {integrationSavingId === mission.id ? 'Building candidate…' : 'Build isolated integration candidate'}
                  </button>
                  <span className="text-[var(--content-secondary)]">Creates an isolated review worktree from the mission baseline.</span>
                </div>
                {mission.integrationCandidate && <div className={`mt-2 rounded border p-2 ${mission.integrationCandidate.status === 'Ready' ? 'border-emerald-400/30' : 'border-amber-400/30'}`}>
                  <p className="font-medium text-[var(--content-primary)]">Integration candidate · {mission.integrationCandidate.status}</p>
                  {mission.integrationCandidate.workingDirectory && <p className="mt-1 break-all font-mono text-[var(--content-secondary)]">{mission.integrationCandidate.workingDirectory}</p>}
                  {mission.integrationCandidate.status === 'Blocked' && <p className="mt-1 font-medium text-amber-200">Candidate build is blocked. Review the details below, resolve the listed workspace conflicts, then build the candidate again.</p>}
                  {mission.integrationCandidate.error && <p role="alert" className="mt-1 break-words text-amber-200">{mission.integrationCandidate.error}</p>}
                  {mission.integrationCandidate.files.length > 0 && <p className="mt-1 text-[var(--content-secondary)]">{mission.integrationCandidate.files.length} recorded candidate path{mission.integrationCandidate.files.length === 1 ? '' : 's'}.</p>}
                  {mission.integrationCandidate.files.length > 0 && <ul className="mt-1 max-h-20 overflow-auto text-[var(--content-secondary)]">{mission.integrationCandidate.files.map((file) => <li key={file.path} className="break-all font-mono">{file.status} · {file.path}</li>)}</ul>}
                </div>}
              </div>
              {mission.currentCandidate ? <div className="mt-2 rounded-md border border-[var(--border-subtle)] bg-[var(--surface-raised)] p-2 text-[10px] text-[var(--content-secondary)]">
                <p className="font-medium text-[var(--content-primary)]">Current candidate · {mission.currentCandidate.executionTarget}</p>
                <p className="mt-1 break-all font-mono">{mission.currentCandidate.candidateId}</p>
                <p className="mt-1 truncate">{mission.currentCandidate.workingDirectory}</p>
                <p className="mt-1">{mission.currentCandidate.commit ? `HEAD ${mission.currentCandidate.commit.slice(0, 12)}` : 'Git repository has no commit yet'} · Diff {mission.currentCandidate.diffHash.slice(0, 12)}</p>
              </div> : <p className="mt-2 text-[10px] text-amber-300">{mission.tasks.some((task) => task.attempts.some((attempt) => Boolean(attempt.worktreePath || attempt.sessionId)))
                ? mission.integrationCandidate?.status === 'Blocked' ? `Candidate review is blocked. ${mission.integrationCandidate.error ?? 'Inspect the integration candidate details and resolve the reported conflict.'}` : 'A current candidate cannot be identified. Verification evidence requires a Git repository.'
                : 'Start or retry a task to establish this mission’s execution target and current candidate.'}</p>}
              {(mission.verificationChecks?.length ?? 0) > 0 && <ul aria-label={`Verification checks for ${mission.goal}`} className="mt-2 space-y-2">
                {mission.verificationChecks!.map((check) => {
                  const stale = !mission.currentCandidate || check.candidateId !== mission.currentCandidate.candidateId;
                  return <li key={check.id} className="rounded-md border border-[var(--border-subtle)] bg-[var(--surface-raised)] p-2 text-[10px]">
                    <div className="flex flex-wrap items-center gap-2">
                      <span className="font-semibold">{check.status}{check.exitCode === null || check.exitCode === undefined ? '' : ` · exit ${check.exitCode}`}</span>
                      <span className={`rounded-full border px-1.5 py-0.5 ${stale ? 'border-amber-400/40 bg-amber-400/10 text-amber-200' : 'border-emerald-400/40 bg-emerald-400/10 text-emerald-200'}`}>
                        {stale ? 'Stale · candidate changed' : 'Current candidate'}
                      </span>
                      <time dateTime={check.recordedAt} className="ml-auto text-[var(--content-secondary)]">Recorded {formatEventTime(check.recordedAt)}</time>
                    </div>
                    <code className="mt-1 block break-all font-mono text-[var(--content-primary)]">{check.command}</code>
                    <p className="mt-1 break-all text-[var(--content-secondary)]">Candidate {check.candidateId.slice(0, 16)} · {check.workingDirectory}</p>
                    {check.sanitizedOutput && <pre className="mt-2 max-h-28 overflow-auto whitespace-pre-wrap break-words rounded bg-[var(--surface-base)] p-2 text-[10px]">{check.sanitizedOutput}</pre>}
                  </li>;
                })}
              </ul>}
              {Array.from(new Set(mission.tasks.flatMap((task) => task.requiredChecks ?? []))).length > 0 && <section aria-label={`Prepared local checks for ${mission.goal}`} className="mt-3 rounded-md border border-[var(--border-subtle)] bg-[var(--surface-raised)] p-2">
                <p className="text-[10px] font-semibold text-[var(--content-primary)]">Prepared local checks</p>
                <p className="mt-1 text-[10px] text-[var(--content-secondary)]">A button runs the exact task check in the isolated integration candidate without a shell. Native executables are supported. Windows batch files and shell executables are rejected. Each run times out after 120 seconds by default. Output is capped and redacted before it is saved.</p>
                <ul className="mt-2 space-y-1">{Array.from(new Set(mission.tasks.flatMap((task) => task.requiredChecks ?? []))).map((command) => <li key={command} className="flex flex-wrap items-center gap-2">
                  <code className="min-w-0 flex-1 break-all text-[10px] text-[var(--content-secondary)]">{command}</code>
                  <button type="button" aria-label={`Run prepared check ${command}`} disabled={!mission.currentCandidate || mission.currentCandidate.executionTarget !== 'IntegrationCandidate' || runningVerification !== null || verificationSavingId !== null}
                    onClick={async () => {
                      if (!window.pocketpilot || !mission.currentCandidate || mission.currentCandidate.executionTarget !== 'IntegrationCandidate') return;
                      if (!window.confirm(`Run this prepared check locally in the integration candidate?\n\n${command}\n\nWorking directory\n${mission.currentCandidate.workingDirectory}`)) return;
                      const operationId = crypto.randomUUID();
                      setRunningVerification({ missionId: mission.id, command, operationId });
                      setError(null);
                      try {
                        await window.pocketpilot.call('missions.verification.run', { missionId: mission.id, command, operationId, candidateId: mission.currentCandidate.candidateId, timeoutSeconds: 120 });
                        await refresh();
                      } catch (err) { setError(err instanceof Error ? err.message : String(err)); }
                      finally { setRunningVerification(null); }
                    }}
                    className="shrink-0 rounded border border-[var(--border-subtle)] bg-[var(--surface-overlay)] px-2.5 py-1.5 text-[10px] font-semibold disabled:opacity-50">
                    {runningVerification?.missionId === mission.id && runningVerification.command === command ? 'Running…' : 'Run locally'}
                  </button>
                  {runningVerification?.missionId === mission.id && runningVerification.command === command &&
                    <button type="button" className="rounded border border-rose-400/40 px-2 py-1 text-xs text-rose-300"
                      onClick={async () => {
                        try {
                          await window.pocketpilot?.call('missions.verification.cancel', { missionId: mission.id, operationId: runningVerification.operationId });
                          await refresh();
                        } catch (err) { setError(err instanceof Error ? err.message : String(err)); }
                      }}>Cancel check</button>}
                </li>)}</ul>
                {mission.currentCandidate?.executionTarget !== 'IntegrationCandidate' && <p role="status" className="mt-1 text-[10px] text-amber-200">Build a ready isolated integration candidate before running prepared checks.</p>}
              </section>}
              <form className="mt-3 grid gap-2 rounded-md border border-[var(--border-subtle)] p-2" onSubmit={async (event) => {
                event.preventDefault();
                const draft = verificationDraftByMission[mission.id] ?? { command: '', status: 'Unrun' as const, exitCode: '', output: '' };
                if (!mission.currentCandidate || !window.pocketpilot || !draft.command.trim()) return;
                setVerificationSavingId(mission.id);
                setError(null);
                try {
                  await window.pocketpilot.call('missions.verification.record', {
                    missionId: mission.id,
                    command: draft.command.trim(),
                    status: draft.status,
                    exitCode: draft.exitCode.trim() ? Number(draft.exitCode) : undefined,
                    output: draft.output || undefined,
                  });
                  setVerificationDraftByMission((current) => ({ ...current, [mission.id]: { command: '', status: 'Unrun', exitCode: '', output: '' } }));
                  await refresh();
                } catch (err) { setError(err instanceof Error ? err.message : String(err)); }
                finally { setVerificationSavingId(null); }
              }}>
                <p className="text-[10px] font-semibold">Record a manual check result</p>
                <p className="text-[10px] text-[var(--content-secondary)]">PocketPilot records your result against the current candidate. It does not execute the command.</p>
                <label className="sr-only" htmlFor={`verification-command-${mission.id}`}>Check command</label>
                <input id={`verification-command-${mission.id}`} required value={verificationDraftByMission[mission.id]?.command ?? ''}
                  onChange={(event) => setVerificationDraftByMission((current) => ({ ...current, [mission.id]: { ...(current[mission.id] ?? { command: '', status: 'Unrun', exitCode: '', output: '' }), command: event.target.value } }))}
                  placeholder="Command checked, for example dotnet test" className="min-h-8 rounded border border-[var(--border-subtle)] bg-[var(--surface-base)] px-2 text-[10px] focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-[var(--focus-ring)]" />
                <div className="flex flex-wrap gap-2">
                  <label className="sr-only" htmlFor={`verification-status-${mission.id}`}>Check status</label>
                  <select id={`verification-status-${mission.id}`} value={verificationDraftByMission[mission.id]?.status ?? 'Unrun'}
                    onChange={(event) => setVerificationDraftByMission((current) => ({ ...current, [mission.id]: { ...(current[mission.id] ?? { command: '', status: 'Unrun', exitCode: '', output: '' }), status: event.target.value as VerificationCheck['status'] } }))}
                    className="rounded border border-[var(--border-subtle)] bg-[var(--surface-base)] px-2 text-[10px]">
                    <option value="Passed">Passed</option><option value="Failed">Failed</option><option value="Skipped">Skipped</option><option value="Unrun">Unrun</option>
                  </select>
                  <label className="sr-only" htmlFor={`verification-exit-${mission.id}`}>Exit code</label>
                  <input id={`verification-exit-${mission.id}`} type="number" value={verificationDraftByMission[mission.id]?.exitCode ?? ''}
                    onChange={(event) => setVerificationDraftByMission((current) => ({ ...current, [mission.id]: { ...(current[mission.id] ?? { command: '', status: 'Unrun', exitCode: '', output: '' }), exitCode: event.target.value } }))}
                    placeholder="Exit code" className="w-24 rounded border border-[var(--border-subtle)] bg-[var(--surface-base)] px-2 text-[10px]" />
                </div>
                <label className="sr-only" htmlFor={`verification-output-${mission.id}`}>Sanitized output summary</label>
                <textarea id={`verification-output-${mission.id}`} rows={2} value={verificationDraftByMission[mission.id]?.output ?? ''}
                  onChange={(event) => setVerificationDraftByMission((current) => ({ ...current, [mission.id]: { ...(current[mission.id] ?? { command: '', status: 'Unrun', exitCode: '', output: '' }), output: event.target.value } }))}
                  placeholder="Optional output summary. Likely secrets are redacted and long text is capped."
                  className="resize-y rounded border border-[var(--border-subtle)] bg-[var(--surface-base)] p-2 text-[10px]" />
                <button type="submit" disabled={!mission.currentCandidate || !verificationDraftByMission[mission.id]?.command.trim() || verificationSavingId !== null}
                  className="min-h-8 justify-self-start rounded bg-[var(--surface-overlay)] px-3 text-[10px] font-semibold disabled:opacity-50">
                  {verificationSavingId === mission.id ? 'Recording…' : 'Record check result'}
                </button>
              </form>
            </details>
            </div>}
          </li>
        ))}</ul>
          </details>
        ))}</div>}
      </div>
    </section>
  );
}
