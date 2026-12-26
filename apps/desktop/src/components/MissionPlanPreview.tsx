import { useState } from 'react';

type ProposedTask = {
  id: string;
  name: string;
  role: string;
  dependsOn: string[];
  writeScope: string[];
  requiredChecks: string[];
  estimatedMinutes: number;
  permissions: string[];
};
type Proposal = { tasks: ProposedTask[] };
type Validation = { isValid: boolean; errors: string[]; approvalReasons: string[]; dependencyOrder: string[]; missionSequence?: number | null };

const lines = (value: string) => value.split(/\r?\n/).map((line) => line.trim()).filter(Boolean);
const fieldClass = 'w-full rounded border border-[var(--border-subtle)] bg-[var(--surface-base)] p-1.5 text-xs';

export function MissionPlanPreview({ missionId, onApplied }: { missionId: string; onApplied: () => Promise<void> }) {
  const [template, setTemplate] = useState<'Solo' | 'Team'>('Solo');
  const [scope, setScope] = useState('');
  const [checks, setChecks] = useState('');
  const [proposal, setProposal] = useState<Proposal | null>(null);
  const [validation, setValidation] = useState<Validation | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [approveScope, setApproveScope] = useState(false);
  const [applied, setApplied] = useState(false);

  const propose = async () => {
    if (!window.pocketpilot) return;
    setBusy(true);
    setError(null);
    setValidation(null);
    setApproveScope(false);
    setApplied(false);
    try {
      setProposal(await window.pocketpilot.call<Proposal>('missions.plan.propose', {
        missionId, template, writeScope: lines(scope), requiredChecks: lines(checks),
      }));
    } catch (err) { setError(err instanceof Error ? err.message : String(err)); }
    finally { setBusy(false); }
  };
  const update = (index: number, patch: Partial<ProposedTask>) => {
    setProposal((current) => current && ({ tasks: current.tasks.map((task, i) => i === index ? { ...task, ...patch } : task) }));
    setValidation(null);
    setApproveScope(false);
  };
  const validate = async (draft: Proposal) => {
    if (!window.pocketpilot) return;
    setBusy(true);
    setError(null);
    try {
      setValidation(await window.pocketpilot.call<Validation>('missions.plan.validate', { missionId, proposal: draft }));
    } catch (err) { setError(err instanceof Error ? err.message : String(err)); }
    finally { setBusy(false); }
  };
  const apply = async () => {
    if (!window.pocketpilot || !proposal || !validation?.isValid || validation.missionSequence == null) return;
    setBusy(true);
    setError(null);
    try {
      await window.pocketpilot.call('missions.plan.apply', {
        missionId, proposal, expectedSequence: validation.missionSequence, approveScopeExpansion: approveScope,
      });
      setProposal(null);
      setValidation(null);
      setApproveScope(false);
      setApplied(true);
      await onApplied();
    } catch (err) {
      setError(err instanceof Error ? err.message : String(err));
      setValidation(null);
      setApproveScope(false);
    } finally { setBusy(false); }
  };
  return <details className="mt-3 rounded border border-[var(--border-subtle)] p-3 text-xs">
    <summary className="cursor-pointer font-semibold">Propose and preview a plan</summary>
    <p className="mt-2 text-[var(--content-secondary)]">Create an editable local draft. Applying a validated plan updates tasks without dispatching agents.</p>
    <div className="mt-3 grid gap-2">
      <label>Template
        <select className={fieldClass} value={template} disabled={busy} onChange={(event) => setTemplate(event.target.value as 'Solo' | 'Team')}>
          <option value="Solo">Solo</option><option value="Team">Team</option>
        </select>
      </label>
      <label>Write scope, one workspace-relative path per line
        <textarea className={fieldClass} rows={2} value={scope} onChange={(event) => setScope(event.target.value)} />
      </label>
      <label>Checks, one command per line
        <textarea className={fieldClass} rows={2} value={checks} onChange={(event) => setChecks(event.target.value)} />
      </label>
      <button type="button" disabled={busy} className="justify-self-start rounded border px-3 py-1 disabled:opacity-50" onClick={() => void propose()}>Generate draft</button>
      {proposal?.tasks.map((task, index) => <fieldset key={task.id} disabled={busy} className="grid gap-2 rounded border border-[var(--border-subtle)] p-2">
        <legend className="px-1 font-mono">{task.id}</legend>
        <label>Task name<input className={fieldClass} value={task.name} onChange={(event) => update(index, { name: event.target.value })} /></label>
        <label>Role<input className={fieldClass} value={task.role} onChange={(event) => update(index, { role: event.target.value })} /></label>
        <label>Dependencies, one task ID per line<textarea className={fieldClass} rows={2} value={task.dependsOn.join('\n')} onChange={(event) => update(index, { dependsOn: event.target.value.split('\n') })} /></label>
        <label>Write scope, one path per line<textarea className={fieldClass} rows={2} value={task.writeScope.join('\n')} onChange={(event) => update(index, { writeScope: event.target.value.split('\n') })} /></label>
        <label>Checks, one command per line<textarea className={fieldClass} rows={2} value={task.requiredChecks.join('\n')} onChange={(event) => update(index, { requiredChecks: event.target.value.split('\n') })} /></label>
        <label>Estimated minutes<input type="number" min={1} className={fieldClass} value={task.estimatedMinutes} onChange={(event) => update(index, { estimatedMinutes: Number(event.target.value) })} /></label>
        <label>Permissions, one per line<textarea className={fieldClass} rows={2} value={task.permissions.join('\n')} onChange={(event) => update(index, { permissions: event.target.value.split('\n') })} /></label>
        <button type="button" className="justify-self-start rounded border px-2 py-1" onClick={() => {
          setProposal({ tasks: proposal.tasks.filter((_, i) => i !== index) });
          setValidation(null);
          setApproveScope(false);
        }}>Remove task</button>
      </fieldset>)}
      {proposal && <button type="button" disabled={busy} className="justify-self-start rounded border px-3 py-1 disabled:opacity-50" onClick={() => {
        setProposal({ tasks: [...proposal.tasks, { id: crypto.randomUUID(), name: '', role: 'implementer', dependsOn: [], writeScope: [], requiredChecks: [], estimatedMinutes: 15, permissions: [] }] });
        setValidation(null);
        setApproveScope(false);
      }}>Add task</button>}
      {proposal && <button type="button" disabled={busy} className="justify-self-start rounded border px-3 py-1 disabled:opacity-50" onClick={() => {
        const draft = { tasks: proposal.tasks.map((task) => ({ ...task, dependsOn: task.dependsOn.map((s) => s.trim()).filter(Boolean), writeScope: task.writeScope.map((s) => s.trim()).filter(Boolean), requiredChecks: task.requiredChecks.map((s) => s.trim()).filter(Boolean), permissions: task.permissions.map((s) => s.trim()).filter(Boolean) })) };
        setProposal(draft);
        setValidation(null);
        setApproveScope(false);
        void validate(draft);
      }}>Validate draft</button>}
      {validation && <div role="status" className="space-y-1">
        <p>{validation.isValid ? 'Plan structure is valid.' : 'Plan needs correction.'}</p>
        {validation.errors.map((message) => <p key={message} className="text-rose-300">{message}</p>)}
        {validation.approvalReasons.map((message) => <p key={message} className="text-amber-300">Approval required · {message}</p>)}
        {validation.dependencyOrder.length > 0 && <p>Order · {validation.dependencyOrder.join(' → ')}</p>}
        {validation.approvalReasons.length > 0 && <label className="flex items-center gap-2">
          <input type="checkbox" checked={approveScope} onChange={(event) => setApproveScope(event.target.checked)} />
          I approve the listed write scope expansion.
        </label>}
        {proposal?.tasks.some((task) => task.permissions.length > 0) && <p className="text-amber-300">Scoped permissions cannot be enforced by this runtime. Remove them before applying.</p>}
        {validation.isValid && <button type="button" disabled={busy || validation.missionSequence == null ||
          (validation.approvalReasons.length > 0 && !approveScope) || Boolean(proposal?.tasks.some((task) => task.permissions.length > 0))}
          className="rounded border px-3 py-1 disabled:opacity-50" onClick={() => void apply()}>Apply approved plan</button>}
      </div>}
      {applied && <p role="status">Plan applied. Start tasks from the mission plan when ready.</p>}
      {error && <p role="alert" className="text-rose-300">{error}</p>}
    </div>
  </details>;
}
