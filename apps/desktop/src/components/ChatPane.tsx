import { useEffect, useLayoutEffect, useRef, useState } from 'react';
import {
  ArrowDown,
  CheckCircle2,
  Landmark,
  Loader2,
  Paperclip,
  Send,
  Square,
  XCircle,
  AlertTriangle,
  Plus,
} from 'lucide-react';
import { useRuntimeStore } from '../store/useRuntimeStore';
import { DecisionCard } from './DecisionCard';
import { MarkdownMessage } from './MarkdownMessage';
import { ModelControls } from './ModelControls';
import { UsageStrip } from './UsageStrip';
import { formatProviderName } from '../utils/providers';
import { formatCost, formatTokens } from '../utils/usage';
import type {
  FileEntryDto,
  PermissionMode,
  VillageDispatchResultDto,
  VillageRouteResultDto,
} from '../types';

interface ComposerAttachment {
  id: string;
  name: string;
  content?: string;
  filePath?: string;
  isLargePaste?: boolean;
}

interface AttachmentPreview { id: string; name: string; content: string; }
const PREVIEWABLE_TEXT_EXTENSIONS = new Set(['txt', 'md', 'json', 'yaml', 'yml', 'toml', 'xml', 'csv', 'log', 'ts', 'tsx', 'js', 'jsx', 'css', 'html', 'cs', 'py', 'rs', 'go', 'sh', 'ps1', 'sql']);

function canPreviewAttachment(attachment: ComposerAttachment, workspacePath?: string): boolean {
  if (attachment.content !== undefined) return true;
  if (!attachment.filePath || !workspacePath) return false;
  const root = workspacePath.replace(/[\\/]+$/, '').replaceAll('\\', '/');
  const source = attachment.filePath.replaceAll('\\', '/');
  if (!source.toLowerCase().startsWith(`${root}/`.toLowerCase())) return false;
  const relative = source.slice(root.length + 1);
  if (relative.split('/').some((segment) => segment === '..' || segment === '.')) return false;
  return PREVIEWABLE_TEXT_EXTENSIONS.has(relative.split('.').pop()?.toLowerCase() ?? '');
}

const BOTTOM_THRESHOLD_PX = 48;

function isNearBottom(el: HTMLElement): boolean {
  return el.scrollHeight - el.scrollTop - el.clientHeight <= BOTTOM_THRESHOLD_PX;
}

function scrollToBottom(el: HTMLElement | null): void {
  if (el) el.scrollTop = el.scrollHeight;
}

