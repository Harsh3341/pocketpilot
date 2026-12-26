import { useEffect, useMemo, useRef, useState } from 'react';
import { ArrowDown, ArrowUp, CornerDownLeft, Search, X } from 'lucide-react';
import type { KeyboardEvent as ReactKeyboardEvent } from 'react';
import type { CenterTab } from '../store/useRuntimeStore';

export type PaletteAction = {
  id: string;
  label: string;
  description: string;
  keywords: string[];
  run: () => void;
};

type CommandPaletteProps = {
  open: boolean;
  actions: PaletteAction[];
  onClose: (restoreFocus: boolean) => void;
};

const tabs: { id: CenterTab; label: string; description: string; keywords: string[] }[] = [
  { id: 'home', label: 'Go to Home', description: 'Overview and recent work', keywords: ['overview', 'start'] },
  { id: 'chat', label: 'Go to Chat', description: 'Open the agent conversation', keywords: ['agent', 'conversation'] },
  { id: 'missions', label: 'Go to Missions', description: 'Plan and follow mission work', keywords: ['orchestration', 'tasks'] },
  { id: 'inbox', label: 'Go to Inbox', description: 'Review decisions and questions', keywords: ['approvals', 'attention'] },
  { id: 'review', label: 'Go to Review', description: 'Inspect changes and verification', keywords: ['diff', 'checks'] },
  { id: 'plan', label: 'Go to Plan', description: 'Review the active plan', keywords: ['tasks', 'steps'] },
];

function normalize(value: string): string {
  return value.toLocaleLowerCase().normalize('NFKD').replace(/[\u0300-\u036f]/g, '');
}

export function createNavigationActions(setActiveTab: (tab: CenterTab) => void): PaletteAction[] {
  return tabs.map((tab) => ({ ...tab, id: `navigate-${tab.id}`, run: () => setActiveTab(tab.id) }));
}

