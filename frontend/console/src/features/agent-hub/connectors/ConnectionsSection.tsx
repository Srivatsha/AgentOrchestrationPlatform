/**
 * File: ConnectionsSection.tsx
 * Added 2026-11-18 (build-connector-framework). The "Connections" section of the Agent Hub's Connectors tab: the tenant's
 * connections (instances of a definition with a base URL, parameters, a credential scope NAME and a record cap), shared
 * by every project and used only through tools. A table with the definition, whether a revision is Active (tools can use
 * it) or only a draft exists, and a definition filter held in the URL (`connDef`). "New connection" for holders of
 * `connectors.manage`. Loading, empty, error and 403 each have their own state. Display text is plain text (C16).
 * Updated 2026-11-19 (build-connection-wizard): columns Name, Type (icon and name), Target, Status, Tools; "Add connection" opens
 * the wizard; the older create-from-a-definition dialog stays as a quiet secondary action. The summary has no type or target,
 * so the first 50 rows' details and the definitions are read once to fill those columns (a failed read shows a dash).
 */
import { useState } from 'react';
import { useSearchParams } from 'react-router-dom';
import { useClients } from '@/shared/api/ClientProvider';
import { Button, EmptyState, ReadOnlyNote } from '@/shared/ui';
import { IconModels } from '@/shared/ui/icons';
import { HubLoadNotice } from '../HubParts';
import { useHubLoad } from '../useHubLoad';
import { FrameworkStatusChip } from './connectorDisplay';
import { ConnectionTypeLabel, deriveType, type DerivedType } from './connectionType';
import { CreateConnectionDialog } from './CreateConnectionDialog';
import { useConnectorAccess } from './useConnectorAccess';

/**
 * The connections list.
 * @param props `onOpen` is called with the connection id when a row's name is selected.
 * @returns The table, or its loading, empty, error or forbidden state, with the create dialog.
 * @remarks Steps: load the connections (archived ones only for `connectors.manage`); filter by the definition held in the URL; a row shows Active when tools can use it, else "Not active yet".
 */
