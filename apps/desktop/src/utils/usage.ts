import type { UsageTotalsDto } from '../types';

export function formatTokens(n: number): string {
  if (!Number.isFinite(n) || n <= 0) return '0';
  if (n < 1000) return String(Math.round(n));
  if (n < 1_000_000) {
    return `${(n / 1000).toFixed(1).replace(/\.0$/, '')}k`;
  }
  return `${(n / 1_000_000).toFixed(2).replace(/\.?0+$/, '')}M`;
}

export function formatCost(usd: number | null | undefined): string | null {
  if (usd === null || usd === undefined || !Number.isFinite(usd)) return null;
  if (usd === 0) return '$0.00';
  if (usd < 0.01) return '<$0.01';
  return `$${usd.toFixed(2)}`;
}

export function totalPromptTokens(totals: UsageTotalsDto): number {
  return totals.inputTokens + totals.cacheReadTokens + totals.cacheWriteTokens;
}

export function cacheHitPercent(totals: UsageTotalsDto): number {
  const prompt = totalPromptTokens(totals);
  if (prompt <= 0) return 0;
  return (totals.cacheReadTokens / prompt) * 100;
}

export function contextPercent(used: number, window: number): number {
  if (!Number.isFinite(used) || !Number.isFinite(window) || window <= 0) return 0;
  return Math.max(0, Math.min(100, (used / window) * 100));
}
