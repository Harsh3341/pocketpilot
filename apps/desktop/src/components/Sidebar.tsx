import { useEffect, useRef, useState } from 'react';
import {
  BarChart3,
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
  Pencil,
  X,
  Workflow,
  ListTodo,
  House,
} from 'lucide-react';
import { useRuntimeStore } from '../store/useRuntimeStore';
import type { SessionDto, WorkspaceDto } from '../types';
import { formatProviderBadge } from '../utils/providers';
import { readWorkspaceLayoutValue, writeWorkspaceLayoutValue } from '../utils/workspaceLayout';

const SIDEBAR_WIDTH_STORAGE_KEY = 'pocketpilot.sidebar.width';
const DEFAULT_SIDEBAR_WIDTH = 240;
const MIN_SIDEBAR_WIDTH = 180;
const MAX_SIDEBAR_WIDTH = 480;

function clampSidebarWidth(width: number): number {
  const maxAllowed =
    typeof window !== 'undefined'
      ? Math.max(MIN_SIDEBAR_WIDTH, Math.min(MAX_SIDEBAR_WIDTH, window.innerWidth - 360))
      : MAX_SIDEBAR_WIDTH;
  return Math.max(MIN_SIDEBAR_WIDTH, Math.min(maxAllowed, Math.round(width)));
}

function loadSavedSidebarWidth(workspaceId?: string | null): number {
  try {
    const raw = readWorkspaceLayoutValue(workspaceId, 'sidebar.width', SIDEBAR_WIDTH_STORAGE_KEY);
    if (!raw) return DEFAULT_SIDEBAR_WIDTH;
    const parsed = Number(raw);
    return Number.isFinite(parsed) ? clampSidebarWidth(parsed) : DEFAULT_SIDEBAR_WIDTH;
  } catch {
    return DEFAULT_SIDEBAR_WIDTH;
  }
}

function saveSidebarWidth(width: number, workspaceId?: string | null): void {
  writeWorkspaceLayoutValue(workspaceId, 'sidebar.width', String(Math.round(width)));
}

