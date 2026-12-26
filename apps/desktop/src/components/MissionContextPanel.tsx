import { useState } from 'react';

type ContextKind = 'Convention' | 'Decision' | 'Finding';
type ContextEntry = {
  id: string;
  taskId?: string;
  kind: ContextKind;
  source: string;
  content: string;
  updatedAt: string;
  expiresAt: string;
};
type Task = { id: string; name: string };

const field = 'w-full rounded border border-[var(--border-subtle)] bg-[var(--surface-base)] p-2 text-xs';
const button = 'rounded border border-[var(--border-subtle)] px-2 py-1 text-xs disabled:opacity-50';

export function MissionContextPanel({ missionId, tasks }: { missionId: string; tasks: Task[] }) {
  const [entries, setEntries] = useState<ContextEntry[] | null>(null);
  const [kind, setKind] = useState<ContextKind>('Decision');
  const [taskId, setTaskId] = useState('');
  const [source, setSource] = useState('');
  const [content, setContent] = useState('');
  const [editing, setEditing] = useState<string | null>(null);
  const [editText, setEditText] = useState('');
  const [removing, setRemoving] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  const load = async () => {
    if (!window.pocketpilot) throw new Error('PocketPilot runtime is unavailable.');
    setEntries(await window.pocketpilot.call<ContextEntry[]>('missions.context.inspect', { missionId }));
  };
  const run = async (action: () => Promise<void>) => {
    setBusy(true);
    setError(null);
    try { await action(); }
    catch (err) { setError(err instanceof Error ? err.message : String(err)); }
    finally { setBusy(false); }
  };
  const add = async () => {
    if (!window.pocketpilot) throw new Error('PocketPilot runtime is unavailable.');
    await window.pocketpilot.call('missions.context.add', {
      missionId, kind, source: source.trim(), content: content.trim(),
      taskId: kind === 'Finding' ? taskId : undefined,
    });
    setSource('');
    setContent('');
    await load();
  };
  const correct = async (id: string) => {
    if (!window.pocketpilot) throw new Error('PocketPilot runtime is unavailable.');
    const changed = await window.pocketpilot.call<boolean>('missions.context.correct', { missionId, id, content: editText.trim() });
    if (!changed) throw new Error('The context entry was not found.');
    setEditing(null);
    await load();
  };
  const remove = async (id: string) => {
    if (!window.pocketpilot) throw new Error('PocketPilot runtime is unavailable.');
    const changed = await window.pocketpilot.call<boolean>('missions.context.remove', { missionId, id });
    if (!changed) throw new Error('The context entry was not found.');
    setRemoving(null);
    await load();
  };

  return <details className="mt-3 border-t border-[var(--border-subtle)] pt-3 text-xs"
    onToggle={(event) => { if (event.currentTarget.open && entries === null && !busy) void run(load); }}>
    <summary className="cursor-pointer font-medium">Retained context</summary>
    <div className="mt-3 space-y-3">
      <p className="text-[var(--content-secondary)]">Conventions apply to this workspace. Decisions apply to this mission. Findings are shared with dependent tasks. Entries expire after 30 days.</p>
      {error && <p role="alert" className="text-red-500">{error}</p>}
      {entries?.length === 0 && <p>No retained context.</p>}
      {entries?.map((entry) => <article key={entry.id} className="space-y-2 rounded border border-[var(--border-subtle)] p-2">
        <p className="font-medium">{entry.kind} {entry.taskId ? '· ' + (tasks.find((task) => task.id === entry.taskId)?.name ?? entry.taskId) : ''}</p>
        <p className="break-all text-[var(--content-secondary)]">{entry.source} · Updated {new Date(entry.updatedAt).toLocaleDateString()} · {Date.parse(entry.expiresAt) <= Date.now() ? 'Expired' : 'Expires ' + new Date(entry.expiresAt).toLocaleDateString()}</p>
        {editing === entry.id ? <>
          <textarea aria-label="Correct context content" className={field} rows={3} maxLength={4096} value={editText} onChange={(event) => setEditText(event.target.value)} />
          <button className={button} disabled={busy || !editText.trim()} onClick={() => void run(() => correct(entry.id))}>Save correction</button>{' '}
          <button className={button} onClick={() => setEditing(null)}>Cancel</button>
        </> : <>
          <p className="whitespace-pre-wrap break-words">{entry.content}</p>
          {removing === entry.id ? <>
            <button className={button} disabled={busy} onClick={() => void run(() => remove(entry.id))}>Confirm removal</button>{' '}
            <button className={button} onClick={() => setRemoving(null)}>Cancel</button>
          </> : <>
            <button className={button} disabled={busy} onClick={() => { setEditing(entry.id); setEditText(entry.content); setRemoving(null); }}>Correct</button>{' '}
            <button className={button} disabled={busy} onClick={() => { setRemoving(entry.id); setEditing(null); }}>Remove</button>
          </>}
        </>}
      </article>)}
      <form className="space-y-2" onSubmit={(event) => { event.preventDefault(); void run(add); }}>
        <p className="font-medium">Add context</p>
        <label className="block">Type<select className={field} value={kind} onChange={(event) => setKind(event.target.value as ContextKind)}>
          <option value="Convention">Project convention</option><option value="Decision">Mission decision</option><option value="Finding">Task finding</option>
        </select></label>
        {kind === 'Finding' && <label className="block">Task<select className={field} value={taskId} onChange={(event) => setTaskId(event.target.value)}>
          <option value="">Select a task</option>{tasks.map((task) => <option key={task.id} value={task.id}>{task.name}</option>)}
        </select></label>}
        <label className="block">Source reference<input className={field} maxLength={512} value={source} onChange={(event) => setSource(event.target.value)} placeholder="File path, issue, or decision reference" /></label>
        <label className="block">Content<textarea className={field} rows={3} maxLength={4096} value={content} onChange={(event) => setContent(event.target.value)} /></label>
        <button className={button} disabled={busy || !source.trim() || !content.trim() || (kind === 'Finding' && !taskId)}>Save context</button>
      </form>
      {entries === null && <button className={button} disabled={busy} onClick={() => void run(load)}>Load context</button>}
    </div>
  </details>;
}
