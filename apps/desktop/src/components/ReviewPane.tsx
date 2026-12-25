import { ArrowRight, FileDiff, GitBranch, MessageSquare, RefreshCw, Send, Trash2 } from 'lucide-react';
import { useRuntimeStore } from '../store/useRuntimeStore';

export function ReviewPane() {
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

  if (!session) {
    return <div className="flex h-full items-center justify-center text-xs text-zinc-500">Open a session to review workspace changes.</div>;
  }

  const sendComments = async () => {
    if (reviewComments.length === 0) return;
    await setSessionTaskMode(session.id, 'Build');
    const feedback = reviewComments.map((comment) =>
      `- ${comment.filePath}:L${comment.startLine}${comment.endLine > comment.startLine ? `-${comment.endLine}` : ''}: ${comment.comment}` +
      (comment.snippet.trim() ? `\n  \`${comment.snippet.trim().replace(/\r?\n/g, '\n  ')}\`` : ''),
    ).join('\n');
    await enqueueTurn(session.id, `Please address these review comments against the current changes:\n\n${feedback}`);
    clearReviewComments();
    setActiveTab('chat');
  };

  return (
    <div className="h-full overflow-y-auto">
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
              <button type="button" onClick={() => void sendComments()} className="mt-1 inline-flex w-full items-center justify-center gap-1.5 rounded-md bg-indigo-600 px-3 py-2 text-xs font-medium text-white hover:bg-indigo-500">
                <Send className="h-3.5 w-3.5" /> Send feedback to agent
              </button>
            )}
          </div>
        </section>
      </div>
    </div>
  );
}
