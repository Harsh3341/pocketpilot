import { useRef, useState } from 'react';

type HistoryEvent = {
  sequence: number;
  kind: string;
  status: string;
  message: string;
  createdAt: string;
};

const PAGE_SIZE = 50;

export function MissionHistory({ goal, events }: { goal: string; events: HistoryEvent[] }) {
  // A sequence boundary keeps older pages stable as new events arrive.
  const [before, setBefore] = useState<number | null>(null);
  const rangeRef = useRef<HTMLParagraphElement>(null);
  const boundaryIndex = before === null ? -1 : events.findIndex((event) => event.sequence >= before);
  const end = boundaryIndex < 0 ? events.length : boundaryIndex;
  const start = Math.max(0, end - PAGE_SIZE);
  const page = events.slice(start, end);
  const showPage = (boundary: number | null) => {
    setBefore(boundary);
    requestAnimationFrame(() => rangeRef.current?.focus());
  };
  const older = () => { if (start > 0) showPage(events[start].sequence); };
  const newer = () => {
    const nextEnd = Math.min(events.length, end + PAGE_SIZE);
    showPage(nextEnd === events.length ? null : events[nextEnd].sequence);
  };

  return <details className="mt-3 border-t border-[var(--border-subtle)] pt-3" open>
    <summary className="cursor-pointer text-xs font-medium text-[var(--content-secondary)] focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-[var(--focus-ring)]">
      Mission history <span className="ml-1 text-[10px]">({events.length})</span>
    </summary>
    <nav aria-label="Mission history pages" className="mt-2 flex flex-wrap items-center gap-2 text-xs">
      <button type="button" disabled={start === 0} onClick={older}
        className="rounded border border-[var(--border-subtle)] px-2 py-1 focus-visible:ring-2 focus-visible:ring-[var(--focus-ring)] disabled:opacity-40">Older</button>
      <button type="button" disabled={before === null} onClick={newer}
        className="rounded border border-[var(--border-subtle)] px-2 py-1 focus-visible:ring-2 focus-visible:ring-[var(--focus-ring)] disabled:opacity-40">Newer</button>
      {before !== null && <button type="button" onClick={() => showPage(null)}
        className="rounded border border-[var(--border-subtle)] px-2 py-1 focus-visible:ring-2 focus-visible:ring-[var(--focus-ring)]">Latest</button>}
      <p ref={rangeRef} tabIndex={-1} className="text-[var(--content-secondary)] focus-visible:outline focus-visible:outline-2 focus-visible:outline-[var(--focus-ring)]">
        Events {page.length ? start + 1 : 0}–{end} of {events.length}
      </p>
    </nav>
    <ol start={start + 1} aria-label={`Mission history for ${goal}`} className="mt-3 space-y-3 border-l border-[var(--border-subtle)] pl-3">
      {page.map((event) => {
        const date = new Date(event.createdAt);
        return <li key={event.sequence} className="relative min-w-0 pl-2">
          <span aria-hidden="true" className="absolute -left-[0.94rem] top-1.5 h-2 w-2 rounded-full bg-[var(--brand)] ring-2 ring-[var(--surface-raised)]" />
          <div className="flex flex-wrap items-baseline gap-x-2 gap-y-1">
            <span className="text-xs font-medium">{event.kind.replace(/([a-z0-9])([A-Z])/g, '$1 $2')}</span>
            <span className="rounded-full border border-[var(--border-subtle)] px-1.5 py-0.5 text-[11px] text-[var(--content-secondary)]">{event.status}</span>
            <time dateTime={event.createdAt} className="ml-auto text-[11px] text-[var(--content-secondary)]">
              {Number.isNaN(date.getTime()) ? event.createdAt : date.toLocaleString()}
            </time>
          </div>
          <p className="mt-1 break-words text-xs leading-relaxed text-[var(--content-secondary)]">{event.message}</p>
        </li>;
      })}
    </ol>
  </details>;
}
