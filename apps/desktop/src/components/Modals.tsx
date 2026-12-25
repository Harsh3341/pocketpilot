import { useEffect, useState } from 'react';
import { FolderOpen, Search, X } from 'lucide-react';
import { useRuntimeStore } from '../store/useRuntimeStore';
import { formatProviderName } from '../utils/providers';

export function NewTaskModal() {
  const {
    showNewTaskModal,
    setShowNewTaskModal,
    status,
    workspaces,
    createSession,
    newTaskWorkspacePath,
  } = useRuntimeStore();

  const availableProviders = status?.providers?.length
    ? status.providers
    : ['claude', 'codex', 'antigravity'];
  const defaultProvider = availableProviders.find((p) => p === 'claude') ?? availableProviders.find((p) => p === 'codex') ?? availableProviders[0] ?? 'claude';
  const [provider, setProvider] = useState<string>(defaultProvider);
  const [cwd, setCwd] = useState(workspaces[0]?.rootPath ?? '');
  const [title, setTitle] = useState('');
  const [creating, setCreating] = useState(false);

  useEffect(() => {
    if (showNewTaskModal) setCwd(newTaskWorkspacePath ?? workspaces[0]?.rootPath ?? '');
  }, [showNewTaskModal, newTaskWorkspacePath, workspaces]);

  if (!showNewTaskModal) return null;

  const handleBrowse = async () => {
    const folder = await window.pocketpilot?.pickFolder();
    if (folder) setCwd(folder);
  };

  const handleCreate = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!cwd.trim()) return;
    setCreating(true);
    const created = await createSession(provider, cwd.trim(), title.trim());
    setCreating(false);
    if (created) {
      setTitle('');
      setShowNewTaskModal(false);
    }
  };

  return (
    <div className="fixed inset-0 z-50 flex items-center justify-center bg-black/70 p-4">
      <form
        onSubmit={handleCreate}
        className="w-full max-w-md rounded-xl border border-zinc-800 bg-zinc-950 p-5 shadow-2xl space-y-4"
      >
        <div className="flex items-center justify-between">
          <h3 className="text-sm font-semibold text-zinc-100">New Agent Task</h3>
          <button
            type="button"
            onClick={() => setShowNewTaskModal(false)}
            className="rounded p-1 text-zinc-400 hover:bg-zinc-800 hover:text-zinc-100"
          >
            <X className="h-4 w-4" />
          </button>
        </div>

        <div className="space-y-1.5">
          <label className="text-xs font-medium text-zinc-400">Agent Provider</label>
          <div className="grid grid-cols-3 gap-2">
            {availableProviders.map((p) => (
              <button
                key={p}
                type="button"
                onClick={() => setProvider(p)}
                className={`rounded-lg border px-3 py-2 text-xs font-medium transition ${
                  provider === p
                    ? 'border-indigo-500 bg-indigo-600/20 text-indigo-200'
                    : 'border-zinc-800 bg-zinc-900 text-zinc-400 hover:border-zinc-700'
                }`}
              >
                {formatProviderName(p)}
              </button>
            ))}
          </div>
        </div>

        <div className="space-y-1.5">
          <label className="text-xs font-medium text-zinc-400">Project Folder</label>
          <div className="flex gap-2">
            <input
              type="text"
              value={cwd}
              onChange={(e) => setCwd(e.target.value)}
              placeholder="E:\Projects\MyRepo"
              required
              className="flex-1 rounded-lg border border-zinc-800 bg-zinc-900 px-3 py-1.5 text-xs text-zinc-100 placeholder-zinc-500 focus:border-indigo-500 focus:outline-none"
            />
            <button
              type="button"
              onClick={() => void handleBrowse()}
              className="inline-flex items-center gap-1 rounded-lg border border-zinc-800 bg-zinc-900 px-2.5 py-1.5 text-xs text-zinc-300 hover:bg-zinc-800"
            >
              <FolderOpen className="h-3.5 w-3.5" />
              Browse
            </button>
          </div>
          {workspaces.length > 0 && (
            <div className="flex flex-wrap gap-1 pt-1">
              {workspaces.map((ws) => (
                <button
                  key={ws.id}
                  type="button"
                  onClick={() => setCwd(ws.rootPath)}
                  className="rounded bg-zinc-900 px-2 py-0.5 text-[11px] text-zinc-400 hover:bg-zinc-800 hover:text-zinc-200"
                >
                  {ws.name}
                </button>
              ))}
            </div>
          )}
        </div>

        <div className="space-y-1.5">
          <label className="text-xs font-medium text-zinc-400">Task Title (optional)</label>
          <input
            type="text"
            value={title}
            onChange={(e) => setTitle(e.target.value)}
            placeholder="e.g. Fix authentication bug"
            className="w-full rounded-lg border border-zinc-800 bg-zinc-900 px-3 py-1.5 text-xs text-zinc-100 placeholder-zinc-500 focus:border-indigo-500 focus:outline-none"
          />
        </div>

        <div className="flex justify-end gap-2 pt-2">
          <button
            type="button"
            onClick={() => setShowNewTaskModal(false)}
            className="rounded-lg bg-zinc-900 px-3 py-1.5 text-xs text-zinc-300 hover:bg-zinc-800"
          >
            Cancel
          </button>
          <button
            type="submit"
            disabled={creating || !cwd.trim()}
            className="rounded-lg bg-indigo-600 px-3.5 py-1.5 text-xs font-medium text-white hover:bg-indigo-500 disabled:opacity-50"
          >
            {creating ? 'Starting...' : 'Create Task'}
          </button>
        </div>
      </form>
    </div>
  );
}

