import { useEffect, useRef, useState } from 'react';
import {
  CheckCircle2,
  Loader2,
  Send,
  Square,
  XCircle,
  AlertTriangle,
  Plus,
} from 'lucide-react';
import { useRuntimeStore } from '../store/useRuntimeStore';
import { DecisionCard } from './DecisionCard';
import { formatProviderName } from '../utils/providers';
import type { PermissionMode } from '../types';

export function ChatPane() {
  const {
    sessions,
    activeSessionId,
    turnsBySession,
    streamingTextByTurn,
    activities,
    pendingDecisions,
    reviewComments,
    startTurn,
    stopTurn,
    setSessionPermissionMode,
    removeReviewComment,
    clearReviewComments,
    setShowNewTaskModal,
  } = useRuntimeStore();

  const [prompt, setPrompt] = useState('');
  const bottomRef = useRef<HTMLDivElement>(null);

  const session = sessions.find((s) => s.id === activeSessionId) ?? null;
  const turns = session ? turnsBySession[session.id] ?? [] : [];
  const sessionDecisions = session
    ? pendingDecisions.filter((d) => !d.sessionId || d.sessionId === session.id)
    : [];
  const sessionActivities = session
    ? activities.filter((a) => a.sessionId === session.id).slice(-25)
    : [];

  useEffect(() => {
    bottomRef.current?.scrollIntoView({ behavior: 'smooth' });
  }, [turns.length, streamingTextByTurn, sessionDecisions.length]);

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

  const handleSubmit = async (e?: React.FormEvent) => {
    e?.preventDefault();
    const trimmed = prompt.trim();
    if ((!trimmed && reviewComments.length === 0) || isRunning) return;

    let finalPrompt = trimmed;
    if (reviewComments.length > 0) {
      const reviewBlock = reviewComments
        .map(
          (c) =>
            `- **${c.filePath}:L${c.startLine}${c.endLine > c.startLine ? `-${c.endLine}` : ''}**: ${c.comment}` +
            (c.snippet.trim() ? `\n  \`\`\`\n  ${c.snippet.trim()}\n  \`\`\`` : ''),
        )
        .join('\n');
      finalPrompt = `Please address these diff review comments:\n${reviewBlock}${trimmed ? `\n\n${trimmed}` : ''}`;
      clearReviewComments();
    }

    setPrompt('');
    await startTurn(session.id, finalPrompt);
  };

  return (
    <div className="flex h-full flex-col">
      <div className="flex items-center justify-between border-b border-zinc-800 px-4 py-2.5">
        <div>
          <div className="flex items-center gap-2">
            <h2 className="text-sm font-semibold text-zinc-100">
              {session.title}
            </h2>
            <span className="rounded bg-zinc-800 px-1.5 py-0.5 text-[10px] font-medium uppercase text-zinc-300">
              {formatProviderName(session.provider)}
            </span>
            <span className="text-[11px] text-zinc-500">#{session.shortId}</span>
          </div>
          <p className="text-[11px] text-zinc-500">{session.cwd}</p>
        </div>
        <div className="flex items-center gap-2">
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

      <div className="flex-1 overflow-y-auto px-5 py-4 space-y-5">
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
                  <div className="rounded-xl border border-zinc-800/80 bg-zinc-900/60 px-4 py-3 text-sm leading-relaxed text-zinc-200 whitespace-pre-wrap">
                    {text}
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
              </div>
            </div>
          );
        })}

        {sessionDecisions.map((decision) => (
          <DecisionCard key={decision.id} decision={decision} />
        ))}

        <div ref={bottomRef} />
      </div>

      <form
        onSubmit={handleSubmit}
        className="border-t border-zinc-800 bg-zinc-950 p-3 space-y-2"
      >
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
        <div className="flex items-end gap-2 rounded-xl border border-zinc-800 bg-zinc-900/80 px-3 py-2 focus-within:border-indigo-500/60">
          <textarea
            value={prompt}
            onChange={(e) => setPrompt(e.target.value)}
            onKeyDown={(e) => {
              if (e.key === 'Enter' && !e.shiftKey) {
                e.preventDefault();
                void handleSubmit();
              }
            }}
            placeholder={
              isRunning
                ? 'Agent is working... click Stop to interrupt'
                : 'Ask anything... (Enter to send, Shift+Enter for newline)'
            }
            disabled={isRunning}
            rows={2}
            className="flex-1 resize-none bg-transparent text-sm text-zinc-100 placeholder-zinc-500 focus:outline-none disabled:opacity-50"
          />
          {isRunning ? (
            <button
              type="button"
              onClick={() => void stopTurn(session.id)}
              className="inline-flex items-center gap-1 rounded-lg bg-rose-600 px-3 py-1.5 text-xs font-medium text-white hover:bg-rose-500"
            >
              <Square className="h-3 w-3 fill-current" />
              Stop
            </button>
          ) : (
            <button
              type="submit"
              disabled={!prompt.trim() && reviewComments.length === 0}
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
