import { useEffect, useState } from 'react';
import { Bell, CheckCircle2, Circle, Cpu, KeyRound, MessageSquare, Radio, ShieldCheck, Trash2 } from 'lucide-react';
import { useRuntimeStore } from '../store/useRuntimeStore';
import type { CredentialStoreStatusDto } from '../types';
import { formatProviderName } from '../utils/providers';

const CREDENTIAL_KEY_OPTIONS = [
  'TELEGRAM_BOT_TOKEN',
  'TELEGRAM_ALLOWED_CHAT_ID',
  'TELEGRAM_ALLOWED_USER_ID',
  'DISCORD_BOT_TOKEN',
  'DISCORD_ALLOWED_CHANNEL_ID',
  'DISCORD_ALLOWED_USER_ID',
  'SLACK_BOT_TOKEN',
  'SLACK_APP_TOKEN',
  'SLACK_ALLOWED_CHANNEL_ID',
  'SLACK_ALLOWED_USER_ID',
];

export function ConnectionsPane() {
  const {
    connected,
    ipcEndpoint,
    status,
    awayMode,
    approvalRules,
    toggleAwayMode,
    refreshApprovalRules,
    deleteApprovalRule,
  } = useRuntimeStore();
  const hasTelegram = status?.channels.includes('telegram') ?? false;
  const hasDiscord = status?.channels.includes('discord') ?? false;
  const hasSlack = status?.channels.includes('slack') ?? false;

  const [credStatus, setCredStatus] = useState<CredentialStoreStatusDto | null>(null);
  const [selectedKey, setSelectedKey] = useState(CREDENTIAL_KEY_OPTIONS[0]);
  const [secretValue, setSecretValue] = useState('');
  const [credNotice, setCredNotice] = useState<string | null>(null);
  const [credBusy, setCredBusy] = useState(false);

  const loadCredentials = async () => {
    if (!connected || !window.pocketpilot) return;
    try {
      const res = await window.pocketpilot.call<CredentialStoreStatusDto>('credentials.status');
      setCredStatus(res);
    } catch {
      setCredStatus(null);
    }
  };

  useEffect(() => {
    void loadCredentials();
    if (connected) {
      void refreshApprovalRules();
    }
  }, [connected, refreshApprovalRules]);

  const handleSaveCredential = async () => {
    if (!window.pocketpilot || !secretValue.trim()) return;
    setCredBusy(true);
    setCredNotice(null);
    try {
      await window.pocketpilot.call('credentials.set', {
        key: selectedKey,
        value: secretValue.trim(),
      });
      setSecretValue('');
      setCredNotice(`Saved ${selectedKey} in OS credential store. Restart runtime to activate newly configured channels.`);
      await loadCredentials();
    } catch (err) {
      setCredNotice(err instanceof Error ? err.message : String(err));
    } finally {
      setCredBusy(false);
    }
  };

  const handleDeleteCredential = async (key: string) => {
    if (!window.pocketpilot) return;
    setCredBusy(true);
    setCredNotice(null);
    try {
      await window.pocketpilot.call('credentials.delete', { key });
      setCredNotice(`Deleted ${key} from OS credential store.`);
      await loadCredentials();
    } catch (err) {
      setCredNotice(err instanceof Error ? err.message : String(err));
    } finally {
      setCredBusy(false);
    }
  };

  const channels = [
    {
      name: 'Telegram',
      connected: hasTelegram,
      transport: 'Outbound long polling · TELEGRAM_BOT_TOKEN in OS store or .env',
    },
    {
      name: 'Discord',
      connected: hasDiscord,
      transport: 'Outbound Gateway WebSocket · DISCORD_BOT_TOKEN in OS store or .env',
    },
    {
      name: 'Slack',
      connected: hasSlack,
      transport: 'Outbound Socket Mode WebSocket · SLACK_BOT_TOKEN + SLACK_APP_TOKEN in OS store or .env',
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
            {(status?.providers?.length ? status.providers : ['claude', 'codex']).map((p) => {
              const active = status?.providers.includes(p) ?? false;
              return (
                <div
                  key={p}
                  className="rounded-lg border border-zinc-800 bg-zinc-950/70 p-3 flex items-center justify-between"
                >
                  <div>
                    <div className="text-xs font-semibold text-zinc-100">
                      {formatProviderName(p)}
                    </div>
                    <div className="text-[11px] text-zinc-500">
                      {p === 'claude' || p === 'codex' || p === 'antigravity' ? 'Built-in provider adapter' : 'ACP provider'}
                    </div>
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

        {/* OS Credential Store */}
        <div className="rounded-xl border border-zinc-800 bg-zinc-900/50 p-4 space-y-3">
          <div className="flex items-center justify-between">
            <div className="flex items-center gap-2 text-sm font-medium text-zinc-100">
              <KeyRound className="h-4 w-4 text-emerald-400" />
              OS Credential Store
            </div>
            <span className="text-[11px] font-mono text-zinc-400">
              {credStatus?.backend ?? 'Connecting…'}
            </span>
          </div>
          <p className="text-xs text-zinc-400">
            Store Telegram, Discord, or Slack tokens encrypted in your OS credential store instead of plain-text <code>.env</code> files. Values are never echoed back to the UI.
          </p>

          {credNotice && (
            <div className="rounded-md border border-emerald-500/30 bg-emerald-500/10 px-3 py-1.5 text-xs text-emerald-200">
              {credNotice}
            </div>
          )}

          <div className="flex gap-2">
            <select
              value={selectedKey}
              onChange={(e) => setSelectedKey(e.target.value)}
              className="rounded-md border border-zinc-700 bg-zinc-950 px-2 py-1.5 text-xs text-zinc-100"
            >
              {CREDENTIAL_KEY_OPTIONS.map((k) => (
                <option key={k} value={k}>
                  {k}
                </option>
              ))}
            </select>
            <input
              type="password"
              value={secretValue}
              onChange={(e) => setSecretValue(e.target.value)}
              placeholder="Paste token or ID…"
              className="flex-1 rounded-md border border-zinc-700 bg-zinc-950 px-2.5 py-1.5 text-xs text-zinc-100 placeholder:text-zinc-500"
            />
            <button
              onClick={() => void handleSaveCredential()}
              disabled={!connected || !secretValue.trim() || credBusy}
              className="rounded-md bg-indigo-600 px-3 py-1.5 text-xs font-medium text-white hover:bg-indigo-500 disabled:opacity-40"
            >
              Save
            </button>
          </div>

          {credStatus && credStatus.configuredKeys.length > 0 && (
            <div className="space-y-1 pt-1">
              <div className="text-[11px] font-medium text-zinc-400">Stored Keys</div>
              {credStatus.configuredKeys.map((k) => (
                <div
                  key={k}
                  className="flex items-center justify-between rounded-md border border-zinc-800 bg-zinc-950/70 px-2.5 py-1.5 text-xs"
                >
                  <span className="font-mono text-zinc-200">{k}</span>
                  <button
                    onClick={() => void handleDeleteCredential(k)}
                    disabled={credBusy}
                    className="rounded p-1 text-zinc-400 hover:bg-rose-500/15 hover:text-rose-300"
                    title={`Delete ${k}`}
                  >
                    <Trash2 className="h-3.5 w-3.5" />
                  </button>
                </div>
              ))}
            </div>
          )}
        </div>

        {/* Saved Project Approval Rules */}
        <div className="rounded-xl border border-zinc-800 bg-zinc-900/50 p-4 space-y-3">
          <div className="flex items-center justify-between">
            <div className="flex items-center gap-2 text-sm font-medium text-zinc-100">
              <ShieldCheck className="h-4 w-4 text-emerald-400" />
              Saved Project Approval Rules
            </div>
            <span className="text-[11px] text-zinc-400">
              {approvalRules.length} rule{approvalRules.length === 1 ? '' : 's'}
            </span>
          </div>
          <p className="text-xs text-zinc-400">
            Tools approved with <strong>Always allow in project</strong> auto-approve for that workspace. Revoke any rule below to require prompts again.
          </p>

          {approvalRules.length === 0 ? (
            <p className="text-xs text-zinc-500">No saved project approval rules.</p>
          ) : (
            <div className="space-y-1.5">
              {approvalRules.map((rule) => (
                <div
                  key={rule.id}
                  className="flex items-center justify-between gap-2 rounded-md border border-zinc-800 bg-zinc-950/70 px-2.5 py-2 text-xs"
                >
                  <div className="min-w-0">
                    <div className="font-mono text-zinc-100">{rule.toolName}</div>
                    <div className="truncate text-[11px] text-zinc-500" title={rule.workspacePath}>
                      {rule.workspacePath}
                    </div>
                  </div>
                  <button
                    onClick={() => void deleteApprovalRule(rule.id)}
                    className="rounded p-1 text-zinc-400 hover:bg-rose-500/15 hover:text-rose-300"
                    title="Revoke rule"
                  >
                    <Trash2 className="h-3.5 w-3.5" />
                  </button>
                </div>
              ))}
            </div>
          )}
        </div>
      </div>
    </div>
  );
}
