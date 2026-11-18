/**
 * File: DefinitionsSection.tsx
 * Added 2026-11-18 (build-connector-framework). The "Connector definitions" section of the Agent Hub's Connectors tab:
 * the tenant's own connector definitions (data, versioned, published by a second person), listed beside the built-in
 * catalog. A scannable table with the icon, name, key, status and latest version; a search box and a status filter held
 * in the URL (`defQ`, `defStatus`); "New definition" and "Import" for holders of `connectors.manage`. Loading, empty,
 * error and 403 each have their own state like every other Agent Hub list. Display text is plain text (C16).
 */
import { useState } from 'react';
import { useSearchParams } from 'react-router-dom';
import { useClients } from '@/shared/api/ClientProvider';
import type { DefinitionSummary } from '@/shared/api/IConnectorFrameworkClient';
import { Button, EmptyState, ReadOnlyNote } from '@/shared/ui';
import { IconModels } from '@/shared/ui/icons';
import { HubLoadNotice } from '../HubParts';
import { useHubLoad } from '../useHubLoad';
import { ConnectorIcon, FrameworkStatusChip, formatWhen } from './connectorDisplay';
import { CreateDefinitionDialog } from './CreateDefinitionDialog';
import { ImportDialog } from './ImportDialog';
import { useConnectorAccess } from './useConnectorAccess';

/** The status a definition shows in the list. */
export function definitionStatus(d: DefinitionSummary): 'Archived' | 'Published' | 'Draft' {
  if (d.isArchived) return 'Archived';
  return d.latestPublishedVersionId ? 'Published' : 'Draft';
}

/**
 * The definitions list.
 * @param props `onOpen` is called with the definition id when a row's name is selected.
 * @returns The table, or its loading, empty, error or forbidden state, with the create and import dialogs.
 * @remarks
 * Steps:
 * 1. Load the definitions (archived ones are asked for only by holders of `connectors.manage`, who may see them).
 * 2. Filter by the search text and status held in the URL.
 * 3. Create and Import open dialogs; both end by opening the new draft's definition.
 */
export function DefinitionsSection({ onOpen }: { onOpen(definitionId: string): void }) {
  const { connectorDefinitionsClient } = useClients();
  const access = useConnectorAccess();
  const [params, setParams] = useSearchParams();
  const q = params.get('defQ') ?? '';
  const status = params.get('defStatus') ?? 'all';
  const [dialog, setDialog] = useState<'create' | 'import' | null>(null);
  const { state, reload } = useHubLoad(() => connectorDefinitionsClient.listDefinitions(access.canManage ? { includeArchived: true } : {}), [connectorDefinitionsClient, access.canManage]);

  /** Sets or clears one filter in the URL, keeping the rest. */
  function setFilter(name: string, value: string) {
    setParams(
      (prev) => {
        const next = new URLSearchParams(prev);
        if (value && value !== 'all') next.set(name, value);
        else next.delete(name);
        return next;
      },
      { replace: true },
    );
  }

  const all = state.status === 'ready' ? state.data : [];
  const shown = all.filter((d) => {
    if (status !== 'all' && definitionStatus(d).toLowerCase() !== status) return false;
    const needle = q.trim().toLowerCase();
    return needle === '' || d.displayName.toLowerCase().includes(needle) || d.key.toLowerCase().includes(needle);
  });

  return (
    <section aria-label="Connector definitions" className="flex flex-col gap-3">
      <ReadOnlyNote>
        Definitions describe an API as data: its operations, its authentication type and the parameters a connection needs. Only read operations exist. A definition is
        published by a second person; tools then pin a published version.
      </ReadOnlyNote>
      <div className="flex flex-wrap items-end gap-3">
        <div>
          <label className="field-label" htmlFor="def-search">
            Search definitions
          </label>
          <input id="def-search" className="field-input" value={q} onChange={(e) => setFilter('defQ', e.target.value)} />
        </div>
        <div>
          <label className="field-label" htmlFor="def-status">
            Status
          </label>
          <select id="def-status" className="field-input" value={status} onChange={(e) => setFilter('defStatus', e.target.value)}>
            <option value="all">All</option>
            <option value="draft">Draft</option>
            <option value="published">Published</option>
            {access.canManage && <option value="archived">Archived</option>}
          </select>
        </div>
        {access.canManage && (
          <div className="ml-auto flex gap-2">
            <Button onClick={() => setDialog('import')}>Import</Button>
            <Button variant="primary" onClick={() => setDialog('create')}>
              New definition
            </Button>
          </div>
        )}
      </div>
      <HubLoadNotice loading={state.status === 'loading'} error={state.status === 'error' ? state.error : null} noun="connector definitions" onRetry={reload} />
      {state.status === 'ready' && all.length === 0 && (
        <EmptyState
          icon={<IconModels size={28} />}
          title="No connector definitions yet"
          description={access.canManage ? 'Create one, or import an OpenAPI file, a Postman collection or a manifest.' : 'Ask someone who can manage connectors to add one.'}
        />
      )}
      {state.status === 'ready' && all.length > 0 && shown.length === 0 && <p className="text-sm text-ink-soft">No definition matches these filters.</p>}
      {state.status === 'ready' && shown.length > 0 && (
        <div className="overflow-x-auto rounded-md border border-line bg-surface">
          <table className="data-table">
            <caption className="sr-only">Connector definitions</caption>
            <thead>
              <tr>
                <th scope="col">Definition</th>
                <th scope="col">Key</th>
                <th scope="col">Engine</th>
                <th scope="col">Status</th>
                <th scope="col">Latest version</th>
                <th scope="col">Created</th>
              </tr>
            </thead>
            <tbody>
              {shown.map((d) => (
                <tr key={d.definitionId} data-testid={`definition-${d.key}`}>
                  <td>
                    <span className="flex items-center gap-2">
                      <ConnectorIcon iconKey={d.iconKey} />
                      <Button variant="ghost" size="sm" onClick={() => onOpen(d.definitionId)} aria-label={`Open definition ${d.displayName}`}>
                        {d.displayName}
                      </Button>
                    </span>
                  </td>
                  <td className="font-mono">{d.key}</td>
                  <td>{`${d.engine} / ${d.provider}`}</td>
                  <td>
                    <FrameworkStatusChip status={definitionStatus(d)} />
                  </td>
                  <td className="tabular-nums">
                    {d.latestPublishedVersionNumber !== null ? `v${d.latestPublishedVersionNumber}` : '—'}
                    {d.draftVersionId && d.latestVersionNumber !== null && d.latestVersionNumber !== d.latestPublishedVersionNumber && <span className="text-ink-muted">{` (v${d.latestVersionNumber} draft)`}</span>}
                  </td>
                  <td>{formatWhen(d.createdAt)}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
      {dialog === 'create' && (
        <CreateDefinitionDialog
          onClose={() => setDialog(null)}
          onCreated={(id) => {
            setDialog(null);
            reload();
            onOpen(id);
          }}
        />
      )}
      {dialog === 'import' && (
        <ImportDialog
          onClose={() => {
            setDialog(null);
            reload();
          }}
          onOpenDraft={(r) => {
            setDialog(null);
            onOpen(r.definitionId);
          }}
        />
      )}
    </section>
  );
}
