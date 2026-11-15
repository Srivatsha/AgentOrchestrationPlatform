/**
 * File: ConnectorDetail.tsx
 * Added 2026-11-14 (build-connector-operations-catalog). One connector in the Agent Hub: its operations grouped by
 * category, each with an Available or Planned badge (a Planned operation says plainly that it is described only and
 * cannot run yet), a High-risk badge, a Read or Write indicator, the credential scope hint where there is one, and its
 * input and output schemas in the shared code viewer. A search box and a status filter narrow the list. A "Platform
 * features" section shows the coarse capability tags. A credential scope reference (`secureTextRef`) is shown as a
 * reference to a scope the platform resolves at run time; this view has no field that could hold a secret. Loading,
 * empty, error and 403 states match the other tabs.
 */
import { useMemo, useState } from 'react';
import { useClients } from '../../clients/ClientProvider';
import type { ConnectorOperation, OperationStatus } from '../../api/IConnectorOperationsClient';
import { Button, CodeBlock, EmptyState, ReadOnlyNote } from '../ui';
import { IconModels } from '../icons';
import { HubLoadNotice } from './HubParts';
import { OperationRiskBadge, OperationSideEffectBadge, OperationStatusBadge } from './OperationBadges';
import { SECURE_TEXT_REF, countSecureTextRefs, prettySchema } from './operationSchema';
import { useHubLoad } from './useHubLoad';

/** The status filter's choices. */
type StatusFilter = 'all' | OperationStatus;

/**
 * Tells whether an operation matches the search text.
 * @param op The operation.
 * @param query The search text (case-insensitive, every word must appear).
 * @returns True when each word appears in the key, name, category or description.
 */
export function operationMatches(op: ConnectorOperation, query: string): boolean {
  const words = query.toLowerCase().split(/\s+/).filter(Boolean);
  if (words.length === 0) return true;
  const haystack = [op.operationKey, op.displayName, op.category, op.description].join(' ').toLowerCase();
  return words.every((w) => haystack.includes(w));
}

/**
 * The detail view of one connector.
 * @param props The connector type (from the URL) and the back callback.
 * @returns Header, platform features, filters and the operations grouped by category, or a loading, empty, error or forbidden state.
 * @remarks
 * Steps:
 * 1. Load the connector's operations, and the summaries for its name, version and platform features (a failed summary read only drops the header detail).
 * 2. Filter by status and search text, then group by category in the catalog's order.
 * 3. An unknown connector (404) says so; a 403 explains permission; any other failure offers Retry.
 */
export function ConnectorDetail({ connectorType, onBack }: { connectorType: string; onBack(): void }) {
  const { connectorOperationsClient } = useClients();
  const ops = useHubLoad(() => connectorOperationsClient.listOperations(connectorType), [connectorOperationsClient, connectorType]);
  const summaries = useHubLoad(() => connectorOperationsClient.listConnectorSummaries(), [connectorOperationsClient]);
  const [query, setQuery] = useState('');
  const [status, setStatus] = useState<StatusFilter>('all');
  const summary = summaries.state.status === 'ready' ? summaries.state.data.find((c) => c.connectorType === connectorType) : undefined;

  const groups = useMemo(() => {
    if (ops.state.status !== 'ready') return [];
    const visible = ops.state.data.filter((o) => (status === 'all' || o.status === status) && operationMatches(o, query));
    const byCategory = new Map<string, ConnectorOperation[]>();
    for (const o of visible) byCategory.set(o.category, [...(byCategory.get(o.category) ?? []), o]);
    return [...byCategory.entries()];
  }, [ops.state, status, query]);

  const notFound = ops.state.status === 'error' && ops.state.error.kind === 'not-found';

  return (
    <div className="flex flex-col gap-4">
      <div>
        <Button variant="ghost" size="sm" onClick={onBack}>
          Back to connectors
        </Button>
      </div>
      <header>
        <h2 className="font-display text-xl font-semibold text-ink">{summary?.displayName ?? connectorType}</h2>
        <p className="text-sm text-ink-soft">
          <span className="font-mono">{connectorType}</span>
          {summary && (
            <>
              {` · version ${summary.version} · engine `}
              <span className="font-mono">{summary.engineType}</span>
              {` · source ${summary.source} · `}
              <span className="tabular-nums">{`${summary.availableOperations} available, ${summary.plannedOperations} planned`}</span>
            </>
          )}
        </p>
      </header>

      {notFound ? (
        <EmptyState icon={<IconModels size={28} />} title="Connector not found" description="That connector is not registered." />
      ) : (
        <HubLoadNotice loading={ops.state.status === 'loading'} error={ops.state.status === 'error' ? ops.state.error : null} noun="this connector's operations" onRetry={ops.reload} />
      )}

      {summary && summary.totalOperations > 0 && summary.availableOperations === 0 && (
        <ReadOnlyNote>No operation of this connector can run yet. They are described so you can see what is planned; the platform refuses a tool that names one.</ReadOnlyNote>
      )}

      {summary && (
        <section aria-label="Platform features" className="flex flex-col gap-1">
          <h3 className="font-display text-lg font-semibold text-ink">Platform features</h3>
          <p className="text-sm text-ink-soft">Coarse capabilities the platform offers around this connector, separate from its operations.</p>
          {summary.platformFeatures.length > 0 ? (
            <ul className="flex flex-wrap gap-2">
              {summary.platformFeatures.map((f) => (
                <li key={f} className="rounded-sm border border-line bg-surface-2 px-2 py-0.5 text-xs text-ink">
                  {f}
                </li>
              ))}
            </ul>
          ) : (
            <p className="text-sm text-ink-muted">None declared.</p>
          )}
        </section>
      )}

      {ops.state.status === 'ready' && (
        <section aria-label="Operations" className="flex flex-col gap-4">
          <h3 className="font-display text-lg font-semibold text-ink">Operations</h3>
          <div className="flex flex-wrap items-end gap-3">
            <div>
              <label className="field-label" htmlFor="op-search">
                Search operations
              </label>
              <input id="op-search" type="search" className="field-input" value={query} onChange={(e) => setQuery(e.target.value)} placeholder="Name, key or description" />
            </div>
            <div>
              <label className="field-label" htmlFor="op-status">
                Status
              </label>
              <select id="op-status" className="field-input" value={status} onChange={(e) => setStatus(e.target.value as StatusFilter)}>
                <option value="all">All statuses</option>
                <option value="Available">Available</option>
                <option value="Planned">Planned</option>
              </select>
            </div>
          </div>

          {ops.state.data.length === 0 ? (
            <EmptyState icon={<IconModels size={28} />} title="No operations" description="This connector has no operations in the catalog." />
          ) : groups.length === 0 ? (
            <EmptyState icon={<IconModels size={28} />} title="No operations match" description="Nothing matches the search and status you chose. Clear them to see every operation." />
          ) : (
            groups.map(([category, list]) => (
              <section key={category} aria-label={category} className="flex flex-col gap-2">
                <h4 className="text-sm font-semibold text-ink">{`${category} (${list.length})`}</h4>
                <ul className="flex flex-col gap-2">
                  {list.map((op) => (
                    <OperationItem key={op.operationKey} op={op} />
                  ))}
                </ul>
              </section>
            ))
          )}
        </section>
      )}
    </div>
  );
}

