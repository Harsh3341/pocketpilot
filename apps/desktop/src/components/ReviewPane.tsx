import { useEffect, useState } from 'react';
import { ArrowRight, FileDiff, GitBranch, MessageSquare, RefreshCw, Send, Trash2 } from 'lucide-react';
import { useRuntimeStore } from '../store/useRuntimeStore';
import { MissionCandidateReview } from './MissionCandidateReview';
import type { PullRequestFeedbackDto } from '../types';

export function ReviewPane({ missionId }: { missionId?: string } = {}) {
  if (missionId) return <MissionCandidateReview missionId={missionId} />;
  return <SessionReviewPane />;
}

function SessionReviewPane() {
  const {
    sessions,
    activeSessionId,
    gitStatus,
    reviewComments,
    refreshGitStatus,
    openGitDiff,
    removeReviewComment,
    clearReviewComments,
    enqueueTurn,
    setActiveTab,
    setSessionTaskMode,
  } = useRuntimeStore();
  const session = sessions.find((item) => item.id === activeSessionId);
  const changes = gitStatus?.changes ?? [];
  const [feedback, setFeedback] = useState<PullRequestFeedbackDto | null>(null);
  const [selectedFeedback, setSelectedFeedback] = useState<Set<string>>(new Set());
  const [feedbackLoading, setFeedbackLoading] = useState(false);
  const [feedbackSending, setFeedbackSending] = useState(false);

  const loadFeedback = async (cwd: string) => {
    setFeedbackLoading(true);
    try {
      const result = await window.pocketpilot?.call<PullRequestFeedbackDto>('git.pr.feedback', { cwd });
      const next = result ?? { exists: false, items: [], error: 'Runtime bridge is unavailable.' };
      setFeedback(next);
      setSelectedFeedback(new Set(next.items.map((item) => item.id)));
    } catch (error) {
      setFeedback({ exists: false, items: [], error: error instanceof Error ? error.message : String(error) });
      setSelectedFeedback(new Set());
    } finally {
      setFeedbackLoading(false);
    }
  };

  useEffect(() => {
    if (!session?.cwd) {
      setFeedback(null);
      setSelectedFeedback(new Set());
      return;
    }
    void loadFeedback(session.cwd);
  }, [session?.cwd]);

  if (!session) {
    return <div className="h-full overflow-y-auto p-4 md:p-5">
      <MissionCandidateReview />
      <div className="mt-4 flex items-center justify-center rounded-lg border border-dashed border-zinc-800 px-4 py-8 text-xs text-zinc-500">Open a session to review workspace changes.</div>
    </div>;
  }

  const sendComments = async () => {
    if (reviewComments.length === 0) return;
    setFeedbackSending(true);
    try {
      await setSessionTaskMode(session.id, 'Build');
      const feedback = reviewComments.map((comment) =>
        `- ${comment.filePath}:L${comment.startLine}${comment.endLine > comment.startLine ? `-${comment.endLine}` : ''}: ${comment.comment}` +
        (comment.snippet.trim() ? `\n  \`${comment.snippet.trim().replace(/\r?\n/g, '\n  ')}\`` : ''),
      ).join('\n');
      if (await enqueueTurn(session.id, `Please address these review comments against the current changes:\n\n${feedback}`)) {
        clearReviewComments();
        setActiveTab('chat');
      }
    } finally {
      setFeedbackSending(false);
    }
  };

  const sendPullRequestFeedback = async () => {
    const selected = feedback?.items.filter((item) => selectedFeedback.has(item.id)) ?? [];
    if (selected.length === 0) return;
    setFeedbackSending(true);
    try {
      await setSessionTaskMode(session.id, 'Build');
      const notes = selected.map((item) => {
        const location = item.path ? ` (${item.path}${item.line ? `:L${item.line}` : ''})` : '';
        const link = item.url ? `\n  ${item.url}` : '';
        return `- ${item.kind} by ${item.author}${location}:\n  ${item.body.replace(/\r?\n/g, '\n  ')}${link}`;
      }).join('\n');
      if (await enqueueTurn(session.id, `Please address the selected pull request feedback for PR #${feedback?.number ?? ''}. Inspect the current code, fix the root causes, and verify the changes.\n\n${notes}`)) {
        setActiveTab('chat');
      }
    } finally {
      setFeedbackSending(false);
    }
  };

  return (
    <div className="h-full overflow-y-auto">
      <div className="mx-auto w-full max-w-6xl px-5 pt-5">
        <MissionCandidateReview />
      </div>
      <div className="sticky top-0 z-10 flex items-center justify-between border-b border-zinc-800 bg-zinc-950/95 px-5 py-4 backdrop-blur">
        <div>
          <div className="flex items-center gap-2">
            <FileDiff className="h-4 w-4 text-emerald-300" />
            <h1 className="text-sm font-semibold">Review changes</h1>
            {reviewComments.length > 0 && <span className="rounded-full bg-indigo-500/15 px-2 py-0.5 text-[10px] text-indigo-200">{reviewComments.length} comment{reviewComments.length === 1 ? '' : 's'}</span>}
          </div>
          <p className="mt-1 flex items-center gap-1.5 text-xs text-zinc-500">
            <GitBranch className="h-3 w-3" /> {gitStatus?.branch ?? 'No Git branch'} · {changes.length} changed file{changes.length === 1 ? '' : 's'} · +{gitStatus?.totalAdditions ?? 0} / −{gitStatus?.totalDeletions ?? 0}
          </p>
        </div>
        <button type="button" onClick={() => void refreshGitStatus(session.cwd)} className="inline-flex items-center gap-1.5 rounded border border-zinc-800 px-2.5 py-1.5 text-[11px] text-zinc-300 hover:bg-zinc-900">
          <RefreshCw className="h-3 w-3" /> Refresh
        </button>
      </div>

      <div className="mx-auto grid w-full max-w-5xl gap-5 p-5 lg:grid-cols-[minmax(0,1fr)_minmax(260px,0.7fr)]">
        <section className="min-w-0">
          <div className="mb-2 flex items-center justify-between">
            <h2 className="text-xs font-semibold text-zinc-300">Changed files</h2>
            <button type="button" onClick={() => setActiveTab('diff')} className="inline-flex items-center gap-1 text-[11px] text-indigo-300 hover:text-indigo-200">
              Open diff viewer <ArrowRight className="h-3 w-3" />
            </button>
          </div>
          <div className="overflow-hidden rounded-lg border border-zinc-800 bg-zinc-950">
            {changes.length === 0 ? (
              <div className="px-4 py-8 text-center text-xs text-zinc-500">No uncommitted changes to review.</div>
            ) : changes.map((change) => (
              <button
                type="button"
                key={change.path}
                onClick={() => void openGitDiff(session.cwd, change.path)}
                className="flex w-full items-center gap-3 border-b border-zinc-800/70 px-3 py-2.5 text-left last:border-b-0 hover:bg-zinc-900/70"
              >
                <FileDiff className="h-3.5 w-3.5 shrink-0 text-zinc-500" />
                <span className="min-w-0 flex-1 truncate font-mono text-[11px] text-zinc-200">{change.path}</span>
                <span className="rounded bg-zinc-900 px-1.5 py-0.5 text-[10px] text-zinc-500">{change.status}</span>
                <span className="shrink-0 font-mono text-[10px]"><span className="text-emerald-400">+{change.additions}</span> <span className="text-rose-400">−{change.deletions}</span></span>
              </button>
            ))}
          </div>
        </section>

        <section>
          <div className="mb-2 flex items-center justify-between">
            <h2 className="flex items-center gap-1.5 text-xs font-semibold text-zinc-300"><MessageSquare className="h-3.5 w-3.5" /> Review feedback</h2>
            {reviewComments.length > 0 && <button type="button" onClick={clearReviewComments} className="text-[10px] text-zinc-500 hover:text-zinc-300">Clear all</button>}
          </div>
          <div className="space-y-2">
            {reviewComments.length === 0 ? (
              <div className="rounded-lg border border-dashed border-zinc-800 px-4 py-6 text-center text-[11px] text-zinc-500">Open a file diff and attach comments to exact lines. They will collect here.</div>
            ) : reviewComments.map((comment) => (
              <div key={comment.id} className="rounded-lg border border-zinc-800 bg-zinc-950 p-3">
                <div className="flex items-start justify-between gap-2">
                  <button type="button" onClick={() => void openGitDiff(session.cwd, comment.filePath)} className="truncate font-mono text-[10px] text-indigo-300 hover:text-indigo-200">
                    {comment.filePath}:L{comment.startLine}{comment.endLine > comment.startLine ? `-${comment.endLine}` : ''}
                  </button>
                  <button type="button" onClick={() => removeReviewComment(comment.id)} aria-label="Remove review comment" className="text-zinc-600 hover:text-rose-300"><Trash2 className="h-3 w-3" /></button>
                </div>
                <p className="mt-2 text-xs leading-relaxed text-zinc-300">{comment.comment}</p>
              </div>
            ))}
            {reviewComments.length > 0 && (
              <button type="button" onClick={() => void sendComments()} disabled={feedbackSending} className="mt-1 inline-flex w-full items-center justify-center gap-1.5 rounded-md bg-indigo-600 px-3 py-2 text-xs font-medium text-white hover:bg-indigo-500 disabled:opacity-40">
                <Send className="h-3.5 w-3.5" /> Send feedback to agent
              </button>
            )}
          </div>
        </section>

        <section className="lg:col-span-2">
          <div className="mb-2 flex items-center justify-between">
            <h2 className="flex items-center gap-1.5 text-xs font-semibold text-zinc-300"><GitBranch className="h-3.5 w-3.5" /> Pull request feedback</h2>
            <div className="flex items-center gap-2">
              {feedback?.items.length ? (
                <button type="button" onClick={() => setSelectedFeedback(selectedFeedback.size === feedback.items.length ? new Set() : new Set(feedback.items.map((item) => item.id)))} className="text-[10px] text-zinc-500 hover:text-zinc-300">
                  {selectedFeedback.size === feedback.items.length ? 'Clear selection' : 'Select all'}
                </button>
              ) : null}
              <button type="button" onClick={() => void loadFeedback(session.cwd)} disabled={feedbackLoading} className="inline-flex items-center gap-1 text-[10px] text-indigo-300 hover:text-indigo-200 disabled:opacity-50">
                <RefreshCw className={`h-3 w-3 ${feedbackLoading ? 'animate-spin' : ''}`} /> Refresh
              </button>
            </div>
          </div>
          {feedbackLoading && !feedback ? (
            <p className="rounded-lg border border-zinc-800 bg-zinc-950 px-3 py-4 text-xs text-zinc-500">Loading pull request feedback…</p>
          ) : feedback?.items.length ? (
            <div className="space-y-2">
              {feedback.items.map((item) => (
                <label key={item.id} className="flex cursor-pointer items-start gap-3 rounded-lg border border-zinc-800 bg-zinc-950 p-3 hover:border-zinc-700">
                  <input
                    type="checkbox"
                    checked={selectedFeedback.has(item.id)}
                    onChange={(event) => setSelectedFeedback((current) => {
                      const next = new Set(current);
                      if (event.target.checked) next.add(item.id); else next.delete(item.id);
                      return next;
                    })}
                    className="mt-0.5 accent-indigo-500"
                  />
                  <span className="min-w-0 flex-1">
                    <span className="flex flex-wrap items-center gap-2 text-[10px] text-zinc-500">
                      <strong className="text-zinc-300">{item.author}</strong>
                      <span>{item.kind}</span>
                      {item.path && <span className="font-mono text-indigo-300">{item.path}{item.line ? `:L${item.line}` : ''}</span>}
                      {item.url && <a href={item.url} target="_blank" rel="noreferrer" onClick={(event) => event.stopPropagation()} className="text-indigo-300 hover:underline">Open comment</a>}
                    </span>
                    <span className="mt-1 block whitespace-pre-wrap text-xs leading-relaxed text-zinc-300">{item.body}</span>
                  </span>
                </label>
              ))}
              <button type="button" onClick={() => void sendPullRequestFeedback()} disabled={selectedFeedback.size === 0 || feedbackSending} className="inline-flex items-center gap-1.5 rounded-md bg-indigo-600 px-3 py-2 text-xs font-medium text-white hover:bg-indigo-500 disabled:opacity-40">
                <Send className="h-3.5 w-3.5" /> Send {selectedFeedback.size} selected item{selectedFeedback.size === 1 ? '' : 's'} to agent
              </button>
            </div>
          ) : (
            <p className="rounded-lg border border-dashed border-zinc-800 px-3 py-4 text-xs text-zinc-500">
              {feedback?.error ?? (feedback?.exists ? 'No PR review comments yet.' : 'No pull request found for this branch.')}
            </p>
          )}
        </section>
      </div>
    </div>
  );
}
