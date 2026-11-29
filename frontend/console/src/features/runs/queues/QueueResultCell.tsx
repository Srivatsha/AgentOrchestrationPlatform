/**
 * File: QueueResultCell.tsx
 * Added 2026-11-28 (build-queue-dispatch). The Result cell of Runs > Work queues and its small badges. A successful item shows its result as "key: value" text; a failed item shows
 * the failure category badge (Business or System) with its reason code, and its plain message; an item with no result says why in the mockup's words. All values are plain React text.
 */
import type { QueueFailureCategory, QueueItemSummary } from '@/shared/api/IQueueClient';
import { resultState } from './queueItemView';

/**
 * The Business or System badge of a failure.
 * @param category The category, or null (renders nothing).
 */
export function CategoryBadge({ category }: { category: QueueFailureCategory | null | undefined }) {
  if (!category) return null;
  return (
    <span className={`inline-flex rounded-sm px-1.5 py-0.5 text-xs font-medium ${category === 'Business' ? 'bg-warning-tint text-warning' : 'bg-danger-tint text-danger'}`} data-testid={`category-${category}`}>
      {category}
    </span>
  );
}

/**
 * The Result cell for one item.
 * @param item The item.
 * @remarks Steps: ask `resultState`; a result is monospace text; a failure is the category badge, the reason code and the message; none, too large and invalid say so in short; a pending item shows a dash.
 */
export function QueueResultCell({ item }: { item: QueueItemSummary }) {
  const state = resultState(item);
  switch (state.kind) {
    case 'result':
      return <span className="font-mono" data-testid="item-result">{state.summary}</span>;
    case 'failed':
      return (
        <span className="flex flex-wrap items-center gap-1.5" data-testid="item-failure">
          <CategoryBadge category={state.category} />
          {state.reasonCode && <span className="font-mono">{state.reasonCode}</span>}
          {!state.category && !state.reasonCode && !state.message && '—'}
        </span>
      );
    case 'none':
      return <span className="text-ink-muted">No result saved</span>;
    case 'too-large':
      return <span className="text-ink-muted">Result too large to store</span>;
    case 'invalid':
      return <span className="text-ink-muted">Result could not be stored</span>;
    default:
      return <>—</>;
  }
}
