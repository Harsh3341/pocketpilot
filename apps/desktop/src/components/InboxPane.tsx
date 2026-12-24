import { Inbox } from 'lucide-react';
import { useRuntimeStore } from '../store/useRuntimeStore';
import { DecisionCard } from './DecisionCard';

export function InboxPane() {
  const { pendingDecisions } = useRuntimeStore();

  return (
    <div className="flex h-full flex-col">
      <div className="border-b border-zinc-800 px-5 py-3">
        <h2 className="text-sm font-semibold text-zinc-100">Universal Inbox</h2>
        <p className="text-xs text-zinc-400">
          Approvals and agent questions across every workspace and provider. Resolving
          here immediately updates Telegram and all other connected clients.
        </p>
      </div>

      <div className="flex-1 overflow-y-auto p-5 space-y-4">
        {pendingDecisions.length === 0 ? (
          <div className="flex flex-col items-center justify-center py-16 text-center text-zinc-500">
            <Inbox className="h-8 w-8 mb-2 text-zinc-700" />
            <p className="text-sm font-medium text-zinc-300">All caught up</p>
            <p className="text-xs text-zinc-500 mt-1">
              No pending approvals or questions right now.
            </p>
          </div>
        ) : (
          pendingDecisions.map((decision) => (
            <DecisionCard key={decision.id} decision={decision} />
          ))
        )}
      </div>
    </div>
  );
}
