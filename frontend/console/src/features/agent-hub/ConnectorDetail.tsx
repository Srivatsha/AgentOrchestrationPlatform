/**
 * File: ConnectorDetail.tsx
 * Added 2026-11-14 (build-connector-operations-catalog). One connector in the Agent Hub: its operations as a table
 * (name with the key under it, category, an Available or Planned badge, a High risk badge when High, a
 * one-line description and a Schema button). A Planned operation says plainly that it is described only and cannot run
 * yet. Category chips with counts (and a High risk chip) sit on top, combined with a search box and a status filter;
 * the three filters live in the URL (`cat`, `status`, `q`). The Schema button opens a drawer with the credential scope
 * hint and the input and output schemas in the shared code viewer. A "Platform features" section shows the coarse
 * capability tags. A credential scope reference (`secureTextRef`) is shown as a reference to a scope the platform
 * resolves at run time; this view has no field that could hold a secret. Loading, empty, error and 403 states match
 * the other tabs.
 * Updated 2026-11-15 (owner feedback: hard to read): the grouped card list became this table with chips and a drawer.
 * Updated 2026-11-15 (owner): no Side effect column; the drawer shows a "Changes data" note for Write operations only.
 */
import { useMemo, useState } from 'react';
import { Pager, usePaging } from '@/shared/ui/Pager';
import { useClients } from '@/shared/api/ClientProvider';
import type { ConnectorOperation, OperationStatus } from '@/shared/api/IConnectorOperationsClient';
import { pickableOperations } from '@/shared/api/pickableOperation';
import { Button, CodeBlock, EmptyState, ReadOnlyNote } from '@/shared/ui';
import { IconModels } from '@/shared/ui/icons';
import { ChipFilterBar, ALL_CHIPS, type ChipOption } from './catalog/ChipFilterBar';
import { DetailsButton, DetailsDrawer } from './catalog/DetailsDrawer';
import { TruncatedText } from './catalog/TruncatedText';
import { useCatalogFilters } from './catalog/useCatalogFilters';
import { HubLoadNotice } from './HubParts';
import { ChangesDataBadge, OperationRiskBadge, OperationStatusBadge } from './OperationBadges';
import { SECURE_TEXT_REF, countSecureTextRefs, prettySchema } from './operationSchema';
import { useHubLoad } from './useHubLoad';

/** The status filter's choices. */
type StatusFilter = 'all' | OperationStatus;

/** The chip id of the High risk filter (it is a risk filter, not a category, but shares the one chip row). */
export const HIGH_RISK_CHIP = 'high-risk';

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
 * Builds the category chips of a list of operations.
 * @param ops Every operation of the connector.
 * @returns One chip per category in the catalog's order with its count, then a High risk chip when any operation is High.
 */
export function operationChips(ops: readonly ConnectorOperation[]): ChipOption[] {
  const counts = new Map<string, number>();
  for (const o of ops) counts.set(o.category, (counts.get(o.category) ?? 0) + 1);
  const chips: ChipOption[] = [...counts.entries()].map(([category, count]) => ({ id: category, label: category, count }));
  const high = ops.filter((o) => o.risk === 'High').length;
  if (high > 0) chips.push({ id: HIGH_RISK_CHIP, label: 'High risk', count: high });
  return chips;
}

/**
 * The detail view of one connector.
 * @param props The connector type (from the URL) and the back callback.
 * @returns Header, a compact note and platform features, then the chips, filters and the operations table, or a loading, empty, error or forbidden state.
 * @remarks
 * Steps:
 * 1. Load the connector's operations, and the summaries for its name, version and platform features (a failed summary read only drops the header detail).
 * 2. Read the category, status and search filters from the URL; the visible rows must match all three.
 * 3. An unknown connector (404) says so; a 403 explains permission; any other failure offers Retry.
 * 4. The Schema button of a row opens the drawer for that operation; closing it returns focus to the button.
 */
