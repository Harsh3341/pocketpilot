import { lazy, Suspense, useEffect, useMemo, useRef, useState } from 'react';
import {
  BarChart3,
  Bell,
  BellOff,
  FileCode2,
  FileDiff,
  Focus,
  GitCompare,
  ClipboardList,
  MessageSquare,
  Plus,
  Search,
  Settings,
  Wifi,
  WifiOff,
  X,
} from 'lucide-react';
import { useRuntimeStore } from './store/useRuntimeStore';
import { Sidebar } from './components/Sidebar';
import { ChatPane } from './components/ChatPane';
import { ResponsiveInspector } from './components/ResponsiveInspector';
import { InboxPane } from './components/InboxPane';
import { AgentsPane } from './components/AgentsPane';
import { ConnectionsPane } from './components/ConnectionsPane';
import { MissionsPane } from './components/MissionsPane';
import { NewTaskModal, SearchModal } from './components/Modals';
import { CommandPalette, createNavigationActions } from './components/CommandPalette';
import { WorkspaceFilePicker } from './components/WorkspaceFilePicker';
import { readWorkspaceLayoutValue, writeWorkspaceLayoutValue } from './utils/workspaceLayout';

const CodeEditorPane = lazy(() => import('./components/EditorPane').then((module) => ({ default: module.CodeEditorPane })));
const DiffViewerPane = lazy(() => import('./components/EditorPane').then((module) => ({ default: module.DiffViewerPane })));
const TerminalPanel = lazy(() => import('./components/TerminalPanel').then((module) => ({ default: module.TerminalPanel })));
const VillagePane = lazy(() => import('./components/VillagePane').then((module) => ({ default: module.VillagePane })));
const UsagePane = lazy(() => import('./components/UsagePane').then((module) => ({ default: module.UsagePane })));
const ExtensionsPane = lazy(() => import('./components/ExtensionsPane').then((module) => ({ default: module.ExtensionsPane })));
const PlanPane = lazy(() => import('./components/PlanPane').then((module) => ({ default: module.PlanPane })));
const ReviewPane = lazy(() => import('./components/ReviewPane').then((module) => ({ default: module.ReviewPane })));
const HomePane = lazy(() => import('./components/HomePane').then((module) => ({ default: module.HomePane })));

