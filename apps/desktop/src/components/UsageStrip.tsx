import type { SessionUsageDto, TurnUsageDto } from '../types';
import { cacheHitPercent, contextPercent, formatCost, formatTokens } from '../utils/usage';

interface UsageStripProps {
  sessionUsage: SessionUsageDto | null;
  liveUsage: TurnUsageDto | null;
}

export function UsageStrip({ sessionUsage, liveUsage }: UsageStripProps) {
  if (!sessionUsage?.totals.turnCount && !liveUsage) return null;

  const inputTokens = (sessionUsage?.totals.inputTokens ?? 0) + (liveUsage?.inputTokens ?? 0);
  const outputTokens = (sessionUsage?.totals.outputTokens ?? 0) + (liveUsage?.outputTokens ?? 0);
  const cacheReadTokens = (sessionUsage?.totals.cacheReadTokens ?? 0) + (liveUsage?.cacheReadTokens ?? 0);
  const cacheWriteTokens = (sessionUsage?.totals.cacheWriteTokens ?? 0) + (liveUsage?.cacheWriteTokens ?? 0);

  const costValues = [sessionUsage?.totals.costUsd, liveUsage?.costUsd].filter(
    (value): value is number => value !== null && value !== undefined && Number.isFinite(value),
  );
  const costUsd = costValues.length > 0 ? costValues.reduce((sum, value) => sum + value, 0) : null;
  const costText = formatCost(costUsd);

  const currentUsage = liveUsage ?? sessionUsage;
  const contextUsed = currentUsage?.contextUsedTokens ?? null;
  const contextWindow = currentUsage?.contextWindowTokens ?? null;
  const hasContext = contextUsed !== null && contextWindow !== null && contextWindow > 0;
  const pct = hasContext ? contextPercent(contextUsed, contextWindow) : 0;

  const cachePct = cacheHitPercent({
    inputTokens,
    outputTokens,
    cacheReadTokens,
    cacheWriteTokens,
    costUsd,
    turnCount: sessionUsage?.totals.turnCount ?? 0,
  });

  return (
    <div className="border-t border-zinc-800 bg-zinc-950/80 px-4 py-1.5 text-[11px] text-zinc-400 flex flex-wrap items-center gap-x-3 gap-y-1">
      {hasContext && (
        <span className="inline-flex items-center gap-2">
          <span className="h-1 w-24 overflow-hidden rounded-full bg-zinc-800">
            <span
              className="block h-full rounded-full bg-indigo-500"
              style={{ width: `${pct}%` }}
            />
          </span>
          <span>
            {formatTokens(contextUsed)}/{formatTokens(contextWindow)} ({pct.toFixed(0)}%)
          </span>
        </span>
      )}
      <span>
        {formatTokens(inputTokens)} in · {formatTokens(outputTokens)} out
      </span>
      {cacheReadTokens > 0 && (
        <span>
          {formatTokens(cacheReadTokens)} cached ({cachePct.toFixed(0)}%)
        </span>
      )}
      {costText && <span>{costText} est.</span>}
    </div>
  );
}
