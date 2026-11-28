/**
 * File: QueueAddSummary.tsx
 * Added 2026-11-28 (build-queue-dispatch). The run page's step detail for an Add to work queue step (`queue.add_item`). The output is recognised by its shape (a queueId
 * with either an itemId, for one item, or added, skipped and itemIds, for a bulk add), so no node type is passed in, like ReadTableSummary. One item shows its id and reference;
 * a bulk add shows how many rows were added and skipped; an exact replay of the step (a retry or replay adds nothing again) shows the "Already added" badge.
 * Every value comes from workflow data and is shown as PLAIN TEXT only.
 */

/** What the step details need from an Add to work queue output. */
export interface QueueAddResult {
  readonly kind: 'single' | 'bulk';
  readonly itemId: string | null;
  readonly reference: string | null;
  readonly batchId: string | null;
  readonly added: number | null;
  readonly skipped: number | null;
  readonly duplicate: boolean;
}

/**
 * Reads an Add to work queue output out of a step's output text.
 * @param output The step output text (redacted JSON), or null.
 * @param shortened True when the Gateway cut the text; it is then not valid JSON and is never read.
 * @returns The facts, or null when the text is absent, shortened, not JSON, or not shaped like this step's output.
 * @remarks Steps: refuse absent or shortened text; parse; require an object with a queueId text; one item has an itemId text, a bulk add has a numeric added and an itemIds list; take only the members this view shows, defensively typed.
 */
export function parseQueueAddOutput(output: string | null, shortened: boolean): QueueAddResult | null {
  if (output === null || shortened) return null;
  let value: unknown;
  try {
    value = JSON.parse(output);
  } catch {
    return null;
  }
  if (typeof value !== 'object' || value === null || Array.isArray(value)) return null;
  const root = value as Record<string, unknown>;
  if (typeof root.queueId !== 'string') return null;
  const text = (v: unknown) => (typeof v === 'string' && v !== '' ? v : null);
  const duplicate = root.duplicate === true;
  if (typeof root.itemId === 'string') {
    return { kind: 'single', itemId: root.itemId, reference: text(root.reference), batchId: text(root.batchId), added: null, skipped: null, duplicate };
  }
  if (typeof root.added === 'number' && Array.isArray(root.itemIds)) {
    return { kind: 'bulk', itemId: null, reference: null, batchId: text(root.batchId), added: root.added, skipped: typeof root.skipped === 'number' ? root.skipped : 0, duplicate };
  }
  return null;
}

/**
 * The Add to work queue section of the step details.
 * @param props The parsed result.
 * @returns A labelled section: the item id and reference (or the added and skipped counts), the batch, and the "Already added" badge for a replay.
 */
export function QueueAddSummary({ result }: { result: QueueAddResult }) {
  return (
    <section className="flex flex-col gap-1" data-testid="queue-add-summary" aria-label="Add to work queue result">
      <h4 className="text-xs font-medium uppercase tracking-wide text-ink-soft">
        Add to work queue
        {result.duplicate && (
          <span className="ml-2 rounded-sm bg-warning-tint px-1.5 py-0.5 text-xs normal-case text-warning" data-testid="queue-add-duplicate">
            Already added
          </span>
        )}
      </h4>
      <dl className="grid grid-cols-[auto,1fr] gap-x-4 gap-y-0.5">
        {result.kind === 'single' ? (
          <>
            <dt className="text-ink-soft">Item</dt>
            <dd className="font-mono" data-testid="queue-add-item-id">{result.itemId}</dd>
            <dt className="text-ink-soft">Reference</dt>
            <dd className="font-mono" data-testid="queue-add-reference">{result.reference ?? '—'}</dd>
          </>
        ) : (
          <>
            <dt className="text-ink-soft">Added</dt>
            <dd data-testid="queue-add-added">{result.added}</dd>
            <dt className="text-ink-soft">Skipped</dt>
            <dd data-testid="queue-add-skipped">{result.skipped}</dd>
          </>
        )}
        {result.batchId && (
          <>
            <dt className="text-ink-soft">Batch</dt>
            <dd className="font-mono">{result.batchId}</dd>
          </>
        )}
      </dl>
      {result.duplicate && <p className="text-xs text-ink-muted">This step ran before (a retry or a replay), so nothing was added again.</p>}
    </section>
  );
}