export function SearchModal() {
  const {
    showSearchModal,
    setShowSearchModal,
    sessions,
    selectSession,
    setActiveTab,
    setShowNewTaskModal,
  } = useRuntimeStore();
  const [query, setQuery] = useState('');

  if (!showSearchModal) return null;

  const q = query.trim().toLowerCase();
  const filteredSessions = sessions.filter(
    (s) =>
      !q ||
      s.title.toLowerCase().includes(q) ||
      s.cwd.toLowerCase().includes(q) ||
      s.provider.toLowerCase().includes(q),
  );

  return (
    <div
      className="fixed inset-0 z-50 flex items-start justify-center bg-black/70 pt-24 p-4"
      onClick={() => setShowSearchModal(false)}
    >
      <div
        className="w-full max-w-lg rounded-xl border border-zinc-800 bg-zinc-950 shadow-2xl overflow-hidden"
        onClick={(e) => e.stopPropagation()}
      >
        <div className="flex items-center gap-2 border-b border-zinc-800 px-3 py-2.5">
          <Search className="h-4 w-4 text-zinc-500" />
          <input
            autoFocus
            value={query}
            onChange={(e) => setQuery(e.target.value)}
            placeholder="Jump to session or run a command..."
            className="flex-1 bg-transparent text-sm text-zinc-100 placeholder-zinc-500 focus:outline-none"
          />
          <button
            onClick={() => setShowSearchModal(false)}
            className="text-xs text-zinc-500 hover:text-zinc-300"
          >
            ESC
          </button>
        </div>

        <div className="max-h-72 overflow-y-auto p-2 space-y-1">
          <button
            onClick={() => {
              setShowSearchModal(false);
              setShowNewTaskModal(true);
            }}
            className="flex w-full items-center justify-between rounded-md px-3 py-2 text-left text-xs text-indigo-300 hover:bg-zinc-900"
          >
            <span>+ New Agent Task</span>
            <span className="text-[10px] text-zinc-500">Command</span>
          </button>
          <button
            onClick={() => {
              setShowSearchModal(false);
              setActiveTab('inbox');
            }}
            className="flex w-full items-center justify-between rounded-md px-3 py-2 text-left text-xs text-zinc-300 hover:bg-zinc-900"
          >
            <span>Open Universal Inbox</span>
            <span className="text-[10px] text-zinc-500">View</span>
          </button>
          <button
            onClick={() => {
              setShowSearchModal(false);
              setActiveTab('connections');
            }}
            className="flex w-full items-center justify-between rounded-md px-3 py-2 text-left text-xs text-zinc-300 hover:bg-zinc-900"
          >
            <span>Open Connections & Runtime</span>
            <span className="text-[10px] text-zinc-500">View</span>
          </button>

          {filteredSessions.length > 0 && (
            <div className="pt-2">
              <div className="px-3 pb-1 text-[10px] font-semibold uppercase tracking-wider text-zinc-500">
                Sessions
              </div>
              {filteredSessions.map((s) => (
                <button
                  key={s.id}
                  onClick={() => {
                    setShowSearchModal(false);
                    void selectSession(s.id);
                  }}
                  className="flex w-full items-center justify-between rounded-md px-3 py-2 text-left text-xs text-zinc-200 hover:bg-zinc-900"
                >
                  <span className="truncate">{s.title}</span>
                  <span className="text-[10px] text-zinc-500 font-mono">
                    {s.provider} · #{s.shortId}
                  </span>
                </button>
              ))}
            </div>
          )}
        </div>
      </div>
    </div>
  );
}
