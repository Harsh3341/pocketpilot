import { useEffect, useState } from 'react';
import type { TurnUsageDto } from '../types';
import { formatCost, formatTokens } from '../utils/usage';

interface MissionAttempt {
  id: string;
  number: number;
  provider: string;
  status: string;
  sessionId?: string | null;
  usage?: TurnUsageDto | null;
}

interface MissionTask {
  id: string;
  name: string;
  attempts: MissionAttempt[];
}

interface Mission {
  id: string;
  goal: string;
  tasks: MissionTask[];
}

interface AttemptUsage extends MissionAttempt {
  taskName: string;
  usage: TurnUsageDto | null;
}

export function MissionUsage({ workspacePath }: { workspacePath: string }) {
  const [missions, setMissions] = useState<Mission[]>([]);
  const [attempts, setAttempts] = useState<Record<string, AttemptUsage[]>>({});
  const [loading, setLoading] = useState(false);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    if (!workspacePath) {
      setMissions([]);
      setAttempts({});
      setLoading(false);
      setError(null);
      return;
    }

    let cancelled = false;
    setLoading(true);
    setError(null);
    void (async () => {
      try {
        const listed = await window.pocketpilot?.call<Mission[]>('missions.list', { workspacePath });
        const nextMissions = listed ?? [];
        const byMission: Record<string, AttemptUsage[]> = {};
        for (const mission of nextMissions) {
          byMission[mission.id] = mission.tasks.flatMap((task) => task.attempts.map((attempt) => ({
            ...attempt, taskName: task.name, usage: attempt.usage ?? null,
          })));
        }
        if (!cancelled) {
          setMissions(nextMissions);
          setAttempts(byMission);
        }
      } catch (loadError) {
        if (!cancelled) setError(loadError instanceof Error ? loadError.message : 'Could not load mission usage.');
      } finally {
        if (!cancelled) setLoading(false);
      }
    })();
    return () => { cancelled = true; };
  }, [workspacePath]);

  return (
    <section className="rounded-lg border border-zinc-800 bg-zinc-900/40">
      <div className="border-b border-zinc-800 px-4 py-2">
        <h2 className="text-xs font-semibold uppercase tracking-wider text-zinc-400">Mission usage</h2>
        <p className="mt-1 text-[11px] text-zinc-400">Totals include usage reported for each recorded attempt. Attempts without reported usage are counted separately.</p>
      </div>
      {error ? (
        <p className="px-4 py-3 text-xs text-rose-300">{error}</p>
      ) : loading && missions.length === 0 ? (
        <p className="px-4 py-3 text-xs text-zinc-400">Loading mission usage...</p>
      ) : missions.length === 0 ? (
        <p className="px-4 py-3 text-xs text-zinc-400">No missions recorded for this workspace.</p>
      ) : (
        <div className="divide-y divide-zinc-800/70">
          {missions.map((mission) => {
            const records = attempts[mission.id] ?? [];
            const reported = records.filter((attempt) => attempt.usage !== null);
            const input = reported.reduce((sum, attempt) => sum + attempt.usage!.inputTokens, 0);
            const output = reported.reduce((sum, attempt) => sum + attempt.usage!.outputTokens, 0);
            const cached = reported.reduce((sum, attempt) => sum + attempt.usage!.cacheReadTokens, 0);
            const costValues = reported.flatMap((attempt) => attempt.usage!.costUsd == null ? [] : [attempt.usage!.costUsd]);
            const unknown = records.length - reported.length;
            return (
              <div key={mission.id} className="px-4 py-3">
                <div className="flex flex-wrap items-start justify-between gap-2">
                  <div className="min-w-0 text-xs font-medium text-zinc-200">{mission.goal}</div>
                  <div className="shrink-0 text-[11px] text-zinc-400">{reported.length} reported · {unknown} unknown</div>
                </div>
                <div className="mt-2 grid grid-cols-2 gap-x-4 gap-y-1 text-[11px] text-zinc-400 sm:grid-cols-5">
                  <span>Input <b className="font-mono font-medium text-zinc-200">{reported.length ? formatTokens(input) : '—'}</b></span>
                  <span>Output <b className="font-mono font-medium text-zinc-200">{reported.length ? formatTokens(output) : '—'}</b></span>
                  <span>Cached <b className="font-mono font-medium text-zinc-200">{reported.length ? formatTokens(cached) : '—'}</b></span>
                  <span>Cost <b className="font-mono font-medium text-zinc-200">{costValues.length ? formatCost(costValues.reduce((sum, cost) => sum + cost, 0)) : '—'}</b></span>
                  <span>Attempts <b className="font-mono font-medium text-zinc-200">{records.length}</b></span>
                </div>
                {records.length > 0 && (
                  <div className="mt-2 overflow-x-auto">
                    <table className="w-full text-left text-[11px]">
                    <thead className="text-zinc-400"><tr><th className="py-1 pr-3 font-medium">Task / attempt</th><th className="px-2 py-1 font-medium">Provider</th><th className="px-2 py-1 text-right font-medium">Input</th><th className="px-2 py-1 text-right font-medium">Output</th><th className="px-2 py-1 text-right font-medium">Cached</th><th className="px-3 py-1 text-right font-medium">Cost</th></tr></thead>
                      <tbody className="divide-y divide-zinc-800/50 text-zinc-300">
                        {records.map((attempt) => (
                          <tr key={attempt.id}>
                            <td className="max-w-[250px] truncate py-1 pr-3" title={`${attempt.taskName}, attempt ${attempt.number}`}>{attempt.taskName} · #{attempt.number}</td>
                            <td className="px-2 py-1 text-zinc-400">{attempt.provider}</td>
                            <td className="px-2 py-1 text-right font-mono">{attempt.usage ? formatTokens(attempt.usage.inputTokens) : 'Unknown'}</td>
                            <td className="px-2 py-1 text-right font-mono">{attempt.usage ? formatTokens(attempt.usage.outputTokens) : 'Unknown'}</td>
                            <td className="px-2 py-1 text-right font-mono">{attempt.usage ? formatTokens(attempt.usage.cacheReadTokens) : 'Unknown'}</td>
                            <td className="px-3 py-1 text-right font-mono">{attempt.usage?.costUsd == null ? '—' : formatCost(attempt.usage.costUsd)}</td>
                          </tr>
                        ))}
                      </tbody>
                    </table>
                  </div>
                )}
              </div>
            );
          })}
        </div>
      )}
    </section>
  );
}
