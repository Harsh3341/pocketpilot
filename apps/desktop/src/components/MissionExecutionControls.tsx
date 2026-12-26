import { useState } from 'react';

export type MissionExecutionMode = 'Auto' | 'Manual' | 'Debate' | 'Autopilot';

export function MissionExecutionModeSelect({ value, onChange }: {
  value: MissionExecutionMode;
  onChange: (mode: MissionExecutionMode) => void;
}) {
  return <select aria-label="Mission execution mode" value={value}
    onChange={(event) => onChange(event.target.value as MissionExecutionMode)}
    className="rounded-lg border border-[var(--border-subtle)] bg-[var(--surface-base)] px-2 py-1.5 text-xs">
    <option value="Auto">Auto schedule</option>
    <option value="Manual">Manual task starts</option>
    <option value="Debate">Debate · two read-only proposals</option>
    <option value="Autopilot">Autopilot · approve plan first</option>
  </select>;
}

type ApprovalMission = {
  id: string;
  mode: string;
  planFingerprint?: string | null;
  tasks: readonly { id: string; name: string; role: string; writeScope?: readonly string[]; requiredChecks?: readonly string[] }[];
  events: readonly { kind: string; message: string }[];
};

/** Approval includes the displayed task scopes and prepared local checks. */
export function MissionPlanApproval({ mission, onChanged }: {
  mission: ApprovalMission;
  onChanged: () => Promise<void>;
}) {
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const approved = [...mission.events].reverse().find((event) => event.kind === 'PlanApproved')?.message === mission.planFingerprint;
  if (mission.mode !== 'Autopilot' || approved || !mission.planFingerprint) return null;
  const approve = async () => {
    if (!window.pocketpilot) return;
    setBusy(true);
    setError('');
    try {
      await window.pocketpilot.call('missions.resume', { missionId: mission.id, approvedPlanFingerprint: mission.planFingerprint });
      await onChanged();
    } catch (reason) { setError(reason instanceof Error ? reason.message : String(reason)); }
    finally { setBusy(false); }
  };
  return <div className="space-y-2 rounded-lg border border-[var(--border-subtle)] p-3 text-xs">
    <p>Review the task scopes and prepared checks before approving Autopilot. Approved checks run locally after tasks finish.</p>
    <ul className="space-y-2">
      {mission.tasks.map((task) => <li key={task.id} className="rounded border border-[var(--border-subtle)] p-2">
        <p className="font-medium">{task.name} · {task.role}</p>
        <p className="mt-1 text-[var(--content-secondary)]">Write scope: {task.writeScope?.join(', ') || 'Unspecified'}</p>
        <p className="mt-1 text-[var(--content-secondary)]">Checks: {task.requiredChecks?.join(', ') || 'None prepared'}</p>
      </li>)}
    </ul>
    <button type="button" disabled={busy || mission.tasks.length === 0} onClick={() => void approve()}
      className="rounded bg-indigo-600 px-3 py-1.5 font-medium text-white disabled:opacity-50">
      {busy ? 'Approving…' : 'Approve plan and run'}
    </button>
    {error && <p role="alert" className="text-red-400">{error}</p>}
  </div>;
}
