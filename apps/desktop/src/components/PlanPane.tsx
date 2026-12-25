import { useEffect, useMemo, useState } from 'react';
import { ArrowRight, Check, Circle, ClipboardList, Plus, Trash2 } from 'lucide-react';
import { useRuntimeStore } from '../store/useRuntimeStore';
import type { PlanStepStatus, TaskPlanItemDto } from '../types';

function nextStatus(status: PlanStepStatus): PlanStepStatus {
  if (status === 'Pending') return 'InProgress';
  if (status === 'InProgress') return 'Completed';
  return 'Pending';
}

function parseChecklist(text: string): TaskPlanItemDto[] {
  const result: TaskPlanItemDto[] = [];
  for (const line of text.split(/\r?\n/)) {
    const match = line.match(/^\s*(?:[-*+] |\d+[.)] )\s*(?:\[([ xX])\]\s*)?(.+?)\s*$/);
    if (!match?.[2]) continue;
    result.push({
      id: crypto.randomUUID(),
      text: match[2].replace(/`/g, '').trim(),
      status: match[1]?.toLowerCase() === 'x' ? 'Completed' : 'Pending',
    });
  }
  return result.slice(0, 100);
}

export function PlanPane() {
  const {
    sessions,
    activeSessionId,
    turnsBySession,
    taskPlansBySession,
    setSessionTaskMode,
    saveTaskPlan,
    enqueueTurn,
  } = useRuntimeStore();
  const session = sessions.find((item) => item.id === activeSessionId);
  const plan = session ? taskPlansBySession[session.id] : undefined;
  const turns = session ? turnsBySession[session.id] ?? [] : [];
  const [newStep, setNewStep] = useState('');
  const [drafts, setDrafts] = useState<Record<string, string>>({});

  useEffect(() => {
    setNewStep('');
    setDrafts({});
  }, [session?.id]);

  const completedCount = plan?.items.filter((item) => item.status === 'Completed').length ?? 0;
  const latestAssistantText = useMemo(
    () => [...turns].reverse().find((turn) => turn.assistantText?.trim())?.assistantText ?? '',
    [turns],
  );

  if (!session) {
    return <EmptyPlan message="Open a session to create its task plan." />;
  }

  const items = plan?.items ?? [];
  const persist = (nextItems: TaskPlanItemDto[]) => void saveTaskPlan(session.id, nextItems);

  const addStep = () => {
    const text = newStep.trim();
    if (!text || items.length >= 100) return;
    setNewStep('');
    persist([...items, { id: crypto.randomUUID(), text, status: 'Pending' }]);
  };

  const importLatestPlan = () => {
    const imported = parseChecklist(latestAssistantText);
    if (imported.length > 0) persist(imported);
  };

  const startBuild = async () => {
    const remaining = items.filter((item) => item.status !== 'Completed');
    if (remaining.length === 0) return;
    const activeStep = remaining.find((item) => item.status === 'InProgress') ?? remaining[0];
    if (activeStep.status === 'Pending') {
      await saveTaskPlan(session.id, items.map((item) => item.id === activeStep.id ? { ...item, status: 'InProgress' } : item));
    }
    await setSessionTaskMode(session.id, 'Build');
    const active = useRuntimeStore.getState().sessions.find((item) => item.id === session.id);
    if (!active || (active.taskMode ?? 'Build') !== 'Build') return;
    const checklist = items.map((item) => `- [${item.status === 'Completed' ? 'x' : ' '}] ${item.text}`).join('\n');
    await enqueueTurn(
      session.id,
      `Implement the following approved plan in order. Preserve completed steps and update the task plan if the work reveals a necessary change.\n\n${checklist}\n\nRun the relevant verification and report the results.`,
    );
  };

  return (
    <div className="flex h-full flex-col overflow-hidden">
      <div className="flex items-center justify-between gap-4 border-b border-zinc-800 px-5 py-4">
        <div>
          <div className="flex items-center gap-2">
            <ClipboardList className="h-4 w-4 text-indigo-300" />
            <h1 className="text-sm font-semibold">Task plan</h1>
            <span className={`rounded-full px-2 py-0.5 text-[10px] ${session.taskMode === 'Plan' ? 'bg-indigo-500/15 text-indigo-200' : 'bg-emerald-500/15 text-emerald-200'}`}>
              {session.taskMode ?? 'Build'} mode
            </span>
          </div>
          <p className="mt-1 text-xs text-zinc-500">{session.title} · {completedCount}/{items.length} steps complete</p>
        </div>
        {items.some((item) => item.status !== 'Completed') && (
          <button
            type="button"
            onClick={() => void startBuild()}
            disabled={session.status === 'Running'}
            className="inline-flex items-center gap-1.5 rounded-md bg-emerald-600 px-3 py-1.5 text-xs font-medium text-white hover:bg-emerald-500 disabled:opacity-50"
          >
            Start implementation <ArrowRight className="h-3.5 w-3.5" />
          </button>
        )}
      </div>

      <div className="mx-auto flex w-full max-w-3xl flex-1 flex-col gap-4 overflow-y-auto px-5 py-5">
        {session.taskMode === 'Plan' && latestAssistantText && (
          <button
            type="button"
            onClick={importLatestPlan}
            className="self-start rounded border border-indigo-500/30 bg-indigo-500/10 px-3 py-1.5 text-xs text-indigo-200 hover:bg-indigo-500/15"
          >
            Import checklist from latest agent response
          </button>
        )}

        <div className="space-y-2">
          {items.map((item, index) => (
            <div key={item.id} className="group flex items-start gap-3 rounded-lg border border-zinc-800 bg-zinc-900/40 p-3">
              <button
                type="button"
                onClick={() => persist(items.map((current) => current.id === item.id ? { ...current, status: nextStatus(current.status) } : current))}
                title={`Status: ${item.status}. Click to advance.`}
                className={`mt-1 shrink-0 ${item.status === 'Completed' ? 'text-emerald-300' : item.status === 'InProgress' ? 'text-amber-300' : 'text-zinc-500'}`}
              >
                {item.status === 'Completed' ? <Check className="h-4 w-4" /> : <Circle className="h-4 w-4" />}
              </button>
              <div className="min-w-0 flex-1">
                <span className="mr-2 text-[10px] text-zinc-600">{String(index + 1).padStart(2, '0')}</span>
                <input
                  value={drafts[item.id] ?? item.text}
                  onChange={(event) => setDrafts((current) => ({ ...current, [item.id]: event.target.value }))}
                  onBlur={() => {
                    const text = (drafts[item.id] ?? item.text).trim();
                    if (text && text !== item.text) persist(items.map((current) => current.id === item.id ? { ...current, text } : current));
                    setDrafts((current) => { const next = { ...current }; delete next[item.id]; return next; });
                  }}
                  onKeyDown={(event) => { if (event.key === 'Enter') event.currentTarget.blur(); }}
                  aria-label={`Plan step ${index + 1}`}
                  className={`w-[calc(100%-2rem)] bg-transparent text-sm focus:outline-none ${item.status === 'Completed' ? 'text-zinc-500 line-through' : 'text-zinc-200'}`}
                />
              </div>
              <span className="mt-1 text-[10px] text-zinc-600">{item.status}</span>
              <button
                type="button"
                onClick={() => persist(items.filter((current) => current.id !== item.id))}
                aria-label="Remove plan step"
                className="mt-0.5 text-zinc-600 opacity-0 transition hover:text-rose-300 group-hover:opacity-100"
              >
                <Trash2 className="h-3.5 w-3.5" />
              </button>
            </div>
          ))}
          {items.length === 0 && (
            <div className="rounded-lg border border-dashed border-zinc-800 px-4 py-8 text-center text-xs text-zinc-500">
              No steps yet. Ask the agent for a plan, then import its checklist or add steps below.
            </div>
          )}
        </div>

        <form onSubmit={(event) => { event.preventDefault(); addStep(); }} className="flex gap-2">
          <input
            value={newStep}
            onChange={(event) => setNewStep(event.target.value)}
            placeholder="Add a plan step"
            maxLength={2000}
            className="min-w-0 flex-1 rounded-md border border-zinc-800 bg-zinc-900 px-3 py-2 text-xs text-zinc-100 placeholder:text-zinc-600 focus:border-indigo-500 focus:outline-none"
          />
          <button type="submit" disabled={!newStep.trim() || items.length >= 100} className="inline-flex items-center gap-1 rounded-md border border-zinc-700 px-3 text-xs text-zinc-300 hover:bg-zinc-800 disabled:opacity-40">
            <Plus className="h-3.5 w-3.5" /> Add
          </button>
        </form>
      </div>
    </div>
  );
}

function EmptyPlan({ message }: { message: string }) {
  return <div className="flex h-full items-center justify-center text-xs text-zinc-500">{message}</div>;
}
