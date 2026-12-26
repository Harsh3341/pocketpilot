import { Inbox } from 'lucide-react';
import { useRuntimeStore } from '../store/useRuntimeStore';
import { DecisionCard } from './DecisionCard';
import { EmptyState, Panel, StatusBadge } from './ui/Primitives';

export function InboxPane() {
  const { pendingDecisions } = useRuntimeStore();

  return (
    <Panel
      title="Universal Inbox"
      description="Approvals and agent questions across every workspace and provider. Resolving here immediately updates Telegram and all other connected clients."
      className="h-full rounded-none border-x-0 border-t-0 bg-[var(--surface-base)]"
      actions={<StatusBadge status={pendingDecisions.length ? `${pendingDecisions.length} needs attention` : 'All clear'} tone={pendingDecisions.length ? 'warning' : 'success'} />}
      contentClassName="overflow-y-auto p-4 sm:p-5"
    >
      <div className="space-y-4">
        {pendingDecisions.length === 0 ? (
          <EmptyState
            icon={<Inbox className="h-8 w-8" />}
            title="All caught up"
            description="No pending approvals or questions right now. New decisions will appear here."
            className="border-0 py-16"
          />
        ) : (
          pendingDecisions.map((decision) => (
            <DecisionCard key={decision.id} decision={decision} />
          ))
        )}
      </div>
    </Panel>
  );
}