export function CommandPalette({ open, actions, onClose }: CommandPaletteProps) {
  const [query, setQuery] = useState('');
  const [activeIndex, setActiveIndex] = useState(0);
  const inputRef = useRef<HTMLInputElement>(null);
  const dialogRef = useRef<HTMLDivElement>(null);
  const selectedRef = useRef<HTMLLIElement>(null);

  const filteredActions = useMemo(() => {
    const needle = normalize(query.trim());
    if (!needle) return actions;
    return actions.filter((action) => normalize(`${action.label} ${action.description} ${action.keywords.join(' ')}`).includes(needle));
  }, [actions, query]);

  useEffect(() => {
    if (!open) return;
    setQuery('');
    setActiveIndex(0);
    requestAnimationFrame(() => inputRef.current?.focus());
  }, [open]);

  useEffect(() => {
    if (!open) return;
    const active = Math.min(activeIndex, Math.max(0, filteredActions.length - 1));
    if (active !== activeIndex) setActiveIndex(active);
  }, [activeIndex, filteredActions.length, open]);

  useEffect(() => {
    if (open) selectedRef.current?.scrollIntoView({ block: 'nearest' });
  }, [open, activeIndex, query]);

  if (!open) return null;

  const runActive = () => {
    const action = filteredActions[activeIndex];
    if (!action) return;
    action.run();
    onClose(false);
  };

  const onKeyDown = (event: ReactKeyboardEvent<HTMLDivElement>) => {
    if (event.key === 'Escape') {
      event.preventDefault();
      event.stopPropagation();
      onClose(true);
    } else if (event.key === 'ArrowDown') {
      event.preventDefault();
      setActiveIndex((index) => filteredActions.length ? (index + 1) % filteredActions.length : 0);
    } else if (event.key === 'ArrowUp') {
      event.preventDefault();
      setActiveIndex((index) => filteredActions.length ? (index - 1 + filteredActions.length) % filteredActions.length : 0);
    } else if (event.key === 'Enter') {
      event.preventDefault();
      runActive();
    } else if (event.key === 'Tab') {
      const focusable = dialogRef.current?.querySelectorAll<HTMLElement>(
        'input:not([disabled]), button:not([disabled]), [tabindex]:not([tabindex="-1"])',
      );
      if (!focusable?.length) return;
      const first = focusable[0];
      const last = focusable[focusable.length - 1];
      if (event.shiftKey && document.activeElement === first) {
        event.preventDefault();
        last.focus();
      } else if (!event.shiftKey && document.activeElement === last) {
        event.preventDefault();
        first.focus();
      }
    }
  };

  return (
    <div className="fixed inset-0 z-[80] flex items-start justify-center bg-black/60 px-4 pt-[12vh]" onMouseDown={(event) => {
      if (event.target === event.currentTarget) onClose(true);
    }}>
      <div
        ref={dialogRef}
        role="dialog"
        aria-modal="true"
        aria-labelledby="command-palette-title"
        className="w-full max-w-xl overflow-hidden rounded-xl border border-zinc-700 bg-zinc-900 shadow-2xl"
        onKeyDown={onKeyDown}
      >
        <h2 id="command-palette-title" className="sr-only">Command palette</h2>
        <div className="flex items-center gap-2 border-b border-zinc-800 px-3">
          <Search className="h-4 w-4 shrink-0 text-zinc-400" aria-hidden="true" />
          <input
            ref={inputRef}
            role="combobox"
            aria-label="Search commands"
            aria-expanded="true"
            aria-controls="command-palette-results"
            aria-activedescendant={filteredActions[activeIndex] ? `command-palette-option-${filteredActions[activeIndex].id}` : undefined}
            autoComplete="off"
            value={query}
            onChange={(event) => { setQuery(event.target.value); setActiveIndex(0); }}
            placeholder="Search views and actions…"
            className="min-w-0 flex-1 bg-transparent py-3 text-sm text-zinc-100 outline-none placeholder:text-zinc-500"
          />
          <button type="button" onClick={() => onClose(true)} aria-label="Close command palette" className="rounded p-1 text-zinc-400 hover:bg-zinc-800 hover:text-white">
            <X className="h-4 w-4" />
          </button>
        </div>
        <ul id="command-palette-results" role="listbox" aria-label="Commands" className="max-h-[min(55vh,28rem)] overflow-y-auto p-1.5">
          {filteredActions.length ? filteredActions.map((action, index) => (
            <li key={action.id} ref={index === activeIndex ? selectedRef : undefined} id={`command-palette-option-${action.id}`} role="option" aria-selected={index === activeIndex}>
              <button
                type="button"
                tabIndex={-1}
                onMouseEnter={() => setActiveIndex(index)}
                onClick={() => {
                  action.run();
                  onClose(false);
                }}
                className={`flex w-full items-center justify-between gap-3 rounded-lg px-3 py-2 text-left ${index === activeIndex ? 'bg-indigo-500/20 text-white' : 'text-zinc-200 hover:bg-zinc-800'}`}
              >
                <span className="min-w-0">
                  <span className="block text-sm font-medium">{action.label}</span>
                  <span className="mt-0.5 block truncate text-xs text-zinc-400">{action.description}</span>
                </span>
                {index === activeIndex && <CornerDownLeft className="h-3.5 w-3.5 shrink-0 text-zinc-400" aria-hidden="true" />}
              </button>
            </li>
          )) : <li role="presentation" className="px-3 py-7 text-center text-sm text-zinc-400">No matching commands</li>}
        </ul>
        <div className="flex items-center gap-3 border-t border-zinc-800 px-3 py-2 text-[10px] text-zinc-500" aria-hidden="true">
          <span className="inline-flex items-center gap-1"><ArrowUp className="h-3 w-3" /><ArrowDown className="h-3 w-3" /> move</span>
          <span><CornerDownLeft className="mr-1 inline h-3 w-3" />open</span>
          <span>Esc close</span>
        </div>
      </div>
    </div>
  );
}
