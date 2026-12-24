import { useEffect, useRef, useState } from 'react';
import { Terminal as XTerm } from '@xterm/xterm';
import { FitAddon } from '@xterm/addon-fit';
import {
  Terminal as TerminalIcon,
  Activity,
  ChevronDown,
  ChevronUp,
  Plus,
  RotateCcw,
  Trash2,
  X,
} from 'lucide-react';
import { useRuntimeStore } from '../store/useRuntimeStore';

interface ShellProfile {
  id: string;
  label: string;
  shell: string;
  kind: string;
}

interface TerminalTab {
  id: string;
  label: string;
  cwd: string;
  profileId?: string;
}

const DEFAULT_SHELL_STORAGE_KEY = 'pocketpilot.terminal.defaultProfile';

function loadSavedDefaultProfile(): string | undefined {
  try {
    return window.localStorage.getItem(DEFAULT_SHELL_STORAGE_KEY) || undefined;
  } catch {
    return undefined;
  }
}

function saveDefaultProfile(profileId: string): void {
  try {
    window.localStorage.setItem(DEFAULT_SHELL_STORAGE_KEY, profileId);
  } catch {
    // Ignore storage quota or sandbox errors
  }
}

export function TerminalPanel() {
  const { sessions, activeSessionId, workspaces, activities } = useRuntimeStore();
  const activeSession = sessions.find((s) => s.id === activeSessionId);
  const defaultCwd = activeSession?.cwd ?? workspaces[0]?.rootPath ?? '';

  const [collapsed, setCollapsed] = useState(false);
  const [panelHeight, setPanelHeight] = useState(210);
  const [activeBottomTab, setActiveBottomTab] = useState<'terminal' | 'activity'>('terminal');
  const [profiles, setProfiles] = useState<ShellProfile[]>([]);
  const [defaultProfileId, setDefaultProfileId] = useState<string | undefined>(() =>
    loadSavedDefaultProfile(),
  );
  const [showProfileMenu, setShowProfileMenu] = useState(false);
  const [tabs, setTabs] = useState<TerminalTab[]>(() => {
    const saved = loadSavedDefaultProfile();
    return [{ id: 'terminal-1', label: 'Terminal', cwd: '', profileId: saved }];
  });
  const [activeTerminalId, setActiveTerminalId] = useState('terminal-1');
  const [restartCounter, setRestartCounter] = useState(0);

  const nextNumRef = useRef(2);
  const containerRef = useRef<HTMLDivElement>(null);
  const profileMenuRef = useRef<HTMLDivElement>(null);
  const xtermRef = useRef<XTerm | null>(null);
  const fitRef = useRef<FitAddon | null>(null);

  const activeTabObj = tabs.find((t) => t.id === activeTerminalId) ?? tabs[0];

  useEffect(() => {
    const api = window.pocketpilot?.terminal;
    if (!api || typeof api.listProfiles !== 'function') return;
    void api.listProfiles().then((list) => {
      if (list.length > 0) {
        setProfiles(list);
        const saved = loadSavedDefaultProfile();
        const resolved = (saved ? list.find((p) => p.id === saved) : undefined) ?? list[0];
        setDefaultProfileId(resolved.id);
        setTabs((prev) =>
          prev.map((t, idx) =>
            idx === 0 && (!t.profileId || t.profileId === resolved.id || t.label === 'Terminal')
              ? { ...t, profileId: resolved.id, label: resolved.label }
              : t,
          ),
        );
      }
    });
  }, []);

  useEffect(() => {
    if (!showProfileMenu) return;
    const onPointerDown = (e: MouseEvent) => {
      if (profileMenuRef.current && !profileMenuRef.current.contains(e.target as Node)) {
        setShowProfileMenu(false);
      }
    };
    const onKeyDown = (e: KeyboardEvent) => {
      if (e.key === 'Escape') setShowProfileMenu(false);
    };
    window.addEventListener('mousedown', onPointerDown);
    window.addEventListener('keydown', onKeyDown);
    return () => {
      window.removeEventListener('mousedown', onPointerDown);
      window.removeEventListener('keydown', onKeyDown);
    };
  }, [showProfileMenu]);

  useEffect(() => {
    if (collapsed || activeBottomTab !== 'terminal' || !containerRef.current || !activeTabObj) return;

    const term = new XTerm({
      theme: {
        background: '#09090b',
        foreground: '#e4e4e7',
        cursor: '#818cf8',
        selectionBackground: '#312e81',
      },
      fontFamily: 'Cascadia Code, Consolas, Menlo, monospace',
      fontSize: 12,
      cursorBlink: true,
      convertEol: false,
    });
    const fit = new FitAddon();
    term.loadAddon(fit);
    term.open(containerRef.current);
    fit.fit();

    xtermRef.current = term;
    fitRef.current = fit;

    const api = window.pocketpilot?.terminal;
    if (api) {
      const targetCwd = activeTabObj.cwd || defaultCwd;

      void api.create(activeTabObj.id, targetCwd, activeTabObj.profileId ?? defaultProfileId).then((res) => {
        if (res?.profileLabel) {
          setTabs((prev) =>
            prev.map((t) =>
              t.id === activeTabObj.id
                ? { ...t, profileId: res.profileId, label: res.profileLabel }
                : t,
            ),
          );
        }
        if (res?.scrollback && res.scrollback.length > 0) {
          term.write(res.scrollback);
        }
      });

      const offData = api.onData((payload) => {
        if (payload.id === activeTabObj.id) {
          term.write(payload.data);
        }
      });

      const sub = term.onData((data) => {
        void api.write(activeTabObj.id, data);
      });

      const onResize = () => fit.fit();
      window.addEventListener('resize', onResize);

      return () => {
        window.removeEventListener('resize', onResize);
        offData();
        sub.dispose();
        term.dispose();
        xtermRef.current = null;
        fitRef.current = null;
      };
    }

    return () => {
      term.dispose();
      xtermRef.current = null;
      fitRef.current = null;
    };
  }, [collapsed, activeBottomTab, activeTabObj?.id, restartCounter]);

  useEffect(() => {
    if (!collapsed && activeBottomTab === 'terminal') {
      fitRef.current?.fit();
    }
  }, [panelHeight, collapsed, activeBottomTab]);

  const handleNewTerminal = (profile?: ShellProfile) => {
    const chosen =
      profile ??
      profiles.find((p) => p.id === defaultProfileId) ??
      profiles[0];
    const num = nextNumRef.current++;
    const newTab: TerminalTab = {
      id: `terminal-${num}`,
      label: chosen ? chosen.label : `Terminal ${num}`,
      cwd: defaultCwd,
      profileId: chosen?.id,
    };
    setTabs((prev) => [...prev, newTab]);
    setActiveTerminalId(newTab.id);
    setActiveBottomTab('terminal');
    setCollapsed(false);
    setShowProfileMenu(false);
  };

  const handleCloseTerminal = (id: string) => {
    void window.pocketpilot?.terminal.kill(id);
    setTabs((prev) => {
      const next = prev.filter((t) => t.id !== id);
      if (next.length === 0) {
        const chosen = profiles.find((p) => p.id === defaultProfileId) ?? profiles[0];
        const num = nextNumRef.current++;
        const replacement: TerminalTab = {
          id: `terminal-${num}`,
          label: chosen ? chosen.label : `Terminal ${num}`,
          cwd: defaultCwd,
          profileId: chosen?.id,
        };
        setActiveTerminalId(replacement.id);
        return [replacement];
      }
      if (activeTerminalId === id) {
        setActiveTerminalId(next[next.length - 1].id);
      }
      return next;
    });
  };

  const handleClear = () => {
    if (!activeTabObj) return;
    void window.pocketpilot?.terminal.write(activeTabObj.id, '\x0c');
  };

  const handleSetDefaultProfile = (profile: ShellProfile) => {
    setDefaultProfileId(profile.id);
    saveDefaultProfile(profile.id);
    setShowProfileMenu(false);
  };

  const handleRestart = async () => {
    if (!activeTabObj) return;
    await window.pocketpilot?.terminal.kill(activeTabObj.id);
    setTabs((prev) =>
      prev.map((t) => (t.id === activeTabObj.id ? { ...t, cwd: defaultCwd } : t)),
    );
    setRestartCounter((c) => c + 1);
  };

  const handleDragStart = (e: React.MouseEvent) => {
    e.preventDefault();
    const startY = e.clientY;
    const startHeight = panelHeight;
    const onMove = (moveEv: MouseEvent) => {
      const delta = startY - moveEv.clientY;
      setPanelHeight(Math.max(120, Math.min(520, startHeight + delta)));
    };
    const onUp = () => {
      window.removeEventListener('mousemove', onMove);
      window.removeEventListener('mouseup', onUp);
      fitRef.current?.fit();
    };
    window.addEventListener('mousemove', onMove);
    window.addEventListener('mouseup', onUp);
  };

  return (
    <section
      style={collapsed ? undefined : { height: `${panelHeight}px` }}
      className={`relative flex flex-col border-t border-zinc-800 bg-zinc-950 ${
        collapsed ? 'h-8' : ''
      }`}
    >
      {!collapsed && (
        <div
          onMouseDown={handleDragStart}
          title="Drag to resize terminal"
          className="h-1 cursor-row-resize bg-transparent hover:bg-indigo-500/50 transition-colors"
        />
      )}

      <div className="flex h-8 shrink-0 items-center justify-between border-b border-zinc-800/80 px-2">
        <div className="flex items-center gap-1 overflow-x-auto">
          {tabs.map((tab) => {
            const isActive = activeBottomTab === 'terminal' && !collapsed && tab.id === activeTerminalId;
            return (
              <div
                key={tab.id}
                className={`group inline-flex items-center gap-1 rounded px-2 py-0.5 text-xs shrink-0 ${
                  isActive
                    ? 'bg-zinc-800 text-zinc-100'
                    : 'text-zinc-400 hover:text-zinc-200'
                }`}
              >
                <button
                  onClick={() => {
                    setActiveTerminalId(tab.id);
                    setActiveBottomTab('terminal');
                    setCollapsed(false);
                  }}
                  className="inline-flex items-center gap-1.5"
                >
                  <TerminalIcon className="h-3 w-3" />
                  <span>{tab.label}</span>
                </button>
                {tabs.length > 1 && (
                  <button
                    onClick={() => handleCloseTerminal(tab.id)}
                    title="Close terminal"
                    className="rounded p-0.5 text-zinc-500 hover:bg-zinc-700 hover:text-zinc-200"
                  >
                    <X className="h-2.5 w-2.5" />
                  </button>
                )}
              </div>
            );
          })}

          {/* VS Code-style + and Shell Profile picker */}
          <div className="inline-flex items-center rounded border border-zinc-800 bg-zinc-900/70">
            <button
              onClick={() => handleNewTerminal()}
              title="New terminal (default shell)"
              className="px-1.5 py-0.5 text-zinc-300 hover:bg-zinc-800 hover:text-zinc-100 rounded-l"
            >
              <Plus className="h-3 w-3" />
            </button>
            <button
              onClick={() => setShowProfileMenu((v) => !v)}
              title="Launch specific shell profile (PowerShell, CMD, Git Bash, WSL...)"
              className="border-l border-zinc-800 px-1 py-0.5 text-zinc-400 hover:bg-zinc-800 hover:text-zinc-100 rounded-r"
            >
              <ChevronDown className="h-3 w-3" />
            </button>
          </div>

          <button
            onClick={() => {
              setActiveBottomTab('activity');
              setCollapsed(false);
            }}
            className={`ml-1 inline-flex items-center gap-1.5 rounded px-2 py-0.5 text-xs shrink-0 ${
              activeBottomTab === 'activity' && !collapsed
                ? 'bg-zinc-800 text-zinc-100'
                : 'text-zinc-400 hover:text-zinc-200'
            }`}
          >
            <Activity className="h-3 w-3" />
            Agent Activity ({activities.length})
          </button>
        </div>

        <div className="flex items-center gap-1">
          {!collapsed && activeBottomTab === 'terminal' && (
            <>
              <button
                onClick={handleClear}
                title="Clear terminal screen (Ctrl+L)"
                className="rounded p-1 text-zinc-400 hover:bg-zinc-800 hover:text-zinc-100"
              >
                <Trash2 className="h-3 w-3" />
              </button>
              <button
                onClick={() => void handleRestart()}
                title="Restart terminal in current workspace"
                className="rounded p-1 text-zinc-400 hover:bg-zinc-800 hover:text-zinc-100"
              >
                <RotateCcw className="h-3 w-3" />
              </button>
            </>
          )}
          <button
            onClick={() => setCollapsed((c) => !c)}
            className="rounded p-1 text-zinc-400 hover:bg-zinc-800 hover:text-zinc-100"
            title={collapsed ? 'Expand panel' : 'Collapse panel'}
          >
            {collapsed ? <ChevronUp className="h-3.5 w-3.5" /> : <ChevronDown className="h-3.5 w-3.5" />}
          </button>
        </div>
      </div>

      {showProfileMenu && (
        <div
          ref={profileMenuRef}
          className="absolute left-3 bottom-full mb-1 z-40 w-60 rounded-lg border border-zinc-700 bg-zinc-950 p-1 shadow-2xl"
        >
          <div className="px-2 py-1 text-[10px] font-semibold uppercase tracking-wider text-zinc-500">
            Select Shell Profile
          </div>
          {profiles.length === 0 ? (
            <div className="px-2 py-1.5 text-xs text-zinc-500">Loading shells…</div>
          ) : (
            profiles.map((p) => (
              <div
                key={p.id}
                className="flex items-center justify-between rounded hover:bg-zinc-900"
              >
                <button
                  onClick={() => handleNewTerminal(p)}
                  className="flex flex-1 items-center gap-2 px-2 py-1.5 text-left text-xs text-zinc-200"
                >
                  <TerminalIcon className="h-3 w-3 text-indigo-400" />
                  <span>{p.label}</span>
                </button>
                <button
                  onClick={() => handleSetDefaultProfile(p)}
                  title="Set as default shell"
                  className={`mr-1 rounded px-1.5 py-0.5 text-[10px] ${
                    defaultProfileId === p.id
                      ? 'bg-indigo-600/30 text-indigo-300'
                      : 'text-zinc-500 hover:bg-zinc-800 hover:text-zinc-300'
                  }`}
                >
                  {defaultProfileId === p.id ? 'Default' : 'Set default'}
                </button>
              </div>
            ))
          )}
        </div>
      )}

      {!collapsed && (
        <div className="flex-1 overflow-hidden">
          {activeBottomTab === 'terminal' ? (
            <div ref={containerRef} className="h-full w-full p-1" />
          ) : (
            <div className="h-full overflow-y-auto p-2 font-mono text-xs space-y-1">
              {activities.length === 0 ? (
                <div className="text-zinc-500">No agent activity yet.</div>
              ) : (
                activities.map((a) => (
                  <div key={a.id} className="text-zinc-300">
                    <span className="text-zinc-500 mr-2">
                      [{new Date(a.timestamp).toLocaleTimeString()}]
                    </span>
                    <span>{a.text}</span>
                  </div>
                ))
              )}
            </div>
          )}
        </div>
      )}
    </section>
  );
}
