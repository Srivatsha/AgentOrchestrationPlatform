/**
 * File: DataTab.tsx
 * Added 2026-11-27 (build-project-connections-b, B4; mockup screen 7). The "Data (N)" tab of a relational connection, in place of
 * "Readable items": what agents and steps may read, as a table of Name / Kind / Reads from / Inputs / Status, with "+ Add tables or
 * views", "+ Write a query" and the row actions Edit (queries), Remove (confirmed) and Make a tool (opens the Tools tab with that item
 * ticked). Status is Approved, Draft, Waiting for approval, or Removed when approved (with the tooltip that pinned tools keep running).
 * Read-only without `connectors.manage` (the server's `canEdit`), for an archived connection, and for a legacy connection on a shared
 * definition (a link to the definition screen). The footer says only approved items are usable and that changes are approved together
 * with the connection. Everything is shown as plain text.
 */
import { useState } from 'react';
import { useSearchParams } from 'react-router-dom';
import { useClients } from '@/shared/api/ClientProvider';
import type { ConnectionSummary } from '@/shared/api/IConnectorFrameworkClient';
import type { DataItem, DataItemList } from '@/shared/api/IConnectionDataClient';
import { Alert, Button, ReadOnlyNote } from '@/shared/ui';
import { ConfirmDialog } from '@/shared/ui/ConfirmDialog';
import { HubLoadNotice } from '../../HubParts';
import { useHubLoad, type HubLoad } from '../../useHubLoad';
import { AddTablesDialog } from './AddTablesDialog';
import { QueryEditor } from './QueryEditor';
import { REMOVED_TOOLTIP, dataKindLabel, dataStatusWords, describeDataFailure, parameterTypeWords } from './dataWords';

/** The tint and mark of each status, so a status is never colour alone. */
const TONE_CLASS: Record<string, string> = {
  ok: 'bg-success-tint text-ink',
  wait: 'bg-warning-tint text-ink',
  draft: 'bg-surface-2 text-ink-soft',
  removed: 'bg-danger-tint text-ink',
};

/** The footer sentence of the mockup. */
export const DATA_FOOTER = 'Only approved items can be used by projects, tools and agents. Changes are approved together with the connection.';

/**
 * Loads the data items of a connection (shared by the tab label's count and the tab itself).
 * @param connectionId The connection.
 * @param enabled False for a connection type with no Data tab: nothing is requested.
 * @returns The load state (ready with null when disabled) and a reload function.
 */
export function useDataItems(connectionId: string, enabled: boolean) {
  const { connectionDataClient } = useClients();
  return useHubLoad<DataItemList | null>(() => (enabled ? connectionDataClient.listDataItems(connectionId) : Promise.resolve(null)), [connectionDataClient, connectionId, enabled]);
}

/**
 * One status chip.
 * @param props The item's status value.
 * @returns A word in a tinted chip; a removed item carries the pinned-tools tooltip.
 */
function StatusChip({ status }: { status: string }) {
  const w = dataStatusWords(status);
  return (
    <span className={`inline-block rounded-sm px-2 py-0.5 text-xs font-semibold ${TONE_CLASS[w.tone]}`} title={w.tone === 'removed' ? REMOVED_TOOLTIP : undefined} data-status={status}>
      {w.label}
    </span>
  );
}

/**
 * The Data tab.
 * @param props The connection, the loaded items (from useDataItems), whether it is approved (queries can be test-run), what to do when Make a tool is chosen, the poll and check delays tests shorten, and the callback that reports a change (the page reloads).
 * @returns The table with its actions, or the query editor while one is open.
 * @remarks
 * Steps:
 * 1. Load the items; a failed load is worded with a retry.
 * 2. Add and Write a query appear only when the server says the caller can edit; a legacy connection shows a read-only note with the link to its definition screen.
 * 3. Edit opens the editor on a query row; Remove asks first, then deletes from the Draft; Make a tool is offered on approved rows.
 * 4. After any change the list reloads and the page is told (so the header's Submit for approval reflects the new Draft).
 */
