import { useEffect, useMemo, useRef, useState } from 'react';
import { Search } from 'lucide-react';
import type { FileEntryDto } from '../types';

type Props = {
  open: boolean;
  cwd: string | null;
  onClose: () => void;
  onOpen: (path: string) => void;
};

/** Searches the same filtered workspace tree used by the file explorer. */
export function WorkspaceFilePicker({ open, cwd, onClose, onOpen }: Props) {
  const [query, setQuery] = useState('');
  const [files, setFiles] = useState<string[]>([]);
  const [loading, setLoading] = useState(false);
  const [limited, setLimited] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [index, setIndex] = useState(0);
  const input = useRef<HTMLInputElement>(null);
  const selected = useRef<HTMLLIElement>(null);

  useEffect(() => {
    if (!open) return;
    setQuery('');
    setIndex(0);
    setFiles([]);
    setLimited(false);
    setError(null);
    const frame = requestAnimationFrame(() => input.current?.focus());
    return () => cancelAnimationFrame(frame);
  }, [open, cwd]);

  useEffect(() => {
    if (!open || !cwd || !window.pocketpilot) {
      setLoading(false);
      return;
    }
    const bridge = window.pocketpilot;
    let cancelled = false;
    setLoading(true);
    const scan = async () => {
      const queue: { path: string; depth: number }[] = [{ path: '', depth: 0 }];
      const seen = new Set<string>();
      const found: string[] = [];
      let directories = 0;
      while (queue.length && !cancelled && directories < 300 && found.length < 10000) {
        const batch = queue.splice(0, Math.min(6, 300 - directories));
        directories += batch.length;
        const entries = await Promise.all(batch.map(async ({ path, depth }) => {
          try {
            return { depth, entries: await bridge.call<FileEntryDto[]>('files.tree', { cwd, relativePath: path || undefined }) };
          } catch (err) {
            if (!path) throw err;
            return { depth, entries: [] };
          }
        }));
        if (cancelled) return;
        for (const group of entries) {
          for (const entry of group.entries) {
            if (seen.has(entry.relativePath)) continue;
            seen.add(entry.relativePath);
            if (entry.isDirectory) {
              if (group.depth < 12) queue.push({ path: entry.relativePath, depth: group.depth + 1 });
              else setLimited(true);
            } else if (found.length < 10000) found.push(entry.relativePath);
          }
        }
        setFiles([...found]);
      }
      if (!cancelled && (queue.length || found.length >= 10000)) setLimited(true);
    };
    void scan().catch((err) => {
      if (!cancelled) setError(err instanceof Error ? err.message : String(err));
    }).finally(() => { if (!cancelled) setLoading(false); });
    return () => { cancelled = true; };
  }, [open, cwd]);

  const matches = useMemo(() => {
    const needle = query.trim().toLowerCase().replaceAll('\\', '/');
    const words = needle.split(/\s+/).filter(Boolean);
    return files.filter((path) => words.every((word) => path.toLowerCase().includes(word)))
      .sort((a, b) => {
        const aName = a.split('/').at(-1)!.toLowerCase();
        const bName = b.split('/').at(-1)!.toLowerCase();
        return Number(bName.startsWith(needle)) - Number(aName.startsWith(needle)) ||
          a.length - b.length || a.localeCompare(b);
      }).slice(0, 100);
  }, [files, query]);

  useEffect(() => { selected.current?.scrollIntoView({ block: 'nearest' }); }, [index, query]);
  useEffect(() => { if (index >= matches.length) setIndex(Math.max(0, matches.length - 1)); }, [index, matches.length]);

  if (!open) return null;
  return <div className="fixed inset-0 z-[80] flex items-start justify-center bg-black/60 px-4 pt-[12vh]" onMouseDown={(event) => {
    if (event.target === event.currentTarget) onClose();
  }}>
    <div role="dialog" aria-modal="true" aria-label="Open workspace file" className="w-full max-w-xl overflow-hidden rounded-xl border border-zinc-700 bg-zinc-900 shadow-2xl"
      onKeyDown={(event) => {
        if (event.key === 'Escape') { event.preventDefault(); event.stopPropagation(); onClose(); }
        else if (event.key === 'ArrowDown' || event.key === 'ArrowUp') {
          event.preventDefault();
          const delta = event.key === 'ArrowDown' ? 1 : -1;
          setIndex((current) => matches.length ? (current + delta + matches.length) % matches.length : 0);
        } else if (event.key === 'Enter' && matches[index]) {
          event.preventDefault(); onOpen(matches[index]);
        } else if (event.key === 'Tab') { event.preventDefault(); input.current?.focus(); }
      }}>
      <div className="flex items-center gap-2 border-b border-zinc-800 px-3">
        <Search className="h-4 w-4 text-zinc-400" aria-hidden="true" />
        <input ref={input} role="combobox" aria-label="Search workspace files" aria-expanded="true" aria-controls="workspace-file-results"
          aria-activedescendant={matches[index] ? `workspace-file-${index}` : undefined}
          value={query} onChange={(event) => { setQuery(event.target.value); setIndex(0); }}
          placeholder="Search files by path…" className="min-w-0 flex-1 bg-transparent py-3 text-sm text-zinc-100 outline-none" />
      </div>
      <ul id="workspace-file-results" role="listbox" aria-label="Workspace files" className="max-h-[55vh] overflow-auto p-1.5">
        {matches.map((path, i) => <li key={path} id={`workspace-file-${i}`} ref={i === index ? selected : undefined} role="option" aria-selected={i === index}>
          <button type="button" tabIndex={-1} onMouseEnter={() => setIndex(i)} onClick={() => onOpen(path)}
            className={`w-full break-all rounded px-3 py-2 text-left font-mono text-xs ${i === index ? 'bg-indigo-500/20 text-white' : 'text-zinc-300'}`}>{path}</button>
        </li>)}
        {!matches.length && <li className="p-4 text-center text-xs text-zinc-400">
          {!cwd ? 'Open a session to search its workspace.' : loading ? 'Searching workspace…' : error || 'No matching files.'}
        </li>}
      </ul>
      <p className="border-t border-zinc-800 px-3 py-2 text-[10px] text-zinc-400">
        {loading ? 'Scanning workspace…' : limited ? 'Search limit reached. Results may be incomplete.' : '↑ ↓ select · Enter open · Esc close'}
      </p>
    </div>
  </div>;
}