export function ChatPane() {
  const {
    sessions,
    activeSessionId,
    turnsBySession,
    queuedTurnsBySession,
    streamingTextByTurn,
    liveUsageByTurn,
    sessionUsage,
    activities,
    pendingDecisions,
    reviewComments,
    enqueueTurn,
    cancelQueuedTurn,
    forkSession,
    clearSessionContext,
    stopTurn,
    setSessionPermissionMode,
    setSessionTaskMode,
    removeReviewComment,
    clearReviewComments,
    setShowNewTaskModal,
    selectSession,
    refreshAll,
    status,
    updateSession,
  } = useRuntimeStore();

  const [prompt, setPrompt] = useState('');
  const [slashNotice, setSlashNotice] = useState<string | null>(null);
  const [attachments, setAttachments] = useState<ComposerAttachment[]>([]);
  const [attachmentPreview, setAttachmentPreview] = useState<AttachmentPreview | null>(null);
  const [previewLoadingId, setPreviewLoadingId] = useState<string | null>(null);
  const [workspaceFiles, setWorkspaceFiles] = useState<FileEntryDto[]>([]);
  const [dragOver, setDragOver] = useState(false);
  const [villageHint, setVillageHint] = useState<VillageRouteResultDto | null>(null);
  const scrollRef = useRef<HTMLDivElement>(null);
  const contentRef = useRef<HTMLDivElement>(null);
  const stickToBottomRef = useRef(true);
  const lastSessionIdRef = useRef<string | null>(null);
  const lastTurnCountRef = useRef(0);
  const [showJumpToLatest, setShowJumpToLatest] = useState(false);

  const session = sessions.find((s) => s.id === activeSessionId) ?? null;
  const turns = session ? turnsBySession[session.id] ?? [] : [];
  const queuedTurns = session ? queuedTurnsBySession[session.id] ?? [] : [];
  const runningTurn = turns.find((t) => t.status === 'Running');
  const liveUsage = runningTurn ? liveUsageByTurn[runningTurn.id] ?? null : null;

  const handleScroll = () => {
    const el = scrollRef.current;
    if (!el) return;
    const nearBottom = isNearBottom(el);
    stickToBottomRef.current = nearBottom;
    setShowJumpToLatest(!nearBottom);
  };

  useEffect(() => {
    if (!session?.cwd) {
      setWorkspaceFiles([]);
      return;
    }
    void window.pocketpilot
      ?.call<FileEntryDto[]>('files.tree', { cwd: session.cwd })
      .then((entries) => setWorkspaceFiles(entries))
      .catch(() => setWorkspaceFiles([]));
  }, [session?.cwd]);

  useEffect(() => {
    if (!session?.cwd || prompt.trim().length < 4 || prompt.trim().startsWith('/')) {
      setVillageHint(null);
      return;
    }
    const timer = window.setTimeout(() => {
      void window.pocketpilot
        ?.call<VillageRouteResultDto>('village.route', {
          workspacePath: session.cwd,
          prompt: prompt.trim(),
        })
        .then((res) => {
          if (res && !res.primary.isTownHall && res.primary.activeSessionId !== session.id) {
            setVillageHint(res);
          } else {
            setVillageHint(null);
          }
        })
        .catch(() => setVillageHint(null));
    }, 260);
    return () => window.clearTimeout(timer);
  }, [session?.cwd, session?.id, prompt]);
  const sessionDecisions = session
    ? pendingDecisions.filter((d) => !d.sessionId || d.sessionId === session.id)
    : [];
  const sessionActivities = session
    ? activities.filter((a) => a.sessionId === session.id).slice(-25)
    : [];

  useLayoutEffect(() => {
    const sessionId = session?.id ?? null;
    const sessionChanged = lastSessionIdRef.current !== sessionId;
    const turnAdded = !sessionChanged && turns.length > lastTurnCountRef.current;
    if (sessionChanged || turnAdded) {
      lastSessionIdRef.current = sessionId;
      stickToBottomRef.current = true;
      setShowJumpToLatest(false);
    }
    lastTurnCountRef.current = turns.length;
    if (stickToBottomRef.current) {
      scrollToBottom(scrollRef.current);
    }
  });

  useEffect(() => {
    const content = contentRef.current;
    if (!content || typeof ResizeObserver === 'undefined') return;
    const observer = new ResizeObserver(() => {
      if (stickToBottomRef.current) {
        scrollToBottom(scrollRef.current);
      }
    });
    observer.observe(content);
    return () => observer.disconnect();
  }, [session?.id]);

  if (!session) {
    return (
      <div className="flex h-full flex-col items-center justify-center p-8 text-center">
        <div className="max-w-sm space-y-3">
          <h2 className="text-lg font-semibold text-zinc-100">
            One workspace. Any agent. Any device.
          </h2>
          <p className="text-sm text-zinc-400">
            Start a local Claude Code or Codex task in any project folder. Closing
            this window never interrupts running agents.
          </p>
          <button
            onClick={() => setShowNewTaskModal(true)}
            className="inline-flex items-center gap-1.5 rounded-md bg-indigo-600 px-3.5 py-2 text-xs font-medium text-white hover:bg-indigo-500"
          >
            <Plus className="h-4 w-4" />
            New Agent Task
          </button>
        </div>
      </div>
    );
  }

  const isRunning = session.status === 'Running';
  const supportsPlanMode = session.provider === 'claude' || session.provider === 'codex';

  const SLASH_COMMANDS = [
    { cmd: '/fork', desc: 'Branch this conversation into a new session' },
    { cmd: '/clear', desc: 'Start a fresh provider context in this thread' },
    { cmd: '/compact', desc: 'Ask the agent to summarize and compact context' },
    { cmd: '/goal ', desc: 'Give the agent an autonomous goal to iterate until verified' },
  ];

  const matchingSlash = prompt.startsWith('/') && !prompt.includes('\n')
    ? SLASH_COMMANDS.filter((s) => s.cmd.startsWith(prompt.split(' ')[0].toLowerCase()))
    : [];

  const mentionMatch = prompt.match(/(?:^|\s)@([^\s@]*)$/);
  const mentionQuery = mentionMatch ? mentionMatch[1].toLowerCase() : null;
  const mentionCandidates = mentionQuery !== null
    ? [
        ...workspaceFiles
          .filter((f) => f.name.toLowerCase().includes(mentionQuery) || f.relativePath.toLowerCase().includes(mentionQuery))
          .slice(0, 6)
          .map((f) => ({ kind: 'file' as const, label: f.relativePath, insert: `@${f.relativePath} ` })),
        ...sessions
          .filter((s) => s.id !== session?.id && s.title.toLowerCase().includes(mentionQuery))
          .slice(0, 3)
          .map((s) => ({ kind: 'session' as const, label: `${s.title} (#${s.shortId})`, insert: `@session:${s.shortId} ` })),
      ]
    : [];

  const handleInsertMention = (insert: string) => {
    setPrompt((prev) => prev.replace(/(^|\s)@[^\s@]*$/, `$1${insert}`));
  };

  const handlePaste = (e: React.ClipboardEvent<HTMLTextAreaElement>) => {
    const pastedText = e.clipboardData.getData('text/plain');
    if (pastedText && pastedText.length > 32 * 1024) {
      e.preventDefault();
      setAttachments((prev) => [
        ...prev,
        {
          id: `${Date.now()}-paste`,
          name: `pasted-text-${Math.round(pastedText.length / 1024)}KB.txt`,
          content: pastedText,
          isLargePaste: true,
        },
      ]);
      return;
    }

    const files = Array.from(e.clipboardData.files);
    if (files.length > 0) {
      e.preventDefault();
      for (const f of files) {
        const filePath = (f as File & { path?: string }).path;
        setAttachments((prev) => [
          ...prev,
          {
            id: `${Date.now()}-${Math.random().toString(36).slice(2, 6)}`,
            name: f.name || 'clipboard-file',
            filePath,
          },
        ]);
      }
    }
  };

  const handleDrop = (e: React.DragEvent) => {
    e.preventDefault();
    setDragOver(false);
    const files = Array.from(e.dataTransfer.files);
    for (const f of files) {
      const filePath = (f as File & { path?: string }).path;
      setAttachments((prev) => [
        ...prev,
        {
          id: `${Date.now()}-${Math.random().toString(36).slice(2, 6)}`,
          name: f.name,
          filePath,
        },
      ]);
    }
  };

  const previewAttachment = async (attachment: ComposerAttachment) => {
    setAttachmentPreview(null);
    if (!canPreviewAttachment(attachment, session?.cwd)) return;
    if (attachment.content !== undefined) {
      setAttachmentPreview({ id: attachment.id, name: attachment.name, content: attachment.content.slice(0, 64 * 1024) });
      return;
    }
    if (!attachment.filePath || !session?.cwd || !window.pocketpilot) return;
    const root = session.cwd.replace(/[\\/]+$/, '');
    const source = attachment.filePath.replaceAll('\\', '/');
    const normalizedRoot = root.replaceAll('\\', '/');
    const prefix = `${normalizedRoot}/`;
    if (!source.toLowerCase().startsWith(prefix.toLowerCase())) return;
    const relativePath = source.slice(prefix.length);
    if (relativePath.split('/').some((segment) => segment === '..' || segment === '.')) return;
    setPreviewLoadingId(attachment.id);
    try {
      const file = await window.pocketpilot.call<{ relativePath: string; content: string }>('files.read', { cwd: session.cwd, relativePath });
      setAttachmentPreview({ id: attachment.id, name: attachment.name, content: file.content.slice(0, 64 * 1024) });
    } catch (error) {
      setAttachmentPreview({ id: attachment.id, name: attachment.name, content: `Preview unavailable\n${String(error)}` });
    } finally { setPreviewLoadingId(null); }
  };

  const handleSubmit = async (e?: React.FormEvent, mode: 'Queue' | 'Steer' = 'Queue') => {
    e?.preventDefault();
    const trimmed = prompt.trim();
    if (!trimmed && reviewComments.length === 0 && attachments.length === 0) return;
    setSlashNotice(null);

    if (trimmed.startsWith('/fork')) {
      const customTitle = trimmed.slice('/fork'.length).trim() || undefined;
      setPrompt('');
      await forkSession(session.id, customTitle);
      return;
    }
    if (trimmed === '/clear') {
      setPrompt('');
      await clearSessionContext(session.id);
      setSlashNotice('Context cleared — next message starts a fresh provider session.');
      return;
    }

    let finalPrompt = trimmed;
    if (trimmed === '/compact') {
      finalPrompt = 'Summarize our progress, key decisions, modified files, and remaining tasks concisely so we can continue cleanly.';
    } else if (trimmed.startsWith('/goal ')) {
      const goal = trimmed.slice('/goal '.length).trim();
      finalPrompt = `Goal: ${goal}\n\nWork autonomously until this goal is completely satisfied and verified with build/tests. Report final verification results when done.`;
    }

    if (attachments.length > 0) {
      const attachBlock = attachments
        .map((a) =>
          a.filePath
            ? `- Attached file: \`${a.filePath}\``
            : `- Attached \`${a.name}\`:\n\`\`\`\n${a.content ?? ''}\n\`\`\``,
        )
        .join('\n');
      finalPrompt = `${attachBlock}${finalPrompt ? `\n\n${finalPrompt}` : ''}`;
      setAttachments([]);
    }

    if (reviewComments.length > 0) {
      const reviewBlock = reviewComments
        .map(
          (c) =>
            `- **${c.filePath}:L${c.startLine}${c.endLine > c.startLine ? `-${c.endLine}` : ''}**: ${c.comment}` +
            (c.snippet.trim() ? `\n  \`\`\`\n  ${c.snippet.trim()}\n  \`\`\`` : ''),
        )
        .join('\n');
      finalPrompt = `Please address these diff review comments:\n${reviewBlock}${finalPrompt ? `\n\n${finalPrompt}` : ''}`;
      clearReviewComments();
    }

    setPrompt('');
    await enqueueTurn(session.id, finalPrompt, mode);
  };

  return (
    <div className="flex h-full flex-col">
      <div className="flex items-center justify-between border-b border-zinc-800 px-4 py-2.5">
        <div>
          <div className="flex items-center gap-2">
            <h2 className="text-sm font-semibold text-zinc-100">
              {session.title}
            </h2>
            <select
              aria-label="Chat provider"
              title="Change provider and carry over the original request and recent messages"
              value={session.provider}
              onChange={(e) => void updateSession(session.id, { provider: e.target.value })}
              disabled={isRunning}
              className="rounded border border-zinc-800 bg-zinc-900 px-1.5 py-0.5 text-[10px] font-medium text-zinc-300 focus:border-indigo-500 focus:outline-none disabled:opacity-50"
            >
              {(status?.providers?.length ? status.providers : ['claude', 'codex', 'antigravity']).map((provider) => (
                <option key={provider} value={provider}>{formatProviderName(provider)}</option>
              ))}
            </select>
            <span className="text-[11px] text-zinc-500">#{session.shortId}</span>
          </div>
          <p className="text-[11px] text-zinc-500">{session.cwd}</p>
        </div>
        <div className="flex items-center gap-2">
          {supportsPlanMode && (
            <div className="inline-flex rounded-md border border-zinc-800 bg-zinc-900 p-0.5" aria-label="Task mode">
              <button
                type="button"
                onClick={() => void setSessionTaskMode(session.id, 'Plan')}
                disabled={isRunning}
                title="Plan mode asks the agent to inspect and propose a plan without changing files."
                aria-pressed={(session.taskMode ?? 'Build') === 'Plan'}
                className={`rounded px-2 py-1 text-[11px] font-medium disabled:opacity-50 ${(session.taskMode ?? 'Build') === 'Plan' ? 'bg-indigo-600/25 text-indigo-200' : 'text-zinc-400 hover:text-zinc-200'}`}
              >
                Plan
              </button>
              <button
                type="button"
                onClick={() => void setSessionTaskMode(session.id, 'Build')}
                disabled={isRunning}
                title="Build mode lets the agent implement changes within the selected permission mode."
                aria-pressed={(session.taskMode ?? 'Build') === 'Build'}
                className={`rounded px-2 py-1 text-[11px] font-medium disabled:opacity-50 ${(session.taskMode ?? 'Build') === 'Build' ? 'bg-emerald-600/20 text-emerald-200' : 'text-zinc-400 hover:text-zinc-200'}`}
              >
                Build
              </button>
            </div>
          )}
          <select
            value={session.permissionMode ?? 'Supervised'}
            onChange={(e) => void setSessionPermissionMode(session.id, e.target.value as PermissionMode)}
            title="Session permission mode"
            className="rounded-md border border-zinc-800 bg-zinc-900 px-2 py-1 text-[11px] text-zinc-200 focus:border-indigo-500 focus:outline-none"
          >
            <option value="Supervised">Supervised</option>
            <option value="AutoAcceptEdits">Auto-accept edits</option>
            <option value="Auto">Auto</option>
            <option value="FullAccess">Full access</option>
          </select>
          {isRunning && (
            <span className="inline-flex items-center gap-1.5 rounded-full bg-emerald-500/15 px-2.5 py-1 text-[11px] font-medium text-emerald-300">
              <Loader2 className="h-3 w-3 animate-spin" />
              Working
            </span>
          )}
        </div>
      </div>

      {supportsPlanMode && (session.taskMode ?? 'Build') === 'Plan' && (
        <div className="flex items-start gap-2 border-b border-indigo-500/25 bg-indigo-500/5 px-4 py-2 text-[11px] text-indigo-100/90">
          <span className="mt-0.5 h-2 w-2 shrink-0 rounded-full bg-indigo-400" />
          <span>
            Plan mode is active. The provider is restricted to read-only planning. Switch to Build when you are ready to make changes.
          </span>
        </div>
      )}

      <div className="relative flex-1 overflow-hidden">
        <div
          ref={scrollRef}
          onScroll={handleScroll}
          className="h-full overflow-y-auto px-5 py-4 space-y-5"
        >
          <div ref={contentRef} className="space-y-5">
            {turns.length === 0 && (
              <div className="rounded-lg border border-zinc-800/80 bg-zinc-900/40 p-4 text-xs text-zinc-400">
                Session ready in <code className="text-zinc-200">{session.cwd}</code>.
                Send a prompt below to begin.
              </div>
            )}

            {turns.map((turn) => {
              const text =
                turn.status === 'Running'
                  ? streamingTextByTurn[turn.id] ?? turn.assistantText ?? ''
                  : turn.assistantText ?? streamingTextByTurn[turn.id] ?? '';
              const turnActivities = sessionActivities.filter((a) => a.turnId === turn.id);

              return (
                <div key={turn.id} className="space-y-3">
                  <div className="flex justify-end">
                    <div className="max-w-[80%] rounded-xl bg-indigo-600/20 border border-indigo-500/30 px-3.5 py-2.5 text-sm text-zinc-100 whitespace-pre-wrap">
                      {turn.prompt}
                    </div>
                  </div>

                  <div className="space-y-2">
                    {turnActivities.length > 0 && (
                      <div className="rounded-lg border border-zinc-800/80 bg-zinc-900/50 px-3 py-2 space-y-1">
                        {turnActivities.map((act) => (
                          <div key={act.id} className="flex items-start gap-2 text-xs text-zinc-400 font-mono">
                            {act.status === 'done' && <CheckCircle2 className="mt-0.5 h-3.5 w-3.5 shrink-0 text-emerald-400" />}
                            {act.status === 'error' && <XCircle className="mt-0.5 h-3.5 w-3.5 shrink-0 text-rose-400" />}
                            {act.status === 'running' && <Loader2 className="mt-0.5 h-3.5 w-3.5 shrink-0 animate-spin text-indigo-400" />}
                            {act.status === 'info' && <AlertTriangle className="mt-0.5 h-3.5 w-3.5 shrink-0 text-amber-400" />}
                            <span className="break-all">{act.text}</span>
                          </div>
                        ))}
                      </div>
                    )}

                    {text && (
                      <div className="rounded-xl border border-zinc-800/80 bg-zinc-900/60 px-4 py-3">
                        <MarkdownMessage content={text} cwd={session.cwd} />
                      </div>
                    )}

                    {turn.status === 'Running' && !text && (
                      <div className="flex items-center gap-2 text-xs text-zinc-400 px-1">
                        <Loader2 className="h-3.5 w-3.5 animate-spin text-indigo-400" />
                        Thinking...
                      </div>
                    )}

                    {turn.status === 'Failed' && turn.error && (
                      <div className="rounded-lg border border-rose-500/30 bg-rose-500/10 px-3 py-2 text-xs text-rose-300">
                        {turn.error}
                      </div>
                    )}

                    {turn.status === 'Interrupted' && (
                      <div className="text-xs italic text-zinc-500 px-1">
                        Turn interrupted
                      </div>
                    )}

                    {turn.status !== 'Running' && turn.usage && (
                      <div className="flex flex-wrap items-center gap-x-2 text-[11px] text-zinc-500 px-1">
                        <span>{formatTokens(turn.usage.inputTokens)} in</span>
                        <span>· {formatTokens(turn.usage.outputTokens)} out</span>
                        {turn.usage.cacheReadTokens > 0 && (
                          <span>· {formatTokens(turn.usage.cacheReadTokens)} cached</span>
                        )}
                        {formatCost(turn.usage.costUsd) && (
                          <span>· {formatCost(turn.usage.costUsd)}</span>
                        )}
                      </div>
                    )}
                  </div>
                </div>
              );
            })}

            {sessionDecisions.map((decision) => (
              <DecisionCard key={decision.id} decision={decision} />
            ))}
          </div>
        </div>

        {showJumpToLatest && (
          <button
            type="button"
            onClick={() => {
              stickToBottomRef.current = true;
              setShowJumpToLatest(false);
              scrollToBottom(scrollRef.current);
            }}
            className="absolute bottom-3 left-1/2 inline-flex -translate-x-1/2 items-center gap-1.5 rounded-full border border-indigo-500/40 bg-zinc-900/95 px-3 py-1.5 text-[11px] font-medium text-indigo-200 shadow-lg backdrop-blur hover:bg-zinc-800"
          >
            <ArrowDown className="h-3.5 w-3.5" />
            Jump to latest
          </button>
        )}
      </div>

      <UsageStrip sessionUsage={sessionUsage?.sessionId === session.id ? sessionUsage : null} liveUsage={liveUsage} />

      <form
        onSubmit={(e) => void handleSubmit(e, 'Queue')}
        onDragOver={(e) => {
          e.preventDefault();
          setDragOver(true);
        }}
        onDragLeave={() => setDragOver(false)}
        onDrop={handleDrop}
        className={`border-t border-zinc-800 bg-zinc-950 p-3 space-y-2 transition-colors ${
          dragOver ? 'bg-indigo-950/30 border-indigo-500/50' : ''
        }`}
      >
        {slashNotice && (
          <div className="flex items-center justify-between rounded-md border border-indigo-500/30 bg-indigo-500/10 px-2.5 py-1 text-[11px] text-indigo-200">
            <span>{slashNotice}</span>
            <button type="button" onClick={() => setSlashNotice(null)} className="text-indigo-300 hover:text-white">×</button>
          </div>
        )}

        {queuedTurns.length > 0 && (
          <div className="space-y-1 rounded-lg border border-zinc-800 bg-zinc-900/60 p-2">
            <div className="text-[10px] font-semibold uppercase tracking-wider text-zinc-400">
              Queued Follow-Ups ({queuedTurns.length})
            </div>
            {queuedTurns.map((q, idx) => (
              <div key={q.id} className="flex items-center justify-between gap-2 text-xs text-zinc-300">
                <span className="truncate">
                  <span className="mr-1.5 font-mono text-[10px] text-zinc-500">#{idx + 1}</span>
                  {q.prompt}
                </span>
                <button
                  type="button"
                  onClick={() => void cancelQueuedTurn(session.id, q.id)}
                  className="shrink-0 rounded px-1.5 py-0.5 text-[10px] text-zinc-400 hover:bg-zinc-800 hover:text-rose-300"
                >
                  Remove
                </button>
              </div>
            ))}
          </div>
        )}

        {matchingSlash.length > 0 && (
          <div className="rounded-lg border border-zinc-800 bg-zinc-900 p-1 space-y-0.5">
            {matchingSlash.map((item) => (
              <button
                key={item.cmd}
                type="button"
                onClick={() => setPrompt(item.cmd)}
                className="flex w-full items-center justify-between rounded px-2 py-1 text-left text-xs hover:bg-zinc-800"
              >
                <span className="font-mono text-indigo-300">{item.cmd}</span>
                <span className="text-[11px] text-zinc-400">{item.desc}</span>
              </button>
            ))}
          </div>
        )}

        {mentionCandidates.length > 0 && (
          <div className="rounded-lg border border-zinc-800 bg-zinc-900 p-1 space-y-0.5">
            {mentionCandidates.map((item) => (
              <button
                key={`${item.kind}:${item.label}`}
                type="button"
                onClick={() => handleInsertMention(item.insert)}
                className="flex w-full items-center justify-between rounded px-2 py-1 text-left text-xs hover:bg-zinc-800"
              >
                <span className="font-mono text-indigo-300">{item.label}</span>
                <span className="text-[10px] uppercase text-zinc-500">{item.kind}</span>
              </button>
            ))}
          </div>
        )}

        {attachments.length > 0 && (
          <div className="flex flex-wrap gap-1.5">
            {attachments.map((att) => (
              <span
                key={att.id}
                className="inline-flex items-center gap-1.5 rounded-md border border-zinc-700 bg-zinc-900 px-2 py-0.5 text-[11px] text-zinc-200"
              >
                <Paperclip className="h-3 w-3 text-zinc-400" />
                <span className="max-w-[200px] truncate font-mono">{att.name}</span>
                {canPreviewAttachment(att, session?.cwd) &&
                  <button type="button" disabled={previewLoadingId === att.id} onClick={() => void previewAttachment(att)}
                    className="text-indigo-300 hover:text-indigo-100 disabled:opacity-50" aria-label={`Preview ${att.name}`}>
                    {previewLoadingId === att.id ? 'Loading…' : 'Preview'}
                  </button>}
                <button
                  type="button"
                  onClick={() => setAttachments((prev) => prev.filter((x) => x.id !== att.id))}
                  className="text-zinc-400 hover:text-white"
                  title="Remove attachment"
                >
                  ×
                </button>
              </span>
            ))}
          </div>
        )}
        {attachmentPreview && attachments.some((attachment) => attachment.id === attachmentPreview.id) && <section aria-label={`Preview of ${attachmentPreview.name}`} className="max-h-56 overflow-auto rounded-lg border border-zinc-700 bg-zinc-950 p-3">
          <div className="mb-2 flex items-center justify-between gap-2 text-xs"><strong className="truncate">Preview · {attachmentPreview.name}</strong>
            <button type="button" onClick={() => setAttachmentPreview(null)} className="text-zinc-400 hover:text-white">Close</button></div>
          <pre className="whitespace-pre-wrap break-words font-mono text-[11px] text-zinc-300">{attachmentPreview.content}{attachmentPreview.content.length >= 64 * 1024 ? '\n[Preview truncated]' : ''}</pre>
        </section>}

        {reviewComments.length > 0 && (
          <div className="flex flex-wrap gap-1.5">
            {reviewComments.map((chip) => (
              <span
                key={chip.id}
                className="inline-flex items-center gap-1.5 rounded-md border border-indigo-500/40 bg-indigo-500/15 px-2 py-0.5 text-[11px] text-indigo-200"
              >
                <span className="font-mono text-indigo-300">
                  {chip.filePath}:L{chip.startLine}
                  {chip.endLine > chip.startLine ? `-${chip.endLine}` : ''}
                </span>
                <span className="max-w-[180px] truncate">{chip.comment}</span>
                <button
                  type="button"
                  onClick={() => removeReviewComment(chip.id)}
                  className="text-indigo-300 hover:text-white"
                  title="Remove review comment"
                >
                  ×
                </button>
              </span>
            ))}
          </div>
        )}
        {villageHint && (
          <div className="flex items-center justify-between gap-2 rounded-lg border border-amber-500/30 bg-amber-950/25 px-2.5 py-1.5 text-[11px] text-amber-200">
            <span className="flex items-center gap-1.5 truncate">
              <Landmark className="h-3.5 w-3.5 shrink-0 text-amber-400" />
              <span className="truncate">
                Village specialist matched: <strong>{villageHint.primary.name}</strong> (Lv.{villageHint.primary.level} · {villageHint.primary.role})
              </span>
            </span>
            <button
              type="button"
              onClick={async () => {
                const text = prompt.trim();
                if (!text) return;
                try {
                  const res = await window.pocketpilot?.call<VillageDispatchResultDto>('village.dispatch', {
                    workspacePath: session.cwd,
                    prompt: text,
                    districtIdOrSlug: villageHint.primary.id,
                    autoRoute: false,
                  });
                  if (res) {
                    setPrompt('');
                    setVillageHint(null);
                    await refreshAll();
                    await selectSession(res.session.id);
                  }
                } catch {
                  // ignore dispatch failure
                }
              }}
              className="shrink-0 rounded bg-amber-600 px-2 py-0.5 text-[10px] font-medium text-white hover:bg-amber-500"
            >
              Refer to {villageHint.primary.name}
            </button>
          </div>
        )}

        <ModelControls key={session.provider} session={session} />
        <div className="flex items-end gap-2 rounded-xl border border-zinc-800 bg-zinc-900/80 px-3 py-2 focus-within:border-indigo-500/60">
          <textarea
            value={prompt}
            onChange={(e) => setPrompt(e.target.value)}
            onPaste={handlePaste}
            onKeyDown={(e) => {
              if (e.key === 'Enter' && (e.ctrlKey || e.metaKey)) {
                e.preventDefault();
                void handleSubmit(undefined, 'Steer');
              } else if (e.key === 'Enter' && !e.shiftKey) {
                e.preventDefault();
                void handleSubmit(undefined, 'Queue');
              }
            }}
            placeholder={
              isRunning
                ? 'Type follow-up to queue (Enter) or steer immediately (Ctrl+Enter)...'
                : 'Ask anything or type / for commands... (Enter to send, Shift+Enter for newline)'
            }
            rows={2}
            className="flex-1 resize-none bg-transparent text-sm text-zinc-100 placeholder-zinc-500 focus:outline-none"
          />
          {isRunning ? (
            <div className="flex items-center gap-1.5">
              {prompt.trim() && (
                <>
                  <button
                    type="submit"
                    className="inline-flex items-center gap-1 rounded-lg border border-indigo-500/40 bg-indigo-600/20 px-2.5 py-1.5 text-xs font-medium text-indigo-200 hover:bg-indigo-600/30"
                    title="Queue message for next turn (Enter)"
                  >
                    Queue
                  </button>
                  <button
                    type="button"
                    onClick={() => void handleSubmit(undefined, 'Steer')}
                    className="inline-flex items-center gap-1 rounded-lg bg-amber-600 px-2.5 py-1.5 text-xs font-medium text-white hover:bg-amber-500"
                    title="Interrupt current turn and steer immediately (Ctrl+Enter)"
                  >
                    Steer
                  </button>
                </>
              )}
              <button
                type="button"
                onClick={() => void stopTurn(session.id)}
                className="inline-flex items-center gap-1 rounded-lg bg-rose-600 px-3 py-1.5 text-xs font-medium text-white hover:bg-rose-500"
              >
                <Square className="h-3 w-3 fill-current" />
                Stop
              </button>
            </div>
          ) : (
            <button
              type="submit"
              disabled={!prompt.trim() && reviewComments.length === 0 && attachments.length === 0}
              className="inline-flex items-center gap-1 rounded-lg bg-indigo-600 px-3 py-1.5 text-xs font-medium text-white hover:bg-indigo-500 disabled:opacity-40"
            >
              <Send className="h-3.5 w-3.5" />
              Send
            </button>
          )}
        </div>
      </form>
    </div>
  );
}
