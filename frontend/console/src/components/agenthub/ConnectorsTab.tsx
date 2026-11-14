/**
 * File: ConnectorsTab.tsx
 * Added 2026-11-13 (build-library-console). The Agent Hub's Connectors tab: a read-only table of the connectors
 * the platform has registered (type, display name, version, capabilities). The server exposes nothing else
 * (no operations, no scope hints), so nothing else is shown and there are no actions. Loading, empty, error and
 * 403 each have their own state.
 */
import { useClients } from '../../clients/ClientProvider';
import { EmptyState, ReadOnlyNote } from '../ui';
import { IconModels } from '../icons';
import { HubLoadNotice } from './HubParts';
import { useHubLoad } from './useHubLoad';

/**
 * The Connectors tab.
 * @returns The connector table or its loading, empty, error or forbidden state.
 * @remarks Steps: load the catalog; show the notice for loading or failure; an empty list is an empty state; otherwise one row per connector with its capabilities (or a dash).
 */
export function ConnectorsTab() {
  const { connectorCatalogClient } = useClients();
  const { state, reload } = useHubLoad(() => connectorCatalogClient.listConnectors(), [connectorCatalogClient]);
  return (
    <section aria-label="Connectors" className="flex flex-col gap-3">
      <ReadOnlyNote>Connectors are registered by the platform. You pick one when you define a tool.</ReadOnlyNote>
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
                <th scope="col">Connector type</th>
                <th scope="col">Name</th>
                <th scope="col">Version</th>
                <th scope="col">Capabilities</th>
              </tr>
            </thead>
            <tbody>
              {state.data.map((c) => (
                <tr key={c.connectorType}>
                  <td className="font-mono">{c.connectorType}</td>
                  <td>{c.displayName}</td>
                  <td className="tabular-nums">{c.version}</td>
                  <td>{c.capabilities.length > 0 ? c.capabilities.join(', ') : <span className="text-ink-muted">None declared</span>}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
    </section>
  );
}
