/**
 * File: ConnectorsTab.tsx
 * Added 2026-11-13 (build-library-console); rebuilt 2026-11-14 (build-connector-operations-catalog). The Agent Hub's
 * Connectors tab: one row per connector the platform has registered, with how many of its operations are Available
 * (have a runtime) and how many are Planned (described only), and its engine, its source and its platform features. A connector opens in
 * its detail view (`ConnectorDetail`). Read only: the catalog is owned by migrations. Loading, empty, error and 403
 * each have their own state, shown the same way as every other Agent Hub tab.
 */
import { Link } from 'react-router-dom';
import { useClients } from '@/shared/api/ClientProvider';
import { Button, EmptyState, ReadOnlyNote } from '@/shared/ui';
import { IconModels } from '@/shared/ui/icons';
import { HubLoadNotice } from './HubParts';
import { useHubLoad } from './useHubLoad';

/**
 * The Connectors tab.
 * @param props `onOpen` is called with the connector type when a row's name is selected.
 * @returns The connector table or its loading, empty, error or forbidden state.
 * @remarks Steps: load the summaries; show the notice for loading or failure; an empty list is an empty state; otherwise one row per connector with its operation counts (plain words, never colour alone) and platform features.
 */
export function ConnectorsTab({ onOpen }: { onOpen(connectorType: string): void }) {
  const { connectorOperationsClient } = useClients();
  const { state, reload } = useHubLoad(() => connectorOperationsClient.listConnectorSummaries(), [connectorOperationsClient]);
  return (
    <section aria-label="Connectors" className="flex flex-col gap-3">
      <ReadOnlyNote>Connectors are registered by the platform. An operation is Available only when the platform can run it; Planned operations are described only. You pick a connector and an operation when you define a tool. Developers add to the catalog as described in the <Link className="text-accent underline" to="/help/extending-node-types-and-connectors">developer guide</Link>.</ReadOnlyNote>
      <HubLoadNotice loading={state.status === 'loading'} error={state.status === 'error' ? state.error : null} noun="connectors" onRetry={reload} />
      {state.status === 'ready' && state.data.length === 0 && (
        <EmptyState icon={<IconModels size={28} />} title="No connectors registered" description="The platform has not registered any connector yet." />
      )}
      {state.status === 'ready' && state.data.length > 0 && (
        <div className="overflow-x-auto rounded-md border border-line bg-surface">
          <table className="data-table">
            <caption className="sr-only">Registered connectors</caption>
            <thead>
              <tr>
                <th scope="col">Connector</th>
                <th scope="col">Type</th>
                <th scope="col">Version</th>
                <th scope="col">Engine</th>
                <th scope="col">Source</th>
                <th scope="col">Operations</th>
                <th scope="col">Platform features</th>
              </tr>
            </thead>
            <tbody>
              {state.data.map((c) => (
                <tr key={c.connectorType}>
                  <td>
                    <Button variant="ghost" size="sm" onClick={() => onOpen(c.connectorType)} aria-label={`Open ${c.displayName}`}>
                      {c.displayName}
                    </Button>
                  </td>
                  <td className="font-mono">{c.connectorType}</td>
                  <td className="tabular-nums">{c.version}</td>
                  <td className="font-mono">{c.engineType}</td>
                  <td>{c.source}</td>
                  <td>
                    <span className="tabular-nums">{`${c.availableOperations} available`}</span>
                    <span className="text-ink-muted">{' · '}</span>
                    <span className="tabular-nums">{`${c.plannedOperations} planned`}</span>
                    {c.availableOperations === 0 && c.totalOperations > 0 && <span className="block text-xs text-ink-muted">None can run yet</span>}
                  </td>
                  <td>{c.platformFeatures.length > 0 ? c.platformFeatures.join(', ') : <span className="text-ink-muted">None declared</span>}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
    </section>
  );
}
