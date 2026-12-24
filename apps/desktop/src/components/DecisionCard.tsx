import { useState } from 'react';
import { ShieldAlert, HelpCircle, Check, X } from 'lucide-react';
import { useRuntimeStore } from '../store/useRuntimeStore';
import type { PendingDecisionDto, QuestionAnswerDto } from '../types';

export function DecisionCard({ decision }: { decision: PendingDecisionDto }) {
  const { resolveApproval, resolveQuestion } = useRuntimeStore();
  const [answers, setAnswers] = useState<Record<string, string>>({});
  const [submitting, setSubmitting] = useState(false);

  if (decision.kind === 'Approval') {
    const summary =
      typeof decision.payload?.command === 'string'
        ? decision.payload.command
        : JSON.stringify(decision.payload ?? {}, null, 2);

    return (
      <div className="rounded-xl border border-amber-500/40 bg-amber-500/5 p-3.5 space-y-2.5">
        <div className="flex items-center justify-between gap-2">
          <div className="flex items-center gap-2 text-xs font-semibold text-amber-300">
            <ShieldAlert className="h-4 w-4" />
            <span>Approval Needed · {decision.source}</span>
            <span className="rounded bg-zinc-800 px-1.5 py-0.5 font-mono text-[10px] text-zinc-200">
              {decision.toolName}
            </span>
          </div>
          <span className="text-[10px] font-mono text-zinc-500">#{decision.id}</span>
        </div>

        <pre className="max-h-40 overflow-auto rounded-lg bg-zinc-950/90 p-2.5 text-xs font-mono text-zinc-200 whitespace-pre-wrap break-all">
          {summary}
        </pre>

        <div className="flex flex-wrap items-center gap-2">
          <button
            disabled={submitting}
            onClick={async () => {
              setSubmitting(true);
              await resolveApproval(decision.id, 'Allow', false);
            }}
            className="inline-flex items-center gap-1 rounded-md bg-emerald-600 px-3 py-1.5 text-xs font-medium text-white hover:bg-emerald-500 disabled:opacity-50"
          >
            <Check className="h-3.5 w-3.5" />
            Approve
          </button>
          <button
            disabled={submitting}
            onClick={async () => {
              setSubmitting(true);
              await resolveApproval(decision.id, 'Allow', true);
            }}
            className="inline-flex items-center gap-1 rounded-md border border-emerald-500/40 bg-emerald-500/10 px-3 py-1.5 text-xs font-medium text-emerald-200 hover:bg-emerald-500/20 disabled:opacity-50"
          >
            Always allow in project
          </button>
          <button
            disabled={submitting}
            onClick={async () => {
              setSubmitting(true);
              await resolveApproval(decision.id, 'Deny', false);
            }}
            className="inline-flex items-center gap-1 rounded-md bg-zinc-800 px-3 py-1.5 text-xs font-medium text-zinc-200 hover:bg-rose-600 hover:text-white disabled:opacity-50"
          >
            <X className="h-3.5 w-3.5" />
            Deny
          </button>
        </div>
      </div>
    );
  }

  const questions = decision.questions ?? [];

  const handleSubmitQuestions = async () => {
    setSubmitting(true);
    const list: QuestionAnswerDto[] = questions
      .map((q) => ({ question: q.question, answer: (answers[q.question] ?? '').trim() }))
      .filter((a) => a.answer.length > 0);
    await resolveQuestion(decision.id, list.length > 0 ? list : null);
  };

  return (
    <div className="rounded-xl border border-indigo-500/40 bg-indigo-500/5 p-3.5 space-y-3">
      <div className="flex items-center justify-between">
        <div className="flex items-center gap-2 text-xs font-semibold text-indigo-300">
          <HelpCircle className="h-4 w-4" />
          <span>Question from {decision.source}</span>
          {decision.hasSecretFields && (
            <span className="rounded bg-amber-500/20 px-1.5 py-0.5 text-[10px] text-amber-300">
              Local-only secret input
            </span>
          )}
        </div>
        <span className="text-[10px] font-mono text-zinc-500">#{decision.id}</span>
      </div>

      <div className="space-y-3">
        {questions.map((q) => (
          <div key={q.question} className="space-y-1.5">
            <div className="text-xs font-medium text-zinc-200">{q.question}</div>
            {q.options.length > 0 && (
              <div className="flex flex-wrap gap-1.5">
                {q.options.map((opt) => {
                  const selected = answers[q.question] === opt.label;
                  return (
                    <button
                      key={opt.label}
                      type="button"
                      onClick={() => setAnswers((prev) => ({ ...prev, [q.question]: opt.label }))}
                      className={`rounded-md border px-2.5 py-1 text-xs transition ${
                        selected
                          ? 'border-indigo-500 bg-indigo-600 text-white'
                          : 'border-zinc-700 bg-zinc-900 text-zinc-300 hover:border-zinc-500'
                      }`}
                    >
                      {opt.label}
                    </button>
                  );
                })}
              </div>
            )}
            <input
              type={q.isSecret ? 'password' : 'text'}
              value={answers[q.question] ?? ''}
              onChange={(e) => setAnswers((prev) => ({ ...prev, [q.question]: e.target.value }))}
              placeholder={q.isSecret ? 'Enter secret value (stays local)...' : 'Type a custom answer...'}
              className="w-full rounded-md border border-zinc-800 bg-zinc-950 px-2.5 py-1.5 text-xs text-zinc-100 placeholder-zinc-500 focus:border-indigo-500 focus:outline-none"
            />
          </div>
        ))}
      </div>

      <div className="flex items-center gap-2">
        <button
          disabled={submitting}
          onClick={() => void handleSubmitQuestions()}
          className="rounded-md bg-indigo-600 px-3 py-1.5 text-xs font-medium text-white hover:bg-indigo-500 disabled:opacity-50"
        >
          Submit Answer
        </button>
        <button
          disabled={submitting}
          onClick={() => {
            setSubmitting(true);
            void resolveQuestion(decision.id, null);
          }}
          className="rounded-md bg-zinc-800 px-3 py-1.5 text-xs font-medium text-zinc-300 hover:bg-zinc-700 disabled:opacity-50"
        >
          Skip
        </button>
      </div>
    </div>
  );
}