export function ConnectionsSection({ onOpen, onAdd, onOpenTools }: { onOpen(connectionId: string): void; onAdd?(): void; onOpenTools?(connectionId: string): void }) {
  const { connectionsClient, connectorDefinitionsClient } = useClients();
  const access = useConnectorAccess();
  const [params, setParams] = useSearchParams();
  const definitionFilter = params.get('connDef') ?? '';
  const [creating, setCreating] = useState(false);
  const { state, reload } = useHubLoad(() => connectionsClient.listConnections(access.canManage ? { includeArchived: true } : {}), [connectionsClient, access.canManage]);

  const all = state.status === 'ready' ? state.data : [];
  const extras = useHubLoad(async () => {
    const defs = await connectorDefinitionsClient.listDefinitions({ includeArchived: true }).catch(() => []);
    const types = new Map<string, DerivedType>(defs.map((d) => [d.definitionId, deriveType(d.engine, d.provider)]));
    const targets = new Map<string, string>();
    const details = await Promise.allSettled(all.slice(0, 50).map((c) => connectionsClient.getConnection(c.connectionId)));
    details.forEach((r, i) => {
      if (r.status !== 'fulfilled') return;
      const rev = r.value.revisions.find((x) => x.status === 'Active') ?? r.value.revisions.find((x) => x.status === 'Draft') ?? r.value.revisions[0];
      if (rev) targets.set(all[i].connectionId, rev.baseUrl);
    });
    return { types, targets };
  }, [connectorDefinitionsClient, connectionsClient, state.status === 'ready' ? state.data : null]);
  const typeOf = (definitionId: string, key: string): DerivedType => (extras.state.status === 'ready' ? extras.state.data.types.get(definitionId) : undefined) ?? deriveType(key === 'http' ? 'HttpApi' : null, null);
  const definitionKeys = [...new Set(all.map((c) => c.definitionKey))].sort();
  const shown = definitionFilter === '' ? all : all.filter((c) => c.definitionKey === definitionFilter);

  /** Sets or clears the definition filter in the URL. */
  function setDefinition(value: string) {
    setParams(
      (prev) => {
        const next = new URLSearchParams(prev);
        if (value) next.set('connDef', value);
        else next.delete('connDef');
        return next;
      },
      { replace: true },
    );
  }

  return (
    <section aria-label="Connections" className="flex flex-col gap-3">
      <ReadOnlyNote>
        A connection binds a published definition to a real service: a base URL, parameters and the NAME of a credential scope. It is available to every project and is
        used only through tools. Its security settings change only through a revision that a second person activates.
      </ReadOnlyNote>
      <div className="flex flex-wrap items-end gap-3">
        <div>
          <label className="field-label" htmlFor="conn-def-filter">
            Definition
          </label>
          <select id="conn-def-filter" className="field-input" value={definitionFilter} onChange={(e) => setDefinition(e.target.value)}>
            <option value="">All definitions</option>
            {definitionKeys.map((k) => (
              <option key={k} value={k}>
                {k}
              </option>
            ))}
          </select>
        </div>
        {access.canManage && (
          <div className="ml-auto flex items-center gap-2">
            <Button variant="ghost" onClick={() => setCreating(true)}>
              New connection from a definition
            </Button>
            {onAdd && (
              <Button variant="primary" onClick={onAdd}>
                + Add connection
              </Button>
            )}
          </div>
        )}
      </div>
      <HubLoadNotice loading={state.status === 'loading'} error={state.status === 'error' ? state.error : null} noun="connections" onRetry={reload} />
      {state.status === 'ready' && all.length === 0 && (
        <EmptyState icon={<IconModels size={28} />} title="No connections yet" description={access.canManage ? 'Use Add connection to connect to a database, an API or a file store.' : 'Ask someone who can manage connectors to add one.'} />
      )}
      {state.status === 'ready' && all.length > 0 && shown.length === 0 && <p className="text-sm text-ink-soft">No connection uses that definition.</p>}
      {state.status === 'ready' && shown.length > 0 && (
        <div className="overflow-x-auto rounded-md border border-line bg-surface">
          <table className="data-table">
            <caption className="sr-only">Connections</caption>
            <thead>
              <tr>
                <th scope="col">Name</th>
                <th scope="col">Type</th>
                <th scope="col">Target</th>
                <th scope="col">Status</th>
                <th scope="col">Tools</th>
              </tr>
            </thead>
            <tbody>
              {shown.map((c) => (
                <tr key={c.connectionId} data-testid={`connection-${c.connectionId}`}>
                  <td>
                    <Button variant="ghost" size="sm" onClick={() => onOpen(c.connectionId)} aria-label={`Open connection ${c.name}`}>
                      {c.name}
                    </Button>
                    {c.description && <span className="block text-xs text-ink-muted">{c.description}</span>}
                  </td>
                  <td data-testid={`type-${c.connectionId}`}>
                    <ConnectionTypeLabel type={typeOf(c.definitionId, c.definitionKey)} />
                  </td>
                  <td className="break-all font-mono text-xs">{extras.state.status === 'ready' ? (extras.state.data.targets.get(c.connectionId) ?? '—') : '—'}</td>
                  <td>
                    <FrameworkStatusChip status={c.isArchived ? 'Archived' : c.activeRevisionId ? 'Active' : 'Draft'} />
                    {!c.isArchived && !c.activeRevisionId && <span className="block text-xs text-ink-muted">Not active yet: tools cannot use it</span>}
                  </td>
                  <td>
                    {onOpenTools ? (
                      <Button variant="ghost" size="sm" aria-label={`Tools of ${c.name}`} onClick={() => onOpenTools(c.connectionId)}>
                        View
                      </Button>
                    ) : (
                      '—'
                    )}
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
      {creating && (
        <CreateConnectionDialog
          onClose={() => setCreating(false)}
          onCreated={(id) => {
            setCreating(false);
            reload();
            onOpen(id);
          }}
        />
      )}
    </section>
  );
}