/**
 * One operation row, expandable to its schemas.
 * @param props The operation.
 * @returns A list item with badges, description, credential hint and (when expanded) the schemas in the code viewer.
 * @remarks
 * Steps:
 * 1. Show name, key and the status, risk and side-effect badges; a Planned operation spells out "described only, cannot run yet".
 * 2. Show the credential scope hint when present, as a scope NAME.
 * 3. When expanded, show the input and output schemas read-only; if the input schema declares `secureTextRef`, say it is a credential scope reference resolved at run time and that a literal secret must never be given as text.
 */
function OperationItem({ op }: { op: ConnectorOperation }) {
  const [open, setOpen] = useState(false);
  const secureRefs = useMemo(() => countSecureTextRefs(op.inputSchemaJson), [op.inputSchemaJson]);
  const panelId = `op-${op.connectorType}-${op.operationKey}`;
  return (
    <li className={`rounded-md border bg-surface p-3 ${op.status === 'Planned' ? 'border-dashed border-line' : 'border-line'}`} data-testid={`operation-${op.operationKey}`}>
      <div className="flex flex-wrap items-center gap-2">
        <span className="font-medium text-ink">{op.displayName}</span>
        <span className="font-mono text-xs text-ink-soft">{op.operationKey}</span>
        <OperationStatusBadge status={op.status} />
        <OperationRiskBadge risk={op.risk} />
        <OperationSideEffectBadge sideEffect={op.sideEffect} />
      </div>
      <p className="mt-1 text-sm text-ink-soft">{op.description}</p>
      {op.status === 'Planned' && <p className="mt-1 text-xs text-ink-muted">Planned: described only, cannot run yet. A tool that names this operation is refused.</p>}
      {op.credentialScopeHint && (
        <p className="mt-1 text-xs text-ink-soft">
          Credential scope hint: <span className="font-mono">{op.credentialScopeHint}</span>
        </p>
      )}
      <div className="mt-2">
        <Button size="sm" variant="secondary" aria-expanded={open} aria-controls={panelId} onClick={() => setOpen((v) => !v)}>
          {open ? 'Hide schemas' : 'Show schemas'}
          <span className="sr-only">{` for ${op.displayName}`}</span>
        </Button>
      </div>
      {open && (
        <div id={panelId} className="mt-3 flex flex-col gap-3">
          {secureRefs > 0 && (
            <ReadOnlyNote>{`This operation takes secret text as a credential scope reference (${SECURE_TEXT_REF}), never as a typed value. The platform resolves the scope when the operation runs, so no secret is stored in a workflow. A literal secret must not be given as plain text.`}</ReadOnlyNote>
          )}
          <div>
            <h5 className="mb-1 text-xs font-semibold text-ink">Input schema</h5>
            <CodeBlock code={prettySchema(op.inputSchemaJson)} language="json" label={`Input schema of ${op.displayName}`} testId={`input-schema-${op.operationKey}`} maxLines={40} />
          </div>
          <div>
            <h5 className="mb-1 text-xs font-semibold text-ink">Output schema</h5>
            <CodeBlock code={prettySchema(op.outputSchemaJson)} language="json" label={`Output schema of ${op.displayName}`} testId={`output-schema-${op.operationKey}`} maxLines={40} />
          </div>
          <p className="text-xs text-ink-muted">{`Needs connector version ${op.minConnectorVersion} or later.`}</p>
        </div>
      )}
    </li>
  );
}
