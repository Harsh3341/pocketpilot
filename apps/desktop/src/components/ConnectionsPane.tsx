import { Bell, CheckCircle2, Circle, Cpu, MessageSquare, Radio } from 'lucide-react';
import { useRuntimeStore } from '../store/useRuntimeStore';

export function ConnectionsPane() {
  const { connected, ipcEndpoint, status, awayMode, toggleAwayMode } = useRuntimeStore();
  const hasTelegram = status?.channels.includes('telegram') ?? false;
  const hasDiscord = status?.channels.includes('discord') ?? false;
  const hasSlack = status?.channels.includes('slack') ?? false;

  const channels = [
    {
      name: 'Telegram',
      connected: hasTelegram,
      transport: 'Outbound long polling · TELEGRAM_BOT_TOKEN in .env',
    },
    {
      name: 'Discord',
      connected: hasDiscord,
      transport: 'Outbound Gateway WebSocket · DISCORD_BOT_TOKEN in .env',
    },
    {
      name: 'Slack',
      connected: hasSlack,
      transport: 'Outbound Socket Mode WebSocket · SLACK_BOT_TOKEN + SLACK_APP_TOKEN in .env',
    },
  ];

  return (
    <div className="flex h-full flex-col">
      <div className="border-b border-zinc-800 px-5 py-3">
        <h2 className="text-sm font-semibold text-zinc-100">Connections & Runtime</h2>
        <p className="text-xs text-zinc-400">
          Everything runs locally on your machine. Messaging platforms are optional
          and use outbound connections only — no cloud relay or public port required.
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

        <div className="rounded-xl border border-zinc-800 bg-zinc-900/50 p-4 flex items-center justify-between gap-4">
          <div className="space-y-1">
            <div className="flex items-center gap-2 text-sm font-medium text-zinc-100">
              <Bell className="h-4 w-4 text-amber-400" />
              Away Mode & Notification Routing
            </div>
            <p className="text-xs text-zinc-400">
              When enabled, remote channels receive only high-signal events (approvals,
              questions, completions, failures) and a “While You Were Away” summary is
              prepared for when you return.
            </p>
          </div>
          <button
            onClick={() => void toggleAwayMode(!awayMode.enabled)}
            className={`shrink-0 rounded-lg px-3 py-1.5 text-xs font-medium ${
              awayMode.enabled
                ? 'bg-amber-500/20 text-amber-200 border border-amber-500/40 hover:bg-amber-500/30'
                : 'bg-zinc-800 text-zinc-200 border border-zinc-700 hover:bg-zinc-700'
            }`}
          >
            {awayMode.enabled ? 'Disable Away Mode' : 'Enable Away Mode'}
          </button>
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
            {channels.map((ch) => (
              <div
                key={ch.name}
                className="rounded-lg border border-zinc-800 bg-zinc-950/70 p-3 flex items-center justify-between"
              >
                <div>
                  <div className="text-xs font-semibold text-zinc-100">{ch.name}</div>
                  <div className="text-[11px] text-zinc-500">{ch.transport}</div>
                </div>
                <span
                  className={`rounded-full px-2 py-0.5 text-[11px] font-medium ${
                    ch.connected
                      ? 'bg-emerald-500/15 text-emerald-300'
                      : 'bg-zinc-800 text-zinc-400'
                  }`}
                >
                  {ch.connected ? 'Connected' : 'Optional (Not configured)'}
                </span>
              </div>
            ))}
          </div>
        </div>
      </div>
    </div>
  );
}
