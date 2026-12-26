import { useCallback, useEffect, useState } from 'react';
import { BarChart3, RefreshCw } from 'lucide-react';
import { useRuntimeStore } from '../store/useRuntimeStore';
import { cacheHitPercent, formatCost, formatTokens, totalPromptTokens } from '../utils/usage';
import type { ProviderLimitsDto } from '../types';
import { MissionUsage } from './MissionUsage';

export function UsagePane() {
  const [providerLimits, setProviderLimits] = useState<ProviderLimitsDto[]>([]);
  const [limitsLoading, setLimitsLoading] = useState(false);
  const [limitsError, setLimitsError] = useState<string | null>(null);
  const {
    workspaces,
    sessions,
    activeSessionId,
    workspaceUsage,
    usageWorkspaceId,
    usageLoading,
    usageError,
    loadWorkspaceUsage,
    setUsageWorkspaceId,
  } = useRuntimeStore();

  const activeSession = sessions.find((s) => s.id === activeSessionId);
  const derivedWorkspaceId =
    workspaces.find((w) => w.id === usageWorkspaceId)?.id ??
    activeSession?.workspaceId ??
    workspaces[0]?.id ??
    null;
  const selectedWorkspace = workspaces.find((w) => w.id === derivedWorkspaceId) ?? null;

  const loadProviderLimits = useCallback(async () => {
    setLimitsLoading(true);
    setLimitsError(null);
    try {
      const limits = await window.pocketpilot?.call<ProviderLimitsDto[]>('providers.usageLimits', {});
      setProviderLimits(limits ?? []);
    } catch (error) {
      setLimitsError(error instanceof Error ? error.message : 'Could not load provider quota data.');
    } finally {
      setLimitsLoading(false);
    }
  }, []);

  useEffect(() => {
    if (derivedWorkspaceId) {
      void loadWorkspaceUsage(derivedWorkspaceId);
    }
  }, [derivedWorkspaceId, loadWorkspaceUsage]);

  useEffect(() => {
    void loadProviderLimits();
    const timer = window.setInterval(() => void loadProviderLimits(), 60_000);
    return () => window.clearInterval(timer);
  }, [derivedWorkspaceId, loadProviderLimits]);

  if (!derivedWorkspaceId) {
    return (
      <div className="h-full overflow-y-auto p-6">
        <div className="rounded-lg border border-zinc-800 bg-zinc-900/40 p-4 text-xs text-zinc-400">
          Open a workspace to see token usage.
        </div>
      </div>
    );
  }

  const usage = workspaceUsage && workspaceUsage.workspaceId === derivedWorkspaceId ? workspaceUsage : null;
  const dailyMax = usage
    ? Math.max(0, ...usage.daily.map((d) => totalPromptTokens(d.totals) + d.totals.outputTokens))
    : 0;

  return (
    <div className="h-full overflow-y-auto p-6 space-y-5">
      <div className="flex flex-wrap items-start justify-between gap-3">
        <div>
          <h1 className="flex items-center gap-2 text-base font-semibold text-zinc-100">
            <BarChart3 className="h-4 w-4 text-indigo-400" />
            Usage — {selectedWorkspace?.name ?? 'Workspace'}
          </h1>
          <p className="mt-0.5 text-[11px] text-zinc-500">
            All-time totals. Daily activity covers the last 14 days (UTC).
          </p>
        </div>
        <div className="flex items-center gap-2">
          {workspaces.length > 1 && (
            <select
              value={derivedWorkspaceId}
              onChange={(e) => setUsageWorkspaceId(e.target.value)}
              aria-label="Select workspace"
              className="rounded-md border border-zinc-800 bg-zinc-900 px-2 py-1 text-xs text-zinc-200 focus:border-indigo-500 focus:outline-none"
            >
              {workspaces.map((ws) => (
                <option key={ws.id} value={ws.id}>
                  {ws.name}
                </option>
              ))}
            </select>
          )}
          <button
            type="button"
            onClick={() => void loadWorkspaceUsage(derivedWorkspaceId)}
            disabled={usageLoading}
            className="inline-flex items-center gap-1.5 rounded-md border border-zinc-800 bg-zinc-900 px-2.5 py-1 text-xs text-zinc-300 hover:bg-zinc-800 disabled:cursor-not-allowed disabled:opacity-50"
          >
            <RefreshCw className={`h-3.5 w-3.5 ${usageLoading ? 'animate-spin' : ''}`} />
            Refresh
          </button>
        </div>
      </div>

      {usageError && (
        <div className="rounded-lg border border-rose-500/30 bg-rose-500/10 px-3 py-2 text-xs text-rose-300">
          {usageError}
        </div>
      )}

      <MissionUsage workspacePath={selectedWorkspace?.rootPath ?? ''} />

      <section className="rounded-lg border border-zinc-800 bg-zinc-900/40">
        <div className="flex items-start justify-between gap-3 border-b border-zinc-800 px-4 py-2">
          <div>
            <h2 className="text-xs font-semibold uppercase tracking-wider text-zinc-400">Provider quota remaining</h2>
            <p className="mt-1 text-[11px] text-zinc-500">Live quota reported by each provider account. Reset times use your local timezone.</p>
          </div>
          <button type="button" onClick={() => void loadProviderLimits()} disabled={limitsLoading}
            className="inline-flex items-center gap-1.5 rounded-md border border-zinc-800 bg-zinc-900 px-2.5 py-1 text-xs text-zinc-300 hover:bg-zinc-800 disabled:opacity-50">
            <RefreshCw className={`h-3.5 w-3.5 ${limitsLoading ? 'animate-spin' : ''}`} />
            Refresh
          </button>
        </div>
        {limitsError ? (
          <p className="px-4 py-3 text-xs text-rose-300">{limitsError}</p>
        ) : providerLimits.length === 0 ? (
          <p className="px-4 py-3 text-xs text-zinc-500">{limitsLoading ? 'Loading quota data...' : 'No provider quota data available.'}</p>
        ) : (
          <div className="divide-y divide-zinc-800/70">
            {providerLimits.map((provider) => (
              <div key={provider.provider} className="px-4 py-3">
                <div className="mb-2 text-xs font-medium text-zinc-200">{provider.provider}</div>
                {provider.windows.length === 0 ? (
                  <p className="text-[11px] text-zinc-500">{provider.status ?? 'Quota data unavailable.'}</p>
                ) : (
                  <div className="grid gap-3 md:grid-cols-2">
                    {provider.windows.map((window) => {
                      const remaining = Math.max(0, 100 - window.usedPercent);
                      return (
                        <div key={`${provider.provider}:${window.name}`} className="rounded-md border border-zinc-800 bg-zinc-950/40 px-3 py-2">
                          <div className="flex items-center justify-between gap-2 text-xs">
                            <span className="capitalize text-zinc-300">
                              {window.name.replaceAll('_', ' ')}
                              {window.windowDurationMinutes ? ` (${window.windowDurationMinutes} min)` : ''}
                            </span>
                            <span className="font-mono text-zinc-100">{remaining.toFixed(0)}% left</span>
                          </div>
                          <div className="mt-2 h-1.5 overflow-hidden rounded-full bg-zinc-800">
                            <div className="h-full rounded-full bg-indigo-500" style={{ width: `${remaining}%` }} />
                          </div>
                          {window.resetsAt && <p className="mt-1.5 text-[10px] text-zinc-500">Resets {new Date(window.resetsAt).toLocaleString()}</p>}
                        </div>
                      );
                    })}
                  </div>
                )}
              </div>
            ))}
          </div>
        )}
      </section>

      {!usage && !usageError && (
        <div className="rounded-lg border border-zinc-800 bg-zinc-900/40 p-4 text-xs text-zinc-400">
          Loading usage...
        </div>
      )}

      {usage && usage.totals.turnCount === 0 && (
        <div className="rounded-lg border border-zinc-800 bg-zinc-900/40 p-4 text-xs text-zinc-400">
          No token usage has been reported for this workspace yet.
        </div>
      )}

      {usage && usage.totals.turnCount > 0 && (
        <>
          <div className="grid grid-cols-2 gap-3 md:grid-cols-4">
            <TotalsTile label="Input tokens" value={formatTokens(usage.totals.inputTokens)} />
            <TotalsTile label="Output tokens" value={formatTokens(usage.totals.outputTokens)} />
            <TotalsTile label="Cache hit" value={`${cacheHitPercent(usage.totals).toFixed(0)}%`} />
            <TotalsTile label="Est. cost" value={formatCost(usage.totals.costUsd) ?? '—'} />
          </div>

          {usage.sessions.length > 0 && (
            <section className="rounded-lg border border-zinc-800 bg-zinc-900/40">
              <h2 className="border-b border-zinc-800 px-4 py-2 text-xs font-semibold uppercase tracking-wider text-zinc-400">
                Sessions
              </h2>
              <div className="overflow-x-auto">
                <table className="w-full text-left text-xs">
                  <thead className="text-[11px] text-zinc-500">
                    <tr>
                      <th className="px-4 py-2 font-medium">Session</th>
                      <th className="px-3 py-2 font-medium">Provider</th>
                      <th className="px-3 py-2 text-right font-medium">Input</th>
                      <th className="px-3 py-2 text-right font-medium">Output</th>
                      <th className="px-3 py-2 text-right font-medium">Cached</th>
                      <th className="px-4 py-2 text-right font-medium">Cost</th>
                    </tr>
                  </thead>
                  <tbody className="divide-y divide-zinc-800/70 text-zinc-300">
                    {usage.sessions.map((s) => (
                      <tr key={s.sessionId}>
                        <td className="max-w-[260px] truncate px-4 py-2" title={s.sessionLabel}>
                          {s.sessionLabel}
                        </td>
                        <td className="px-3 py-2 text-zinc-400">{s.provider}</td>
                        <td className="px-3 py-2 text-right font-mono">{formatTokens(s.totals.inputTokens)}</td>
                        <td className="px-3 py-2 text-right font-mono">{formatTokens(s.totals.outputTokens)}</td>
                        <td className="px-3 py-2 text-right font-mono">{formatTokens(s.totals.cacheReadTokens)}</td>
                        <td className="px-4 py-2 text-right font-mono">{formatCost(s.totals.costUsd) ?? '—'}</td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            </section>
          )}

          {usage.models.length > 0 && (
            <section className="rounded-lg border border-zinc-800 bg-zinc-900/40">
              <h2 className="border-b border-zinc-800 px-4 py-2 text-xs font-semibold uppercase tracking-wider text-zinc-400">
                Models
              </h2>
              <div className="overflow-x-auto">
                <table className="w-full text-left text-xs">
                  <thead className="text-[11px] text-zinc-500">
                    <tr>
                      <th className="px-4 py-2 font-medium">Model</th>
                      <th className="px-3 py-2 font-medium">Provider</th>
                      <th className="px-3 py-2 text-right font-medium">Tokens</th>
                      <th className="px-4 py-2 text-right font-medium">Cost</th>
                    </tr>
                  </thead>
                  <tbody className="divide-y divide-zinc-800/70 text-zinc-300">
                    {usage.models.map((m) => (
                      <tr key={`${m.provider}:${m.model}`}>
                        <td className="px-4 py-2 font-mono">{m.model}</td>
                        <td className="px-3 py-2 text-zinc-400">{m.provider}</td>
                        <td className="px-3 py-2 text-right font-mono">
                          {formatTokens(
                            m.totals.inputTokens +
                              m.totals.outputTokens +
                              m.totals.cacheReadTokens +
                              m.totals.cacheWriteTokens,
                          )}
                        </td>
                        <td className="px-4 py-2 text-right font-mono">{formatCost(m.totals.costUsd) ?? '—'}</td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            </section>
          )}

          <section className="rounded-lg border border-zinc-800 bg-zinc-900/40 p-4">
            <h2 className="text-xs font-semibold uppercase tracking-wider text-zinc-400">
              Last 14 days (UTC)
            </h2>
            {dailyMax > 0 ? (
              <div className="mt-3 flex h-28 items-end gap-1">
                {usage.daily.map((day, idx) => {
                  const tokens = totalPromptTokens(day.totals) + day.totals.outputTokens;
                  const height = dailyMax > 0 ? Math.max(0, (tokens / dailyMax) * 100) : 0;
                  const showLabel = idx % 3 === 0 || idx === usage.daily.length - 1;
                  return (
                    <div
                      key={day.date}
                      className="flex h-full min-w-0 flex-1 flex-col items-center justify-end gap-1"
                      title={`${day.date}: ${tokens} tokens`}
                    >
                      <div className="flex w-full flex-1 items-end">
                        <div
                          className="w-full rounded-t bg-indigo-500/70"
                          style={{ height: `${height}%`, minHeight: tokens > 0 ? '2px' : undefined }}
                        />
                      </div>
                      <span className="h-3 text-[9px] text-zinc-500">
                        {showLabel ? day.date.slice(5) : ''}
                      </span>
                    </div>
                  );
                })}
              </div>
            ) : (
              <p className="mt-2 text-xs text-zinc-500">No usage recorded yet.</p>
            )}
          </section>
        </>
      )}
    </div>
  );
}

function TotalsTile({ label, value }: { label: string; value: string }) {
  return (
    <div className="rounded-lg border border-zinc-800 bg-zinc-900/40 px-4 py-3">
      <div className="text-[11px] uppercase tracking-wider text-zinc-500">{label}</div>
      <div className="mt-1 text-lg font-semibold text-zinc-100">{value}</div>
    </div>
  );
}