export function App() {
  const [commandPaletteOpen, setCommandPaletteOpen] = useState(false);
  const [filePickerOpen, setFilePickerOpen] = useState(false);
  const [missionFocus, setMissionFocus] = useState<{ id: string; request: number } | null>(null);
  const [paletteMissions, setPaletteMissions] = useState<{ id: string; goal: string; workspacePath: string; status: string }[]>([]);
  const commandPaletteOpenerRef = useRef<HTMLElement | null>(null);
  const {
    connected,
    activeTab,
    sessions,
    activeSessionId,
    awayMode,
    awaySummary,
    errorBanner,
    setActiveTab,
    setConnection,
    setShowNewTaskModal,
    setShowSearchModal,
    toggleAwayMode,
    dismissAwaySummary,
    clearError,
    handleRuntimeEvent,
  } = useRuntimeStore();
  const activeWorkspaceId = sessions.find((session) => session.id === activeSessionId)?.workspaceId;
  const activeCwd = sessions.find((session) => session.id === activeSessionId)?.cwd ?? null;
  const [focusMode, setFocusMode] = useState(() => readWorkspaceLayoutValue(null, 'focusMode', 'pocketpilot.focusMode') === 'true');

  useEffect(() => {
    setFocusMode(readWorkspaceLayoutValue(activeWorkspaceId, 'focusMode', 'pocketpilot.focusMode') === 'true');
  }, [activeWorkspaceId]);

  const toggleFocusMode = () => {
    setFocusMode((current) => {
      const next = !current;
      writeWorkspaceLayoutValue(activeWorkspaceId, 'focusMode', String(next));
      return next;
    });
  };

  useEffect(() => {
    if (!commandPaletteOpen || !window.pocketpilot) return;
    let cancelled = false;
    void window.pocketpilot.call<typeof paletteMissions>('missions.list', {}).then((items) => {
      if (!cancelled) setPaletteMissions(items);
    }).catch(() => { if (!cancelled) setPaletteMissions([]); });
    return () => { cancelled = true; };
  }, [commandPaletteOpen]);

  const paletteActions = useMemo(() => [
    ...createNavigationActions(setActiveTab),
    {
      id: 'search-workspace',
      label: 'Search sessions',
      description: 'Find an existing session',
      keywords: ['sessions', 'find'],
      run: () => setShowSearchModal(true),
    },
    {
      id: 'open-workspace-file',
      label: 'Open workspace file',
      description: 'Search files in the active session workspace',
      keywords: ['files', 'find', 'code', 'ctrl p'],
      run: () => setFilePickerOpen(true),
    },
    ...paletteMissions.map((mission) => ({
      id: `mission-${mission.id}`,
      label: `Open mission · ${mission.goal}`,
      description: `${mission.status} · ${mission.workspacePath}`,
      keywords: ['mission', 'switch', mission.goal],
      run: () => {
        setMissionFocus({ id: mission.id, request: Date.now() });
        setActiveTab('missions');
      },
    })),
  ], [setActiveTab, setShowSearchModal, paletteMissions]);

  const openCommandPalette = (opener: HTMLElement | null = document.activeElement instanceof HTMLElement ? document.activeElement : null) => {
    commandPaletteOpenerRef.current = opener;
    setCommandPaletteOpen(true);
  };

  const closeCommandPalette = (restoreFocus: boolean) => {
    setCommandPaletteOpen(false);
    if (restoreFocus) requestAnimationFrame(() => commandPaletteOpenerRef.current?.focus());
  };

  useEffect(() => {
    const api = window.pocketpilot;
    if (!api) return;

    void api.getConnection().then((state) => {
      setConnection(state.connected, state.endpoint);
    });

    const offConn = api.onConnectionChanged((state) => {
      setConnection(state.connected, state.endpoint);
    });

    const offEvent = api.onRuntimeEvent((ev) => {
      handleRuntimeEvent(ev);
    });

    return () => {
      offConn();
      offEvent();
    };
  }, [setConnection, handleRuntimeEvent]);

  useEffect(() => {
    const onKeyDown = (e: KeyboardEvent) => {
      const target = e.target instanceof HTMLElement ? e.target : null;
      const isTyping = Boolean(target?.closest('input, textarea, select, [contenteditable="true"], [role="textbox"], .monaco-editor, .xterm'));
      if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 'k' && !isTyping) {
        e.preventDefault();
        openCommandPalette(target);
      } else if (e.key === 'Escape') {
        setShowSearchModal(false);
        setShowNewTaskModal(false);
      } else if ((e.ctrlKey || e.metaKey) && e.shiftKey && e.key.toLowerCase() === 'f' && !isTyping) {
        e.preventDefault();
        toggleFocusMode();
      }
    };
    const onFocus = () => {
      const state = useRuntimeStore.getState();
      const active = state.sessions.find((s) => s.id === state.activeSessionId);
      if (active?.cwd) {
        void state.refreshGitStatus(active.cwd);
      }
    };
    const onFileShortcut = (e: KeyboardEvent) => {
      const target = e.target instanceof HTMLElement ? e.target : null;
      if ((e.ctrlKey || e.metaKey) && !e.shiftKey && e.key.toLowerCase() === 'p' && !target?.closest('.xterm')) {
        e.preventDefault();
        e.stopPropagation();
        setFilePickerOpen(true);
      }
    };
    window.addEventListener('keydown', onKeyDown);
    window.addEventListener('keydown', onFileShortcut, true);
    window.addEventListener('focus', onFocus);
    return () => {
      window.removeEventListener('keydown', onKeyDown);
      window.removeEventListener('keydown', onFileShortcut, true);
      window.removeEventListener('focus', onFocus);
    };
  }, [setShowSearchModal, setShowNewTaskModal, activeWorkspaceId]);

  return (
    <div className="flex h-screen w-screen flex-col bg-zinc-950 text-zinc-100">
      <header className="flex h-11 shrink-0 items-center justify-between border-b border-zinc-800 bg-zinc-950 px-3">
        <div className="flex items-center gap-3">
          <div className="flex items-center gap-2 font-semibold text-sm tracking-tight">
            <span className="inline-block h-2.5 w-2.5 rounded-full bg-indigo-500" />
            PocketPilot
          </div>

          <button
            onClick={(event) => openCommandPalette(event.currentTarget)}
            aria-haspopup="dialog"
            className="flex items-center gap-2 rounded-md border border-zinc-800 bg-zinc-900/70 px-2.5 py-1 text-xs text-zinc-400 hover:border-zinc-700 hover:text-zinc-200"
          >
            <Search className="h-3.5 w-3.5" />
            <span>Search &amp; commands</span>
            <kbd className="rounded bg-zinc-800 px-1 text-[10px] text-zinc-400">{window.navigator.platform.toUpperCase().includes('MAC') ? '⌘ K' : 'Ctrl K'}</kbd>
          </button>
        </div>

        <div className="flex items-center gap-2">
          {!focusMode && <>
          <button
            onClick={() => void toggleAwayMode(!awayMode.enabled)}
            title="Away Mode routes high-signal notifications to your remote channels and summarizes activity while you're away"
            className={`inline-flex items-center gap-1.5 rounded-md border px-2 py-1 text-xs font-medium ${
              awayMode.enabled
                ? 'border-amber-500/40 bg-amber-500/15 text-amber-200 hover:bg-amber-500/20'
                : 'border-zinc-800 bg-zinc-900/70 text-zinc-400 hover:border-zinc-700 hover:text-zinc-200'
            }`}
          >
            {awayMode.enabled ? <Bell className="h-3.5 w-3.5" /> : <BellOff className="h-3.5 w-3.5" />}
            {awayMode.enabled ? 'Away Mode: ON' : 'Away Mode'}
          </button>

          <button
            onClick={() => setShowNewTaskModal(true)}
            className="inline-flex items-center gap-1 rounded-md bg-indigo-600 px-2.5 py-1 text-xs font-medium text-white hover:bg-indigo-500"
          >
            <Plus className="h-3.5 w-3.5" />
            New Task
          </button>

          <button
            onClick={() => setActiveTab('connections')}
            className={`inline-flex items-center gap-1.5 rounded-md border px-2 py-1 text-xs ${
              connected
                ? 'border-emerald-500/30 bg-emerald-500/10 text-emerald-300'
                : 'border-rose-500/30 bg-rose-500/10 text-rose-300'
            }`}
          >
            {connected ? <Wifi className="h-3.5 w-3.5" /> : <WifiOff className="h-3.5 w-3.5" />}
            {connected ? 'Connected' : 'Reconnecting'}
          </button>

          <button
            onClick={() => setActiveTab('connections')}
            title="Settings & Connections"
            className="rounded p-1.5 text-zinc-400 hover:bg-zinc-800 hover:text-zinc-100"
          >
            <Settings className="h-4 w-4" />
          </button>
          </>}
          <button
            onClick={toggleFocusMode}
            aria-pressed={focusMode}
            aria-label={focusMode ? 'Exit focus mode' : 'Enter focus mode'}
            title={`${focusMode ? 'Exit' : 'Enter'} focus mode (Ctrl+Shift+F)`}
            className={`rounded p-1.5 focus-visible:outline focus-visible:outline-2 focus-visible:outline-indigo-400 ${focusMode ? 'bg-indigo-500/20 text-indigo-200' : 'text-zinc-400 hover:bg-zinc-800 hover:text-zinc-100'}`}
          >
            <Focus className="h-4 w-4" aria-hidden="true" />
          </button>
        </div>
      </header>

      {errorBanner && (
        <div className="flex items-center justify-between border-b border-rose-500/30 bg-rose-500/10 px-4 py-1.5 text-xs text-rose-200">
          <span>{errorBanner}</span>
          <button onClick={clearError} className="rounded p-0.5 hover:bg-rose-500/20">
            <X className="h-3.5 w-3.5" />
          </button>
        </div>
      )}

      {awaySummary && awaySummary.items.length > 0 && (
        <div className="border-b border-amber-500/30 bg-amber-950/40 px-4 py-2 text-xs text-amber-100">
          <div className="flex items-center justify-between mb-1">
            <span className="font-semibold text-amber-200">
              While You Were Away ({awaySummary.items.length} event{awaySummary.items.length === 1 ? '' : 's'})
            </span>
            <button
              onClick={dismissAwaySummary}
              className="rounded px-1.5 py-0.5 text-[11px] text-amber-300 hover:bg-amber-900/40"
            >
              Dismiss
            </button>
          </div>
          <ul className="space-y-0.5 max-h-24 overflow-y-auto text-[11px] text-amber-100/90">
            {awaySummary.items.slice(-8).map((item) => (
              <li key={item.id} className="truncate">
                <span className="text-amber-300 font-medium">
                  [{item.sessionLabel ?? item.kind}]
                </span>{' '}
                {item.summary}
              </li>
            ))}
          </ul>
        </div>
      )}

      <div className="flex flex-1 min-h-0">
        {!focusMode && <Sidebar />}

        <div className="flex flex-1 flex-col min-w-0">
          {!focusMode && activeTab !== 'inbox' && activeTab !== 'agents' && activeTab !== 'village' && activeTab !== 'connections' && activeTab !== 'extensions' && (
            <div className="flex h-9 shrink-0 items-center gap-1 border-b border-zinc-800 bg-zinc-950/80 px-3">
              <button
                onClick={() => setActiveTab('chat')}
                className={`inline-flex items-center gap-1.5 rounded px-2.5 py-1 text-xs font-medium ${
                  activeTab === 'chat'
                    ? 'bg-zinc-800 text-zinc-100'
                    : 'text-zinc-400 hover:text-zinc-200'
                }`}
              >
                <MessageSquare className="h-3.5 w-3.5" />
                Agent Chat
              </button>
              <button
                onClick={() => setActiveTab('editor')}
                className={`inline-flex items-center gap-1.5 rounded px-2.5 py-1 text-xs font-medium ${
                  activeTab === 'editor'
                    ? 'bg-zinc-800 text-zinc-100'
                    : 'text-zinc-400 hover:text-zinc-200'
                }`}
              >
                <FileCode2 className="h-3.5 w-3.5" />
                Editor
              </button>
              <button
                onClick={() => setActiveTab('plan')}
                className={`inline-flex items-center gap-1.5 rounded px-2.5 py-1 text-xs font-medium ${
                  activeTab === 'plan'
                    ? 'bg-zinc-800 text-zinc-100'
                    : 'text-zinc-400 hover:text-zinc-200'
                }`}
              >
                <ClipboardList className="h-3.5 w-3.5" />
                Plan
              </button>
              <button
                onClick={() => setActiveTab('review')}
                className={`inline-flex items-center gap-1.5 rounded px-2.5 py-1 text-xs font-medium ${
                  activeTab === 'review'
                    ? 'bg-zinc-800 text-zinc-100'
                    : 'text-zinc-400 hover:text-zinc-200'
                }`}
              >
                <FileDiff className="h-3.5 w-3.5" />
                Review
              </button>
              <button
                onClick={() => setActiveTab('diff')}
                className={`inline-flex items-center gap-1.5 rounded px-2.5 py-1 text-xs font-medium ${
                  activeTab === 'diff'
                    ? 'bg-zinc-800 text-zinc-100'
                    : 'text-zinc-400 hover:text-zinc-200'
                }`}
              >
                <GitCompare className="h-3.5 w-3.5" />
                Diff
              </button>
              <button
                onClick={() => setActiveTab('usage')}
                className={`inline-flex items-center gap-1.5 rounded px-2.5 py-1 text-xs font-medium ${
                  activeTab === 'usage'
                    ? 'bg-zinc-800 text-zinc-100'
                    : 'text-zinc-400 hover:text-zinc-200'
                }`}
              >
                <BarChart3 className="h-3.5 w-3.5" />
                Usage
              </button>
            </div>
          )}

          <main className="flex-1 min-h-0 overflow-hidden">
            <Suspense fallback={<div className="p-4 text-xs text-zinc-500">Loading view...</div>}>
              {activeTab === 'home' && <HomePane />}
              {activeTab === 'chat' && <ChatPane />}
              {activeTab === 'missions' && <MissionsPane focusMission={missionFocus} />}
              {activeTab === 'plan' && <PlanPane />}
              {activeTab === 'review' && <ReviewPane />}
              {activeTab === 'editor' && <CodeEditorPane />}
              {activeTab === 'diff' && <DiffViewerPane />}
              {activeTab === 'inbox' && <InboxPane />}
              {activeTab === 'agents' && <AgentsPane />}
              {activeTab === 'village' && <VillagePane />}
              {activeTab === 'connections' && <ConnectionsPane />}
              {activeTab === 'usage' && <UsagePane />}
              {activeTab === 'extensions' && <ExtensionsPane />}
            </Suspense>
          </main>

          <Suspense fallback={null}><TerminalPanel /></Suspense>
        </div>

        {!focusMode && <ResponsiveInspector />}
      </div>

      <NewTaskModal />
      <SearchModal />
      <CommandPalette open={commandPaletteOpen} actions={paletteActions} onClose={closeCommandPalette} />
      <WorkspaceFilePicker open={filePickerOpen} cwd={activeCwd} onClose={() => setFilePickerOpen(false)} onOpen={(path) => {
        setFilePickerOpen(false);
        if (activeCwd) void useRuntimeStore.getState().openWorkspaceFile(activeCwd, path);
      }} />
    </div>
  );
}