export function ConnectorDetail({ connectorType, onBack }: { connectorType: string; onBack(): void }) {
  const { connectorOperationsClient } = useClients();
  const ops = useHubLoad(() => connectorOperationsClient.listOperations(connectorType), [connectorOperationsClient, connectorType]);
  const summaries = useHubLoad(() => connectorOperationsClient.listConnectorSummaries(), [connectorOperationsClient]);
  const { values, set, clear } = useCatalogFilters(['cat', 'status', 'q'], true);
  const [openKey, setOpenKey] = useState<string | null>(null);
  const summary = summaries.state.status === 'ready' ? summaries.state.data.find((c) => c.connectorType === connectorType) : undefined;

  const query = values.q;
  const status: StatusFilter = values.status === 'Available' || values.status === 'Planned' ? values.status : 'all';
  const allRaw = ops.state.status === 'ready' ? ops.state.data : null;
  const all = useMemo(() => (allRaw ? pickableOperations(allRaw) : []), [allRaw]);
  const chips = useMemo(() => operationChips(all), [all]);
  const chip = chips.some((c) => c.id === values.cat) ? values.cat : ALL_CHIPS;

  const visible = useMemo(
    () =>
      all.filter(
        (o) =>
          (chip === ALL_CHIPS || (chip === HIGH_RISK_CHIP ? o.risk === 'High' : o.category === chip)) && (status === 'all' || o.status === status) && operationMatches(o, query),
      ),
    [all, chip, status, query],
  );
  const paging = usePaging(visible.length, { resetKey: `${connectorType}|${chip}|${status}|${query}` });
  const opened = openKey ? all.find((o) => o.operationKey === openKey) : undefined;
  const notFound = ops.state.status === 'error' && ops.state.error.kind === 'not-found';
  const filtered = chip !== ALL_CHIPS || status !== 'all' || query.trim() !== '';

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
        <section aria-label="Platform features" className="flex flex-wrap items-center gap-2">
          <h3 className="text-sm font-semibold text-ink">Platform features</h3>
          {summary.platformFeatures.length > 0 ? (
            <ul className="flex flex-wrap gap-2" title="Coarse capabilities the platform offers around this connector, separate from its operations.">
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
        <section aria-label="Operations" className="flex flex-col gap-3">
          <h3 className="font-display text-lg font-semibold text-ink">Operations</h3>
          {all.length === 0 ? (
            <EmptyState icon={<IconModels size={28} />} title="No operations" description="This connector has no operations in the catalog." />
          ) : (
            <>
              <ChipFilterBar label="Filter operations by category" total={all.length} options={chips} value={chip} onChange={(id) => set('cat', id === ALL_CHIPS ? '' : id)} />
              <div className="flex flex-wrap items-end gap-3">
                <div>
                  <label className="field-label" htmlFor="op-search">
                    Search operations
                  </label>
                  <input id="op-search" type="search" className="field-input" value={query} onChange={(e) => set('q', e.target.value)} placeholder="Name, key or description" />
                </div>
                <div>
                  <label className="field-label" htmlFor="op-status">
                    Status
                  </label>
                  <select id="op-status" className="field-input" value={status} onChange={(e) => set('status', e.target.value === 'all' ? '' : e.target.value)}>
                    <option value="all">All statuses</option>
                    <option value="Available">Available</option>
                    <option value="Planned">Planned</option>
                  </select>
                </div>
                <p className="text-sm text-ink-soft" aria-live="polite">{`Showing ${visible.length} of ${all.length}`}</p>
              </div>

              {visible.length === 0 ? (
                <EmptyState
                  icon={<IconModels size={28} />}
                  title="No operations match"
                  description="Nothing matches the category, search and status you chose."
                  action={
                    filtered ? (
                      <Button variant="secondary" size="sm" onClick={clear}>
                        Clear filters
                      </Button>
                    ) : undefined
                  }
                />
              ) : (
                <div className="overflow-x-auto rounded-md border border-line bg-surface">
                  <table className="data-table">
                    <caption className="sr-only">{`Operations of ${summary?.displayName ?? connectorType}`}</caption>
                    <thead>
                      <tr>
                        <th scope="col">Operation</th>
                        <th scope="col">Category</th>
                        <th scope="col">Status</th>
                        <th scope="col">Risk</th>
                        <th scope="col">Description</th>
                        <th scope="col">
                          <span className="sr-only">Schema</span>
                        </th>
                      </tr>
                    </thead>
                    <tbody>
                      {paging.slice(visible).map((op) => (
                        <tr key={op.operationKey} data-testid={`operation-${op.operationKey}`}>
                          <td>
                            <span className="block font-medium text-ink">{op.displayName}</span>
                            <span className="block font-mono text-xs text-ink-soft">{op.operationKey}</span>
                          </td>
                          <td className="text-ink-soft">{op.category}</td>
                          <td>
                            <OperationStatusBadge status={op.status} />
                          </td>
                          <td>
                            <OperationRiskBadge risk={op.risk} />
                          </td>
                          <td>
                            <TruncatedText text={op.description} maxWidthClass="max-w-xs" />
                          </td>
                          <td className="text-right">
                            <DetailsButton verb="Schema" itemName={op.displayName} onOpen={() => setOpenKey(op.operationKey)} />
                          </td>
                        </tr>
                      ))}
                    </tbody>
                  </table>
                  <Pager paging={paging} label="Operations pages" className="border-t border-line px-3" />
                </div>
              )}
            </>
          )}
        </section>
      )}

      {opened && (
        <DetailsDrawer title={`${opened.displayName} schema`} onClose={() => setOpenKey(null)}>
          <OperationSchemaView op={opened} />
        </DetailsDrawer>
      )}
    </div>
  );
}

