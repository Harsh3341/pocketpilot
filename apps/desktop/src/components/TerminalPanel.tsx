import { useEffect, useRef, useState } from 'react';
import { Terminal as XTerm } from '@xterm/xterm';
import { FitAddon } from '@xterm/addon-fit';
import { Terminal as TerminalIcon, Activity, ChevronDown, ChevronUp } from 'lucide-react';
import { useRuntimeStore } from '../store/useRuntimeStore';

export function TerminalPanel() {
  const { sessions, activeSessionId, activities } = useRuntimeStore();
  const [collapsed, setCollapsed] = useState(false);
  const [activeBottomTab, setActiveBottomTab] = useState<'terminal' | 'activity'>('terminal');
  const containerRef = useRef<HTMLDivElement>(null);
  const xtermRef = useRef<XTerm | null>(null);
  const fitRef = useRef<FitAddon | null>(null);
  const terminalId = 'terminal-1';

  const activeSession = sessions.find((s) => s.id === activeSessionId);

  useEffect(() => {
    if (collapsed || activeBottomTab !== 'terminal' || !containerRef.current) return;
    if (xtermRef.current) {
      fitRef.current?.fit();
      return;
    }

    const term = new XTerm({
      theme: {
        background: '#09090b',
        foreground: '#e4e4e7',
        cursor: '#818cf8',
      },
      fontFamily: 'Cascadia Code, Consolas, Menlo, monospace',
      fontSize: 12,
      cursorBlink: true,
    });
    const fit = new FitAddon();
    term.loadAddon(fit);
    term.open(containerRef.current);
    fit.fit();

    xtermRef.current = term;
    fitRef.current = fit;

    const api = window.pocketpilot?.terminal;
    if (api) {
      void api.create(terminalId, activeSession?.cwd ?? '');
      const offData = api.onData((payload) => {
        if (payload.id === terminalId) term.write(payload.data);
      });
      const sub = term.onData((data) => {
        void api.write(terminalId, data);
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
    return undefined;
  }, [collapsed, activeBottomTab]);

  return (
    <section
      className={`flex flex-col border-t border-zinc-800 bg-zinc-950 ${
        collapsed ? 'h-8' : 'h-48'
      }`}
    >
      <div className="flex h-8 shrink-0 items-center justify-between border-b border-zinc-800/80 px-3">
        <div className="flex items-center gap-1">
          <button
            onClick={() => {
              setActiveBottomTab('terminal');
              setCollapsed(false);
            }}
            className={`inline-flex items-center gap-1.5 rounded px-2 py-0.5 text-xs ${
              activeBottomTab === 'terminal' && !collapsed
                ? 'bg-zinc-800 text-zinc-100'
                : 'text-zinc-400 hover:text-zinc-200'
            }`}
          >
            <TerminalIcon className="h-3 w-3" />
            Terminal 1
          </button>
          <button
            onClick={() => {
              setActiveBottomTab('activity');
              setCollapsed(false);
            }}
            className={`inline-flex items-center gap-1.5 rounded px-2 py-0.5 text-xs ${
              activeBottomTab === 'activity' && !collapsed
                ? 'bg-zinc-800 text-zinc-100'
                : 'text-zinc-400 hover:text-zinc-200'
            }`}
          >
            <Activity className="h-3 w-3" />
            Agent Activity ({activities.length})
          </button>
        </div>

        <button
          onClick={() => setCollapsed((c) => !c)}
          className="rounded p-1 text-zinc-400 hover:bg-zinc-800 hover:text-zinc-100"
          title={collapsed ? 'Expand panel' : 'Collapse panel'}
        >
          {collapsed ? <ChevronUp className="h-3.5 w-3.5" /> : <ChevronDown className="h-3.5 w-3.5" />}
        </button>
      </div>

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
