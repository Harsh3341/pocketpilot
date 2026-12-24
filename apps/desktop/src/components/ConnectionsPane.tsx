import { CheckCircle2, Circle, Cpu, MessageSquare, Radio } from 'lucide-react';
import { useRuntimeStore } from '../store/useRuntimeStore';

export function ConnectionsPane() {
  const { connected, ipcEndpoint, status } = useRuntimeStore();
  const hasTelegram = status?.channels.includes('telegram') ?? false;

  return (
    <div className="flex h-full flex-col">
      <div className="border-b border-zinc-800 px-5 py-3">
        <h2 className="text-sm font-semibold text-zinc-100">Connections & Runtime</h2>
        <p className="text-xs text-zinc-400">
          Everything runs locally on your machine. Messaging platforms are optional
          and use outbound connections only.
        </p>
      </div>

      <div className="flex-1 overflow-y-auto p-5 space-y-4 max-w-2xl">
        <div className="rounded-xl border border-zinc-800 bg-zinc-900/50 p-4 space-y-2">
          <div className="flex items-center justify-between">
            <div className="flex items-center gap-2 text-sm font-medium text-zinc-100">
              <Radio className="h-4 w-4 text-indigo-400" />
              PocketPilot Local Runtime
            </div>
            <span
              className={`inline-flex items-center gap-1.5 rounded-full px-2.5 py-0.5 text-xs font-medium ${
                connected
                  ? 'bg-emerald-500/15 text-emerald-300'
                  : 'bg-rose-500/15 text-rose-300'
              }`}
            >
              {connected ? <CheckCircle2 className="h-3.5 w-3.5" /> : <Circle className="h-3 w-3" />}
              {connected ? `Connected (v${status?.version ?? '0.2.0'})` : 'Disconnected'}
            </span>
          </div>
          <div className="text-xs text-zinc-400 font-mono space-y-1">
            <div>IPC Endpoint: {ipcEndpoint || '(default)'}</div>
            {status && <div>PID: {status.processId}</div>}
          </div>
        </div>

        <div className="rounded-xl border border-zinc-800 bg-zinc-900/50 p-4 space-y-3">
          <div className="flex items-center gap-2 text-sm font-medium text-zinc-100">
            <Cpu className="h-4 w-4 text-indigo-400" />
            Coding Agent Providers
          </div>
          <div className="grid grid-cols-2 gap-3">
            {['claude', 'codex'].map((p) => {
              const active = status?.providers.includes(p) ?? false;
              return (
                <div
                  key={p}
                  className="rounded-lg border border-zinc-800 bg-zinc-950/70 p-3 flex items-center justify-between"
                >
                  <div>
                    <div className="text-xs font-semibold text-zinc-100">
                      {p === 'claude' ? 'Claude Code' : 'Codex'}
                    </div>
                    <div className="text-[11px] text-zinc-500">Local CLI adapter</div>
                  </div>
                  <span
                    className={`text-[11px] font-medium ${
                      active ? 'text-emerald-400' : 'text-zinc-500'
                    }`}
                  >
                    {active ? 'Ready' : 'Unavailable'}
                  </span>
                </div>
              );
            })}
          </div>
        </div>

        <div className="rounded-xl border border-zinc-800 bg-zinc-900/50 p-4 space-y-3">
          <div className="flex items-center gap-2 text-sm font-medium text-zinc-100">
            <MessageSquare className="h-4 w-4 text-indigo-400" />
            Remote Control Channels
          </div>

          <div className="space-y-2">
            <div className="rounded-lg border border-zinc-800 bg-zinc-950/70 p-3 flex items-center justify-between">
              <div>
                <div className="text-xs font-semibold text-zinc-100">Telegram</div>
                <div className="text-[11px] text-zinc-500">
                  Outbound long polling · configured via TELEGRAM_BOT_TOKEN in .env
                </div>
              </div>
              <span
                className={`rounded-full px-2 py-0.5 text-[11px] font-medium ${
                  hasTelegram
                    ? 'bg-emerald-500/15 text-emerald-300'
                    : 'bg-zinc-800 text-zinc-400'
                }`}
              >
                {hasTelegram ? 'Connected' : 'Optional (Not configured)'}
              </span>
            </div>

            <div className="rounded-lg border border-zinc-800/60 bg-zinc-950/40 p-3 flex items-center justify-between opacity-70">
              <div>
                <div className="text-xs font-semibold text-zinc-200">Discord & Slack</div>
                <div className="text-[11px] text-zinc-500">
                  Gateway WebSocket / Socket Mode — planned in Phase 3
                </div>
              </div>
              <span className="rounded-full bg-zinc-800 px-2 py-0.5 text-[11px] text-zinc-400">
                Coming Soon
              </span>
            </div>
          </div>
        </div>
      </div>
    </div>
  );
}