/**
 * The content of the Schema drawer: one operation's key, badges, credential scope hint and schemas.
 * @param props The operation.
 * @returns The key and badges, the Planned note, the credential scope hint, the secureTextRef note and both schemas in the code viewer.
 * @remarks
 * Steps:
 * 1. Show the key and the status and risk badges, then a "Changes data" note for a Write operation only (nothing for a Read one); a Planned operation spells out "described only, cannot run yet".
 * 2. Show the credential scope hint when present, as a scope NAME.
 * 3. If the input schema declares `secureTextRef`, say it is a credential scope reference resolved at run time and that a literal secret must never be given as text.
 * 4. Show the input and output schemas read-only and the minimum connector version.
 */
function OperationSchemaView({ op }: { op: ConnectorOperation }) {
  const secureRefs = useMemo(() => countSecureTextRefs(op.inputSchemaJson), [op.inputSchemaJson]);
  return (
    <div className="flex flex-col gap-3" data-testid={`schema-${op.operationKey}`}>
      <div className="flex flex-wrap items-center gap-2">
        <span className="font-mono text-sm text-ink-soft">{op.operationKey}</span>
        <OperationStatusBadge status={op.status} />
        <OperationRiskBadge risk={op.risk} />
      </div>
      <p className="text-sm text-ink-soft">{op.description}</p>
      {op.sideEffect === 'Write' && (
        <div className="flex flex-col gap-1 rounded-md border border-line bg-surface-2 p-2" data-testid="changes-data-note">
          <div>
            <ChangesDataBadge sideEffect={op.sideEffect} />
          </div>
          <p className="text-xs text-ink-soft">Running this operation can change data in the target system.</p>
        </div>
      )}
      {op.status === 'Planned' && <p className="text-xs text-ink-muted">Planned: described only, cannot run yet. A tool that names this operation is refused.</p>}
      {op.credentialScopeHint && (
        <p className="text-sm text-ink-soft">
          Credential scope hint: <span className="font-mono">{op.credentialScopeHint}</span>
        </p>
      )}
      {secureRefs > 0 && (
        <ReadOnlyNote>{`This operation takes secret text as a credential scope reference (${SECURE_TEXT_REF}), never as a typed value. The platform resolves the scope when the operation runs, so no secret is stored in a workflow. A literal secret must not be given as plain text.`}</ReadOnlyNote>
      )}
      <div>
        <h3 className="mb-1 text-xs font-semibold text-ink">Input schema</h3>
        <CodeBlock code={prettySchema(op.inputSchemaJson)} language="json" label={`Input schema of ${op.displayName}`} testId={`input-schema-${op.operationKey}`} maxLines={40} />
      </div>
      <div>
        <h3 className="mb-1 text-xs font-semibold text-ink">Output schema</h3>
        <CodeBlock code={prettySchema(op.outputSchemaJson)} language="json" label={`Output schema of ${op.displayName}`} testId={`output-schema-${op.operationKey}`} maxLines={40} />
      </div>
      <p className="text-xs text-ink-muted">{`Needs connector version ${op.minConnectorVersion} or later.`}</p>
    </div>
  );
}
