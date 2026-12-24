import { useState } from 'react';
import {
  FolderOpen,
  Inbox,
  Landmark,
  Link2,
  Plus,
  ChevronDown,
  Bot,
  Circle,
  Trash2,
  Check,
  X,
} from 'lucide-react';
import { useRuntimeStore } from '../store/useRuntimeStore';
import type { SessionDto } from '../types';
import { formatProviderBadge } from '../utils/providers';

export function Sidebar() {
  const {
    workspaces,
    sessions,
    activeSessionId,
    activeTab,
    pendingDecisions,
    selectSession,
    deleteSession,
    setActiveTab,
    setShowNewTaskModal,
    ensureWorkspace,
  } = useRuntimeStore();

  const [confirmDeleteId, setConfirmDeleteId] = useState<string | null>(null);

  const pendingBySession = new Set(
    pendingDecisions.map((d) => d.sessionId).filter(Boolean),
  );

  const sessionsByWorkspace = new Map<string, SessionDto[]>();
  for (const s of sessions) {
    const list = sessionsByWorkspace.get(s.workspaceId) ?? [];
    list.push(s);
    sessionsByWorkspace.set(s.workspaceId, list);
  }

  const handleOpenFolder = async () => {
    const folder = await window.pocketpilot?.pickFolder();
    if (!folder) return;
    const ws = await ensureWorkspace(folder);
    if (ws) setShowNewTaskModal(true);
  };

  return (
    <aside className="flex h-full w-60 shrink-0 flex-col border-r border-zinc-800 bg-zinc-950/95">
      <div className="flex items-center justify-between px-3 py-2.5">
        <span className="text-[11px] font-semibold tracking-wider text-zinc-400">
          WORKSPACES
        </span>
        <div className="flex items-center gap-1">
          <button
            onClick={handleOpenFolder}
            title="Open Folder"
            className="rounded p-1 text-zinc-400 hover:bg-zinc-800 hover:text-zinc-100"
          >
            <FolderOpen className="h-3.5 w-3.5" />
          </button>
          <button
            onClick={() => setShowNewTaskModal(true)}
            title="New Task"
            className="rounded p-1 text-zinc-400 hover:bg-zinc-800 hover:text-zinc-100"
          >
            <Plus className="h-3.5 w-3.5" />
          </button>
        </div>
      </div>

      <div className="flex-1 overflow-y-auto px-2 pb-3">
        {workspaces.length === 0 && sessions.length === 0 ? (
          <div className="mt-4 rounded-lg border border-dashed border-zinc-800 p-3 text-center">
            <p className="text-xs text-zinc-400">No workspaces yet</p>
            <button
              onClick={handleOpenFolder}
              className="mt-2 inline-flex items-center gap-1.5 rounded bg-indigo-600 px-2.5 py-1 text-xs font-medium text-white hover:bg-indigo-500"
            >
              <FolderOpen className="h-3.5 w-3.5" />
              Open Project
            </button>
          </div>
        ) : (
          workspaces.map((ws) => {
            const wsSessions = sessionsByWorkspace.get(ws.id) ?? [];
            return (
              <div key={ws.id} className="mb-3">
                <div className="flex items-center gap-1.5 px-1.5 py-1 text-xs font-medium text-zinc-300">
                  <ChevronDown className="h-3.5 w-3.5 text-zinc-500" />
                  <span className="truncate" title={ws.rootPath}>
                    {ws.name}
                  </span>
                </div>
                <div className="mt-0.5 space-y-0.5 pl-2">
                  {wsSessions.length === 0 ? (
                    <div className="px-2 py-1 text-[11px] text-zinc-500">
                      No sessions
                    </div>
                  ) : (
                    wsSessions.map((session) => {
                      const isActive =
                        session.id === activeSessionId &&
                        activeTab !== 'inbox' &&
                        activeTab !== 'agents' &&
                        activeTab !== 'village' &&
                        activeTab !== 'connections';
                      const hasPending = pendingBySession.has(session.id);
                      const dotClass = hasPending
                        ? 'fill-amber-400 text-amber-400'
                        : session.status === 'Running'
                          ? 'fill-emerald-400 text-emerald-400'
                          : 'fill-zinc-600 text-zinc-600';

                      const isConfirmingDelete = confirmDeleteId === session.id;

                      return (
                        <div
                          key={session.id}
                          className={`group flex w-full items-center gap-1 rounded-md px-2 py-1.5 text-xs transition ${
                            isActive
                              ? 'bg-zinc-800/90 text-zinc-100'
                              : 'text-zinc-400 hover:bg-zinc-900 hover:text-zinc-200'
                          }`}
                        >
                          <button
                            onClick={() => {
                              setConfirmDeleteId(null);
                              void selectSession(session.id);
                            }}
                            className="flex min-w-0 flex-1 items-center gap-2 text-left"
                          >
                            <Circle className={`h-2 w-2 shrink-0 ${dotClass}`} />
                            <span className="flex-1 truncate">{session.title}</span>
                          </button>

                          {isConfirmingDelete ? (
                            <div className="flex shrink-0 items-center gap-0.5">
                              <button
                                onClick={(e) => {
                                  e.stopPropagation();
                                  setConfirmDeleteId(null);
                                  void deleteSession(session.id);
                                }}
                                title="Confirm delete chat"
                                className="rounded p-0.5 text-rose-400 hover:bg-rose-500/20 hover:text-rose-200"
                              >
                                <Check className="h-3 w-3" />
                              </button>
                              <button
                                onClick={(e) => {
                                  e.stopPropagation();
                                  setConfirmDeleteId(null);
                                }}
                                title="Cancel"
                                className="rounded p-0.5 text-zinc-400 hover:bg-zinc-800 hover:text-zinc-100"
                              >
                                <X className="h-3 w-3" />
                              </button>
                            </div>
                          ) : (
                            <>
                              <span className="shrink-0 rounded bg-zinc-900 px-1 py-0.5 text-[10px] uppercase text-zinc-500">
                                {formatProviderBadge(session.provider)}
                              </span>
                              <button
                                onClick={(e) => {
                                  e.stopPropagation();
                                  setConfirmDeleteId(session.id);
                                }}
                                title="Delete chat"
                                className="shrink-0 rounded p-0.5 text-zinc-500 opacity-0 transition hover:bg-zinc-800 hover:text-rose-400 group-hover:opacity-100 focus:opacity-100"
                              >
                                <Trash2 className="h-3 w-3" />
                              </button>
                            </>
                          )}
                        </div>
                      );
                    })
                  )}
                </div>
              </div>
            );
          })
        )}
      </div>

      <div className="border-t border-zinc-800 p-2 space-y-0.5">
        <button
          onClick={() => setActiveTab('inbox')}
          className={`flex w-full items-center justify-between rounded-md px-2.5 py-1.5 text-xs font-medium transition ${
            activeTab === 'inbox'
              ? 'bg-zinc-800 text-zinc-100'
              : 'text-zinc-400 hover:bg-zinc-900 hover:text-zinc-200'
          }`}
        >
          <span className="flex items-center gap-2">
            <Inbox className="h-3.5 w-3.5" />
            Inbox
          </span>
          {pendingDecisions.length > 0 && (
            <span className="rounded-full bg-amber-500/20 px-1.5 py-0.5 text-[10px] font-semibold text-amber-300">
              {pendingDecisions.length}
            </span>
          )}
        </button>

        <button
          onClick={() => setActiveTab('village')}
          className={`flex w-full items-center gap-2 rounded-md px-2.5 py-1.5 text-xs font-medium transition ${
            activeTab === 'village'
              ? 'bg-amber-500/20 text-amber-200'
              : 'text-zinc-400 hover:bg-zinc-900 hover:text-zinc-200'
          }`}
        >
          <Landmark className="h-3.5 w-3.5 text-amber-400" />
          Agent Village
        </button>

        <button
          onClick={() => setActiveTab('agents')}
          className={`flex w-full items-center gap-2 rounded-md px-2.5 py-1.5 text-xs font-medium transition ${
            activeTab === 'agents'
              ? 'bg-zinc-800 text-zinc-100'
              : 'text-zinc-400 hover:bg-zinc-900 hover:text-zinc-200'
          }`}
        >
          <Bot className="h-3.5 w-3.5" />
          Agents
        </button>

        <button
          onClick={() => setActiveTab('connections')}
          className={`flex w-full items-center gap-2 rounded-md px-2.5 py-1.5 text-xs font-medium transition ${
            activeTab === 'connections'
              ? 'bg-zinc-800 text-zinc-100'
              : 'text-zinc-400 hover:bg-zinc-900 hover:text-zinc-200'
          }`}
        >
          <Link2 className="h-3.5 w-3.5" />
          Connections
        </button>
      </div>
    </aside>
  );
}