export function DataTab({
  connection,
  load,
  approved,
  onMakeTool,
  onChanged,
  pollMs,
  checkDelayMs,
}: {
  connection: ConnectionSummary;
  load: { state: HubLoad<DataItemList | null>; reload(): void };
  approved: boolean;
  onMakeTool(key: string): void;
  onChanged(message: string): void;
  pollMs?: number;
  checkDelayMs?: number;
}) {
  const { connectionDataClient } = useClients();
  const [, setParams] = useSearchParams();
  const { state, reload } = load;
  const [editor, setEditor] = useState<{ item: DataItem | null } | null>(null);
  const [adding, setAdding] = useState(false);
  const [removing, setRemoving] = useState<DataItem | null>(null);
  const [busy, setBusy] = useState(false);
  const [failure, setFailure] = useState<string | null>(null);

  if (state.status !== 'ready' || state.data === null) return <HubLoadNotice loading={state.status === 'loading'} error={state.status === 'error' ? state.error : null} noun="the data items" onRetry={reload} />;
  const { items, canEdit, owned } = state.data;
  const editable = canEdit && owned;

  /** Opens the standalone definition screen (the legacy path). */
  function openDefinition() {
    setParams((prev) => {
      const next = new URLSearchParams(prev);
      next.delete('connection');
      next.set('section', 'definitions');
      next.set('definition', connection.definitionId);
      return next;
    });
  }

  /** Removes the item from the Draft after the confirmation. */
  async function remove(item: DataItem) {
    setBusy(true);
    setFailure(null);
    try {
      await connectionDataClient.removeItem(connection.connectionId, item.key);
      setRemoving(null);
      reload();
      onChanged(`${item.displayName} is removed from the draft. It stays usable until the connection is approved.`);
    } catch (e) {
      setRemoving(null);
      setFailure(describeDataFailure(e, 'remove this item'));
    } finally {
      setBusy(false);
    }
  }

  if (editor) {
    return (
      <QueryEditor
        connectionId={connection.connectionId}
        item={editor.item}
        canTest={approved}
        pollMs={pollMs}
        checkDelayMs={checkDelayMs}
        onClose={() => setEditor(null)}
        onSaved={(message) => {
          setEditor(null);
          reload();
          onChanged(message);
        }}
      />
    );
  }

  return (
    <section aria-label="Data" className="flex flex-col gap-3" data-testid="data-tab">
      <p className="text-sm text-ink-soft">What agents and workflow steps can read from this connection: tables, views and queries.</p>
      {editable && (
        <div className="flex flex-wrap gap-2">
          <Button onClick={() => setAdding(true)}>+ Add tables or views</Button>
          <Button onClick={() => setEditor({ item: null })}>+ Write a query</Button>
        </div>
      )}
      {!owned && (
        <ReadOnlyNote>
          This connection uses a shared definition, so its data is changed on the definition screen.
          {canEdit && (
            <span className="ml-2">
              <Button size="sm" onClick={openDefinition}>
                Open the definition screen
              </Button>
            </span>
          )}
        </ReadOnlyNote>
      )}
      {owned && !canEdit && <ReadOnlyNote>{connection.isArchived ? 'This connection is archived, so its data cannot be changed.' : 'You can see the data this connection offers, but changing it needs permission to manage connectors.'}</ReadOnlyNote>}
      {failure && (
        <Alert tone="danger" title="Not done">
          <span data-testid="data-failure">{failure}</span>
        </Alert>
      )}
      {items.length === 0 ? (
        <p className="text-sm text-ink-soft">Nothing is listed yet.</p>
      ) : (
        <div className="overflow-x-auto rounded-md border border-line bg-surface">
          <table className="data-table">
            <caption className="sr-only">Data items</caption>
            <thead>
              <tr>
                <th scope="col">Name agents and steps see</th>
                <th scope="col">Kind</th>
                <th scope="col">Reads from</th>
                <th scope="col">Inputs</th>
                <th scope="col">Status</th>
                <th scope="col">
                  <span className="sr-only">Actions</span>
                </th>
              </tr>
            </thead>
            <tbody>
              {items.map((i) => {
                const reads = i.kind === 'query' ? (i.readsFrom ?? []).join(', ') : (i.schemaObject ?? '');
                return (
                  <tr key={i.key} data-testid={`data-row-${i.key}`}>
                    <td>
                      <span className="font-medium text-ink">{i.displayName}</span>
                      <span className="block font-mono text-xs text-ink-muted">{i.key}</span>
                    </td>
                    <td>{dataKindLabel(i.kind)}</td>
                    <td className="font-mono text-xs">{reads === '' ? <span className="font-sans text-ink-muted">-</span> : reads}</td>
                    <td className="font-mono text-xs">
                      {i.inputs.length === 0 ? <span className="font-sans text-ink-muted">-</span> : i.inputs.map((p) => `@${p.name} (${parameterTypeWords(p.type)})`).join(', ')}
                    </td>
                    <td>
                      <StatusChip status={i.status} />
                    </td>
                    <td>
                      <div className="flex flex-wrap gap-1">
                        {editable && i.kind === 'query' && i.status !== 'removedWhenApproved' && i.sql !== null && (
                          <Button size="sm" variant="ghost" aria-label={`Edit ${i.displayName}`} onClick={() => setEditor({ item: i })}>
                            Edit
                          </Button>
                        )}
                        {editable && i.status !== 'removedWhenApproved' && (
                          <Button size="sm" variant="danger-text" aria-label={`Remove ${i.displayName}`} onClick={() => setRemoving(i)}>
                            Remove
                          </Button>
                        )}
                        {editable && approved && i.status === 'approved' && (
                          <Button size="sm" variant="ghost" aria-label={`Make a tool from ${i.displayName}`} onClick={() => onMakeTool(i.key)}>
                            Make a tool
                          </Button>
                        )}
                      </div>
                    </td>
                  </tr>
                );
              })}
            </tbody>
          </table>
        </div>
      )}
      <p className="text-xs text-ink-muted" data-testid="data-footer">
        {DATA_FOOTER}
      </p>

      {adding && (
        <AddTablesDialog
          connectionId={connection.connectionId}
          existing={items}
          pollMs={pollMs}
          onClose={() => setAdding(false)}
          onAdded={(message) => {
            setAdding(false);
            reload();
            onChanged(message);
          }}
        />
      )}
      {removing && (
        <ConfirmDialog title="Remove from this connection" confirmLabel="Remove" tone="danger" busy={busy} onCancel={() => setRemoving(null)} onConfirm={() => void remove(removing)}>
          {`Remove ${removing.displayName}? It leaves the draft now and stops being offered once the connection is approved. Tools pinned to an earlier version keep running it; archive the tool or change the links to stop it.`}
        </ConfirmDialog>
      )}
    </section>
  );
}
