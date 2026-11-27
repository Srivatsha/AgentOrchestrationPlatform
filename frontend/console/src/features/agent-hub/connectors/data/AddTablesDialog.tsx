/**
 * File: AddTablesDialog.tsx
 * Added 2026-11-27 (build-project-connections-b, B4; mockup screen 7). "+ Add tables or views": runs the existing relational Discover job
 * (the Runner lists what the connection's login can read), shows each table or view with its kind, marks the ones the connection already
 * has, and adds the ticked ones to the connection's Draft (`POST data-items/tables` with the job id and the keys). Nothing existing is
 * dropped. The change is approved together with the connection. Names and counts only: no row of data is read.
 */
import { useEffect, useMemo, useState } from 'react';
import { useClients } from '@/shared/api/ClientProvider';
import type { DataItem } from '@/shared/api/IConnectionDataClient';
import { Alert, Button } from '@/shared/ui';
import { Dialog } from '@/shared/ui/Dialog';
import { FailureAlert } from '../connectorDisplay';
import { describeRelationalOutcome, describeRelationalProgress, isJobOpen } from '../wizard/relationalMessages';
import { useRelationalJob } from '../wizard/useRelationalJob';
import { dataKindLabel, describeDataFailure } from './dataWords';

/**
 * The add-tables dialog.
 * @param props The connection, the items it already has, the poll interval, and the close and added callbacks.
 * @returns A dialog with Discover, the tick list and Add.
 * @remarks
 * Steps:
 * 1. Discover tables and views posts a discover job; the shared hook polls it.
 * 2. A finished job lists its items; one whose schema.object is already a data item is marked and cannot be ticked again.
 * 3. Add sends the job id and the ticked keys; success closes and tells the page; a refusal is worded in the dialog.
 */
export function AddTablesDialog({ connectionId, existing, pollMs, onClose, onAdded }: { connectionId: string; existing: DataItem[]; pollMs?: number; onClose(): void; onAdded(message: string): void }) {
  const { connectionDataClient } = useClients();
  const { job, failure, running, start } = useRelationalJob(pollMs);
  const [ticked, setTicked] = useState<ReadonlySet<string>>(new Set());
  const [busy, setBusy] = useState(false);
  const [addFailure, setAddFailure] = useState<string | null>(null);
  const present = useMemo(() => new Set(existing.map((e) => (e.schemaObject ?? '').toLowerCase()).filter((s) => s !== '')), [existing]);
  const finished = job !== null && !isJobOpen(job);
  const outcome = finished ? describeRelationalOutcome(job) : null;
  const items = job && job.status === 'Completed' && job.outcomeCode === 'OK' ? (job.items ?? []) : [];

  // A new discovery starts with nothing ticked (the ticks belonged to the earlier job).
  useEffect(() => {
    setTicked(new Set());
  }, [job?.jobId]);

  /** Adds the ticked items to the Draft. */
  async function add() {
    if (!job) return;
    setBusy(true);
    setAddFailure(null);
    try {
      const result = await connectionDataClient.addTables(connectionId, { jobId: job.jobId, keys: [...ticked] });
      onAdded(`${result.keys.length === 1 ? '1 item was' : `${result.keys.length} items were`} added to the draft. They are approved together with the connection.`);
    } catch (e) {
      setAddFailure(describeDataFailure(e, 'add these tables'));
    } finally {
      setBusy(false);
    }
  }

  return (
    <Dialog title="Add tables or views" onClose={onClose} widthClass="max-w-2xl">
      <div className="flex flex-col gap-3" data-testid="add-tables">
        <p className="text-sm text-ink-soft">The Runner lists the tables and views this connection&apos;s login can read. Tick the ones to add. Nothing is changed in the database, and what you add is approved together with the connection.</p>
        <div>
          <Button variant="primary" disabled={running} onClick={() => void start(connectionId, 'discover')}>
            {running ? 'Discovering...' : job ? 'Discover again' : 'Discover tables and views'}
          </Button>
        </div>
        {failure && <FailureAlert failure={failure} />}
        {job && isJobOpen(job) && (
          <p role="status" className="text-sm text-ink-soft">
            {describeRelationalProgress(job)}
          </p>
        )}
        {outcome && outcome.tone !== 'success' && (
          <Alert tone={outcome.tone === 'expired' ? 'warning' : 'danger'} title={outcome.title}>
            {outcome.message}
          </Alert>
        )}
        {finished && outcome?.tone === 'success' && (
          <div className="flex flex-col gap-2" data-testid="add-tables-list">
            {job?.truncated === true && (
              <Alert tone="info" title="The list was cut">
                The platform lists only part of a very large database.
              </Alert>
            )}
            {items.length === 0 ? (
              <p className="text-sm text-ink-soft">This login cannot read any table or view in this database.</p>
            ) : (
              <div className="max-h-80 overflow-auto rounded-md border border-line bg-surface">
                <table className="data-table">
                  <caption className="sr-only">Tables and views this login can read</caption>
                  <thead>
                    <tr>
                      <th scope="col">
                        <span className="sr-only">Add</span>
                      </th>
                      <th scope="col">Table or view</th>
                      <th scope="col">Kind</th>
                      <th scope="col">Columns</th>
                    </tr>
                  </thead>
                  <tbody>
                    {items.map((i) => {
                      const already = present.has(`${i.schema}.${i.object}`.toLowerCase());
                      return (
                        <tr key={i.key}>
                          <td>
                            <input
                              type="checkbox"
                              aria-label={`Add ${i.schema}.${i.object}`}
                              disabled={already}
                              checked={already || ticked.has(i.key)}
                              onChange={(e) => {
                                const next = new Set(ticked);
                                if (e.target.checked) next.add(i.key);
                                else next.delete(i.key);
                                setTicked(next);
                              }}
                            />
                          </td>
                          <td className="font-mono text-xs">
                            {`${i.schema}.${i.object}`}
                            {already && <span className="ml-2 font-sans text-ink-muted">(already added)</span>}
                          </td>
                          <td className="text-xs text-ink-soft">{dataKindLabel(i.objectKind ?? 'tableOrView')}</td>
                          <td className="tabular-nums">{i.columnCount}</td>
                        </tr>
                      );
                    })}
                  </tbody>
                </table>
              </div>
            )}
          </div>
        )}
        {addFailure && (
          <Alert tone="danger" title="Not added">
            <span data-testid="add-failure">{addFailure}</span>
          </Alert>
        )}
        <div className="flex justify-end gap-2">
          <Button onClick={onClose}>Cancel</Button>
          <Button variant="primary" disabled={busy || ticked.size === 0} onClick={() => void add()}>
            {busy ? 'Adding...' : ticked.size === 0 ? 'Add' : `Add ${ticked.size}`}
          </Button>
        </div>
      </div>
    </Dialog>
  );
}
