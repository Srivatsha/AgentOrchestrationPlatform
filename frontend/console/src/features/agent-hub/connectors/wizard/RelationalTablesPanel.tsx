/**
 * File: RelationalTablesPanel.tsx
 * Added 2026-11-19 (build-connection-wizard part B). The SQL Server "Tables and views" panel of the Discover step. The Runner
 * lists, from the execution zone and with the vault login, the tables and views the login can read; the user ticks the ones to
 * offer as read-only items. A tick box per item shows schema.object, the column count and a short description; Select all and
 * Select none work on the whole list; a note says when the list was cut at the platform's bound. The chosen keys and the job id
 * go to the wizard, which sends them in the next save so the generated definition holds exactly those items. A new discovery
 * clears the earlier ticks (they belonged to the earlier job).
 * Updated 2026-11-25 (build-setup-getting-started): the optional `beforeRun` (the wizard's early submit) runs before a discovery in the same click.
 */
import { useEffect } from 'react';
import type { RelationalProposedItem } from '@/shared/api/IConnectionWizardClient';
import { Alert, Button } from '@/shared/ui';
import { FailureAlert, type FrameworkFailure } from '../connectorDisplay';
import { describeRelationalOutcome, describeRelationalProgress, isJobOpen } from './relationalMessages';
import { useBeforeRun } from './useBeforeRun';
import { useRelationalJob } from './useRelationalJob';

/** What the wizard keeps of a finished discovery: the job, its items, whether it was cut, and the keys ticked. */
export interface RelationalDiscoverState {
  jobId: string;
  items: RelationalProposedItem[];
  truncated: boolean;
  keys: string[];
}

/**
 * The tables and views panel.
 * @param props The connection id, the wizard's discovery state and its setter, the poll interval, whether the user may start a discovery, and the login's scope name (named in a refused-login sentence).
 * @returns The Discover button, progress or failure, and the tick-box list with Select all and Select none.
 * @remarks
 * Steps:
 * 1. Discover tables and views posts a discover job; the hook polls it.
 * 2. When it completes with items, the state is replaced with the new job id, its items and no ticks.
 * 3. Each tick adds or removes the item's key; Select all and Select none set every key or none.
 * 4. A truncated list says the platform cut it, so not every table may be listed.
 */
export function RelationalTablesPanel({
  connectionId,
  state,
  onState,
  pollMs,
  canRun = true,
  scopeName,
  beforeRun,
}: {
  connectionId: string;
  state: RelationalDiscoverState | null;
  onState(state: RelationalDiscoverState | null): void;
  pollMs?: number;
  canRun?: boolean;
  scopeName?: string | null;
  beforeRun?: () => Promise<FrameworkFailure | null>;
}) {
  const { job, failure, running, start } = useRelationalJob(pollMs);
  const prep = useBeforeRun(beforeRun);
  const finished = job !== null && !isJobOpen(job);
  const outcome = finished ? describeRelationalOutcome(job, scopeName) : null;

  // A completed discovery replaces the kept state (once per job); its ticks start empty.
  useEffect(() => {
    if (job && job.status === 'Completed' && job.outcomeCode === 'OK' && job.items && job.jobId !== state?.jobId) {
      onState({ jobId: job.jobId, items: job.items, truncated: job.truncated === true, keys: [] });
    }
  }, [job, state?.jobId, onState]);

  /** Ticks or unticks one item. */
  function toggle(key: string, on: boolean) {
    if (!state) return;
    onState({ ...state, keys: on ? [...state.keys.filter((k) => k !== key), key] : state.keys.filter((k) => k !== key) });
  }

  const items = state?.items ?? [];
  return (
    <div className="flex flex-col gap-3" data-testid="tables-panel">
      <p className="text-sm text-ink-soft">The Runner lists the tables and views this login can read. Tick the ones to offer as read-only items. Nothing is changed in the database.</p>
      {canRun ? (
        <div>
          <Button variant="primary" disabled={running || prep.preparing} onClick={() => void prep.run(() => start(connectionId, 'discover'))}>
            {running || prep.preparing ? 'Discovering...' : state ? 'Discover again' : 'Discover tables and views'}
          </Button>
        </div>
      ) : (
        <p className="text-xs text-ink-muted">Discovery needs permission to manage connectors.</p>
      )}
      {prep.prepFailure && <FailureAlert failure={prep.prepFailure} />}
      {failure && <FailureAlert failure={failure} />}
      {job && isJobOpen(job) && (
        <p role="status" className="text-sm text-ink-soft" data-testid="tables-progress">
          {describeRelationalProgress(job)}
        </p>
      )}
      {outcome && outcome.tone !== 'success' && (
        <div data-testid="tables-outcome">
          <Alert tone={outcome.tone === 'expired' ? 'warning' : 'danger'} title={outcome.title}>
            {outcome.message}
          </Alert>
        </div>
      )}
      {state && (
        <div className="flex flex-col gap-2" data-testid="tables-list">
          <div className="flex flex-wrap items-center gap-2">
            <span className="text-sm text-ink">{`${state.keys.length} of ${items.length} ticked`}</span>
            <Button size="sm" variant="ghost" onClick={() => onState({ ...state, keys: items.map((i) => i.key) })}>
              Select all
            </Button>
            <Button size="sm" variant="ghost" onClick={() => onState({ ...state, keys: [] })}>
              Select none
            </Button>
          </div>
          {state.truncated && (
            <Alert tone="info" title="The list was cut">
              The platform lists only part of a very large database. Tables that are not shown here cannot be chosen now.
            </Alert>
          )}
          {items.length === 0 ? (
            <p className="text-sm text-ink-soft">This login cannot read any table or view in this database.</p>
          ) : (
            <div className="overflow-x-auto rounded-md border border-line bg-surface">
              <table className="data-table">
                <caption className="sr-only">Tables and views this login can read</caption>
                <thead>
                  <tr>
                    <th scope="col">
                      <span className="sr-only">Choose</span>
                    </th>
                    <th scope="col">Table or view</th>
                    <th scope="col">Columns</th>
                    <th scope="col">Description</th>
                  </tr>
                </thead>
                <tbody>
                  {items.map((i) => (
                    <tr key={i.key}>
                      <td>
                        <input type="checkbox" aria-label={`Offer ${i.schema}.${i.object}`} checked={state.keys.includes(i.key)} onChange={(e) => toggle(i.key, e.target.checked)} />
                      </td>
                      <td className="font-mono text-xs">{`${i.schema}.${i.object}`}</td>
                      <td className="tabular-nums">{i.columnCount}</td>
                      <td className="text-xs text-ink-soft">{i.description}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          )}
        </div>
      )}
    </div>
  );
}