export function Sidebar() {
  const {
    workspaces,
    sessions,
    activeSessionId,
    activeTab,
    pendingDecisions,
    selectSession,
    deleteSession,
    updateSession,
    turnsBySession,
    streamingTextByTurn,
    activities,
    setActiveTab,
    setShowNewTaskModal,
    openNewTaskModal,
    ensureWorkspace,
  } = useRuntimeStore();

  const [confirmDeleteId, setConfirmDeleteId] = useState<string | null>(null);
  const [renamingId, setRenamingId] = useState<string | null>(null);
  const [renameDraft, setRenameDraft] = useState('');
  const [width, setWidth] = useState<number>(() => loadSavedSidebarWidth());
  const activeWorkspaceId = sessions.find((session) => session.id === activeSessionId)?.workspaceId;
  const activeWorkspaceIdRef = useRef(activeWorkspaceId);
  activeWorkspaceIdRef.current = activeWorkspaceId;
  const [isResizing, setIsResizing] = useState(false);
  const widthRef = useRef(width);
  widthRef.current = width;
  const dragCleanupRef = useRef<(() => void) | null>(null);

  useEffect(() => {
    setWidth(loadSavedSidebarWidth(activeWorkspaceId));
  }, [activeWorkspaceId]);

  useEffect(() => {
    const onWindowResize = () => {
      setWidth((prev) => clampSidebarWidth(prev));
    };
    window.addEventListener('resize', onWindowResize);
    return () => {
      window.removeEventListener('resize', onWindowResize);
      dragCleanupRef.current?.();
    };
  }, []);

  const handleResizeStart = (e: React.MouseEvent) => {
    e.preventDefault();
    dragCleanupRef.current?.();

    const startX = e.clientX;
    const startWidth = widthRef.current;
    const prevCursor = document.body.style.cursor;
    const prevUserSelect = document.body.style.userSelect;

    setIsResizing(true);
    document.body.style.cursor = 'col-resize';
    document.body.style.userSelect = 'none';

    const onMove = (moveEv: MouseEvent) => {
      const nextWidth = clampSidebarWidth(startWidth + (moveEv.clientX - startX));
      setWidth(nextWidth);
    };

    const cleanup = () => {
      window.removeEventListener('mousemove', onMove);
      window.removeEventListener('mouseup', onUp);
      document.body.style.cursor = prevCursor;
      document.body.style.userSelect = prevUserSelect;
      dragCleanupRef.current = null;
    };

    const onUp = () => {
      cleanup();
      setIsResizing(false);
      saveSidebarWidth(widthRef.current, activeWorkspaceIdRef.current);
      window.dispatchEvent(new Event('resize'));
    };

    dragCleanupRef.current = cleanup;
    window.addEventListener('mousemove', onMove);
    window.addEventListener('mouseup', onUp);
  };

  const handleResizeReset = () => {
    const nextWidth = clampSidebarWidth(DEFAULT_SIDEBAR_WIDTH);
    setWidth(nextWidth);
    saveSidebarWidth(nextWidth, activeWorkspaceIdRef.current);
    window.dispatchEvent(new Event('resize'));
  };

  const handleResizeKeyDown = (e: React.KeyboardEvent) => {
    if (e.key === 'ArrowLeft' || e.key === 'ArrowRight') {
      e.preventDefault();
      const delta = e.key === 'ArrowRight' ? 16 : -16;
      const nextWidth = clampSidebarWidth(widthRef.current + delta);
      setWidth(nextWidth);
      saveSidebarWidth(nextWidth, activeWorkspaceIdRef.current);
      window.dispatchEvent(new Event('resize'));
    } else if (e.key === 'Home') {
      e.preventDefault();
      handleResizeReset();
    }
  };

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

  const handleNewChatInWorkspace = (ws: WorkspaceDto) => {
    openNewTaskModal(ws.rootPath);
  };

  return (
    <aside
      style={{ width: `${width}px` }}
      className="relative flex h-full shrink-0 flex-col border-r border-zinc-800 bg-zinc-950/95"
    >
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
            onClick={() => openNewTaskModal()}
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
                <div className="group flex items-center gap-1.5 px-1.5 py-1 text-xs font-medium text-zinc-300">
                  <ChevronDown className="h-3.5 w-3.5 shrink-0 text-zinc-500" />
                  <span className="min-w-0 flex-1 truncate" title={ws.rootPath}>
                    {ws.name}
                  </span>
                  <button
                    onClick={() => void handleNewChatInWorkspace(ws)}
                    title={`New chat in ${ws.name}`}
                    aria-label={`New chat in ${ws.name}`}
                    className="shrink-0 rounded p-0.5 text-zinc-500 transition hover:bg-zinc-800 hover:text-zinc-100 disabled:opacity-50"
                  >
                    <Plus className="h-3.5 w-3.5" />
                  </button>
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
                        activeTab !== 'connections' &&
                        activeTab !== 'extensions';
                      const hasPending = pendingBySession.has(session.id);
                      const dotClass = hasPending
                        ? 'fill-amber-400 text-amber-400'
                        : session.status === 'Running'
                          ? 'fill-emerald-400 text-emerald-400'
                          : 'fill-zinc-600 text-zinc-600';

                      const isConfirmingDelete = confirmDeleteId === session.id;
                      const runningTurn = (turnsBySession[session.id] ?? []).find((turn) => turn.status === 'Running');
                      const stream = runningTurn ? streamingTextByTurn[runningTurn.id] : '';
                      const latestActivity = [...activities].reverse().find((activity) => activity.sessionId === session.id);
                      const preview = stream?.trim() || latestActivity?.text || (runningTurn ? runningTurn.prompt : '');

                      return (
                        <div
                          key={session.id}
                        >
                        <div
                          className={`group flex w-full items-center gap-1 rounded-md px-2 py-1.5 text-xs transition ${
                            isActive
                              ? 'bg-zinc-800/90 text-zinc-100'
                              : 'text-zinc-400 hover:bg-zinc-900 hover:text-zinc-200'
                          }`}
                        >
                          {renamingId === session.id ? (
                            <input
                              autoFocus
                              value={renameDraft}
                              onChange={(e) => setRenameDraft(e.target.value)}
                              onClick={(e) => e.stopPropagation()}
                              onKeyDown={(e) => {
                                e.stopPropagation();
                                if (e.key === 'Enter') {
                                  e.preventDefault();
                                  void updateSession(session.id, { title: renameDraft }).then(() => setRenamingId(null));
                                }
                                if (e.key === 'Escape') setRenamingId(null);
                              }}
                              onBlur={() => {
                                if (renameDraft.trim()) void updateSession(session.id, { title: renameDraft }).then(() => setRenamingId(null));
                                else setRenamingId(null);
                              }}
                              className="min-w-0 flex-1 rounded border border-indigo-500/50 bg-zinc-950 px-1 py-0.5 text-xs text-zinc-100 outline-none"
                            />
                          ) : (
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
                          )}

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
                                onClick={(e) => { e.stopPropagation(); setRenameDraft(session.title); setRenamingId(session.id); }}
                                title="Rename chat"
                                aria-label={`Rename ${session.title}`}
                                className="shrink-0 rounded p-0.5 text-zinc-500 opacity-0 transition hover:bg-zinc-800 hover:text-zinc-100 group-hover:opacity-100 focus:opacity-100"
                              ><Pencil className="h-3 w-3" /></button>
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
                          {preview && !isConfirmingDelete && (
                            <span className="sr-only">Latest activity: {preview}</span>
                          )}
                        </div>
                        {preview && <div className="truncate pl-5 pr-1 pb-1 text-[10px] text-zinc-500" title={preview}>{preview}</div>}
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
        <p className="px-2.5 pb-1 pt-1 text-[9px] font-semibold uppercase tracking-[0.16em] text-zinc-500">Workspace</p>
        <button
          onClick={() => setActiveTab('home')}
          className={`flex w-full items-center gap-2 rounded-md px-2.5 py-1.5 text-xs font-medium transition ${
            activeTab === 'home' ? 'bg-zinc-800 text-zinc-100' : 'text-zinc-400 hover:bg-zinc-900 hover:text-zinc-200'
          }`}
        >
          <House className="h-3.5 w-3.5" />
          Home
        </button>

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
          onClick={() => setActiveTab('missions')}
          className={`flex w-full items-center gap-2 rounded-md px-2.5 py-1.5 text-xs font-medium transition ${
            activeTab === 'missions' ? 'bg-violet-500/15 text-violet-200' : 'text-zinc-400 hover:bg-zinc-900 hover:text-zinc-200'
          }`}
        >
          <ListTodo className="h-3.5 w-3.5" />
          Missions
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

        <p className="px-2.5 pb-1 pt-3 text-[9px] font-semibold uppercase tracking-[0.16em] text-zinc-500">Tools</p>
        <button
          onClick={() => setActiveTab('village')}
          className={`flex w-full items-center gap-2 rounded-md px-2.5 py-1.5 text-xs font-medium transition ${
            activeTab === 'village' ? 'bg-amber-500/20 text-amber-200' : 'text-zinc-400 hover:bg-zinc-900 hover:text-zinc-200'
          }`}
        >
          <Landmark className="h-3.5 w-3.5 text-amber-400" />
          Agent Village
        </button>

        <button
          onClick={() => setActiveTab('usage')}
          className={`flex w-full items-center gap-2 rounded-md px-2.5 py-1.5 text-xs font-medium transition ${
            activeTab === 'usage'
              ? 'bg-zinc-800 text-zinc-100'
              : 'text-zinc-400 hover:bg-zinc-900 hover:text-zinc-200'
          }`}
        >
          <BarChart3 className="h-3.5 w-3.5" />
          Usage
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

        <button
          onClick={() => setActiveTab('extensions')}
          className={`flex w-full items-center gap-2 rounded-md px-2.5 py-1.5 text-xs font-medium transition ${
            activeTab === 'extensions'
              ? 'bg-zinc-800 text-zinc-100'
              : 'text-zinc-400 hover:bg-zinc-900 hover:text-zinc-200'
          }`}
        >
          <Workflow className="h-3.5 w-3.5" />
          Plugins & Workflows
        </button>
      </div>

      <div
        role="separator"
        aria-orientation="vertical"
        aria-label="Resize workspaces sidebar"
        aria-valuemin={MIN_SIDEBAR_WIDTH}
        aria-valuemax={MAX_SIDEBAR_WIDTH}
        aria-valuenow={width}
        tabIndex={0}
        onMouseDown={handleResizeStart}
        onDoubleClick={handleResizeReset}
        onKeyDown={handleResizeKeyDown}
        title="Drag to resize workspaces sidebar (double-click to reset)"
        className={`absolute top-0 right-0 z-20 h-full w-1.5 translate-x-1/2 cursor-col-resize transition-colors focus:outline-none ${
          isResizing
            ? 'bg-indigo-500/70'
            : 'bg-transparent hover:bg-indigo-500/50 focus-visible:bg-indigo-500/60'
        }`}
      />
    </aside>
  );
}
