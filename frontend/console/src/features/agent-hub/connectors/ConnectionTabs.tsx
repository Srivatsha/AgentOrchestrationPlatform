/**
 * File: ConnectionTabs.tsx
 * Added 2026-11-19 (build-connection-wizard). The three read-mostly tabs of a connection's detail page:
 *  - Readable items: what the connection can read, taken from its generated definition's newest version;
 *  - Tools: draft tools for those items. A draft tool needs an APPROVED connection (the server answers 409
 *    CONNECTION_NOT_APPROVED before), so before approval the tab says tools come after approval, and after it offers
 *    "Generate draft tools" with a tick box per item;
 *  - Advanced: the generated definition for developers (its JSON, its versions, a comparison and an export). Legacy
 *    connections (a definition shared by several connections) keep their own definition screen, reachable from here.
 * Updated 2026-11-20 (polish part 2b): the Readable items tab of a Draft relational connection offers "Discover tables and views" (opens the wizard at Discover).
 * Updated 2026-11-25 (starter agents 2): a user without `connectors.manage` (an approver who only holds connectors.publish) is not offered Generate draft tools or the definition screen link.
 * Everything shown is plain text. Part B: a SQL Server connection's items are tables and views, so the table lists schema.object and what
 * the item does instead of a method and path. Revision 2: the Tools tab works for SQL Server too:
 * it lists the tables and views of the definition and sends their operation keys, and each tick shows schema.object instead of a method and path.
 * Updated 2026-11-27 (build-project-connections-b): a query row shows "Query" in the Tools tab, and `focusKey` (Make a tool on the Data tab) ticks only that item. A relational connection's Readable items tab is replaced by the Data tab (data/DataTab.tsx).
 */
import { useEffect, useState } from 'react';
import { useSearchParams } from 'react-router-dom';
import { useClients } from '@/shared/api/ClientProvider';
import { PERMISSIONS, useHasPermission } from '@/features/auth/permissions';
import type { ConnectionSummary } from '@/shared/api/IConnectorFrameworkClient';
import type { DraftToolResult } from '@/shared/api/IConnectionWizardClient';
import { Alert, Button, ReadOnlyNote } from '@/shared/ui';
import { HubLoadNotice } from '../HubParts';
import { useHubLoad } from '../useHubLoad';
import { VersionCompare } from '../VersionCompare';
import { FailureAlert, FrameworkStatusChip, describeFrameworkFailure, formatWhen, type FrameworkFailure } from './connectorDisplay';
import { ManifestDiff, ManifestViewer } from './DefinitionDetail';
import { saveJsonText } from './saveFile';
import { useConnectorAccess } from './useConnectorAccess';
import { manifestOperationRows } from './wizard/wizardModel';

/** Plain words for a data engine's operation kind. */
const KIND_WORDS: Record<string, string> = { readTable: 'Read rows', describeSchema: 'Describe columns', approvedQuery: 'Approved query' };

/**
 * Loads the operations of a connection's definition (its newest version, Draft or Published).
 * @param definitionId The definition.
 * @returns A load state of the version summary and its operation rows.
 */
export function useDefinitionItems(definitionId: string) {
  const { connectorDefinitionsClient } = useClients();
  return useHubLoad(async () => {
    const detail = await connectorDefinitionsClient.getDefinition(definitionId);
    const newest = detail.versions[0];
    const version = newest ? await connectorDefinitionsClient.getVersion(newest.definitionVersionId) : null;
    return { detail, version, rows: version ? manifestOperationRows(version.manifestJson) : [] };
  }, [connectorDefinitionsClient, definitionId]);
}

/**
 * The Readable items tab.
 * @param props The connection.
 * @returns A table of the operations, with the version they come from.
 */
export function ReadableItemsTab({ connection, onDiscover }: { connection: ConnectionSummary; onDiscover?(): void }) {
  const items = useDefinitionItems(connection.definitionId);
  if (items.state.status !== 'ready') return <HubLoadNotice loading={items.state.status === 'loading'} error={items.state.status === 'error' ? items.state.error : null} noun="the readable items" onRetry={items.reload} />;
  const { version, rows } = items.state.data;
  const relational = rows.some((r) => r.object !== '' || r.kind !== '');
  return (
    <section aria-label="Readable items" className="flex flex-col gap-3">
      <p className="text-sm text-ink-soft">
        {version ? `What this connection can read, from version ${version.versionNumber} of its definition (${version.status}).` : 'This connection has no definition version yet.'}
      </p>
      {onDiscover && (
        <div>
          <Button size="sm" onClick={onDiscover}>
            Discover tables and views
          </Button>
        </div>
      )}
      {rows.length === 0 ? (
        <p className="text-sm text-ink-soft">Nothing is listed yet.</p>
      ) : (
        <div className="overflow-x-auto rounded-md border border-line bg-surface">
          <table className="data-table">
            <caption className="sr-only">Readable items</caption>
            <thead>
              <tr>
                <th scope="col">Name</th>
                <th scope="col">{relational ? 'Reads' : 'Method'}</th>
                <th scope="col">{relational ? 'Table or view' : 'Path'}</th>
                <th scope="col">Key</th>
              </tr>
            </thead>
            <tbody>
              {rows.map((r) => (
                <tr key={r.key}>
                  <td>{r.displayName}</td>
                  <td className="font-mono text-xs">{relational ? KIND_WORDS[r.kind] ?? (r.kind || 'Read') : r.method}</td>
                  <td className="font-mono text-xs">{relational ? r.object : r.path}</td>
                  <td className="font-mono text-xs">{r.key}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
    </section>
  );
}

/**
 * The Tools tab.
 * @param props The connection.
 * @returns Before approval, the note that tools come after approval; after it, the choice of items and the Generate draft tools button; always a link to Agent Hub > Tools.
 * @remarks
 * Steps:
 * 1. A connection with no Active revision is not approved: say so, offer nothing.
 * 2. Otherwise list the items with tick boxes (all ticked) and, for `tools.manage`, Generate draft tools sends the ticked keys.
 * 3. A `focusKey` (Make a tool on the Data tab) ticks only that item once the items are loaded.
 * 4. The result lists the draft tools made; a failure is worded (409 not approved, 404, 403).
 */
export function ConnectionToolsTab({ connection, focusKey }: { connection: ConnectionSummary; focusKey?: string | null }) {
  const { connectionWizardClient } = useClients();
  const canManage = useConnectorAccess().canManage;
  const canTools = useHasPermission(PERMISSIONS.toolsManage) && canManage;
  const [, setParams] = useSearchParams();
  const items = useDefinitionItems(connection.definitionId);
  const [unticked, setUnticked] = useState<ReadonlySet<string>>(new Set());
  const [busy, setBusy] = useState(false);
  const [failure, setFailure] = useState<FrameworkFailure | null>(null);
  const [made, setMade] = useState<DraftToolResult[] | null>(null);
  const approved = connection.activeRevisionId !== null && !connection.isArchived;
  const itemRows = items.state.status === 'ready' ? items.state.data.rows : null;
  useEffect(() => {
    if (focusKey && itemRows) setUnticked(new Set(itemRows.map((r) => r.key).filter((k) => k !== focusKey)));
  }, [focusKey, itemRows]);

  /** Opens Agent Hub's Tools tab. */
  function openTools() {
    setParams((prev) => {
      const next = new URLSearchParams(prev);
      for (const k of ['connection', 'connector', 'definition', 'section', 'ctab']) next.delete(k);
      next.set('tab', 'tools');
      return next;
    });
  }

  /** Generates the draft tools for the ticked items. */
  async function generate(keys: string[]) {
    setBusy(true);
    setFailure(null);
    try {
      setMade(await connectionWizardClient.generateDraftTools(connection.connectionId, { operationKeys: keys }));
    } catch (e) {
      setFailure(describeFrameworkFailure(e, 'generate draft tools'));
    } finally {
      setBusy(false);
    }
  }

  const rows = items.state.status === 'ready' ? items.state.data.rows : [];
  const keys = rows.map((r) => r.key).filter((k) => !unticked.has(k));
  return (
    <section aria-label="Tools" className="flex flex-col gap-3">
      {!approved ? (
        <Alert tone="info" title="Tools come after approval">
          A tool can only use an approved connection. Once a second person approves this connection you can generate draft tools for what it reads from here.
        </Alert>
      ) : (
        <>
          <p className="text-sm text-ink-soft">Choose what to make tools for. Each becomes a draft tool you can review and publish in Agent Hub.</p>
          <HubLoadNotice loading={items.state.status === 'loading'} error={items.state.status === 'error' ? items.state.error : null} noun="the readable items" onRetry={items.reload} />
          <ul className="flex flex-col gap-1">
            {rows.map((r) => (
              <li key={r.key}>
                <label className="flex items-center gap-2 text-sm text-ink">
                  <input
                    type="checkbox"
                    checked={!unticked.has(r.key)}
                    onChange={(e) => {
                      const next = new Set(unticked);
                      if (e.target.checked) next.delete(r.key);
                      else next.add(r.key);
                      setUnticked(next);
                    }}
                  />
                  <span className="font-mono text-xs">{r.object !== '' ? r.object : r.kind === 'approvedQuery' ? 'Query' : `${r.method} ${r.path}`}</span>
                  <span>{r.displayName}</span>
                </label>
              </li>
            ))}
          </ul>
          {canTools ? (
            <div>
              <Button variant="primary" disabled={busy || keys.length === 0} onClick={() => void generate(keys)}>
                Generate draft tools
              </Button>
            </div>
          ) : (
            <ReadOnlyNote>{canManage ? 'Generating tools needs permission to manage tools.' : 'You can view and approve connections, not change them, so generating tools is not offered.'}</ReadOnlyNote>
          )}
        </>
      )}
      {failure && <FailureAlert failure={failure} />}
      {made && (
        <Alert tone="success" title={`${made.length} draft ${made.length === 1 ? 'tool' : 'tools'} created`}>
          <ul className="list-disc pl-5">
            {made.map((t) => (
              <li key={t.toolVersionId}>{t.name}</li>
            ))}
          </ul>
        </Alert>
      )}
      <div>
        <Button variant="ghost" size="sm" onClick={openTools}>
          Open Agent Hub tools
        </Button>
      </div>
    </section>
  );
}

/**
 * The Advanced tab.
 * @param props The connection.
 * @returns The generated definition's identity, its versions, the newest version's JSON, a comparison and an export; for a legacy connection also a link to the definition screen.
 * @remarks Steps: load the definition with its versions; show the version table; show the chosen version's manifest read-only; compare two versions with the shared line diff; Export saves the chosen version as a JSON file.
 */
export function ConnectionAdvancedTab({ connection }: { connection: ConnectionSummary }) {
  const { connectorDefinitionsClient } = useClients();
  const [, setParams] = useSearchParams();
  const { state, reload } = useHubLoad(() => connectorDefinitionsClient.getDefinition(connection.definitionId), [connectorDefinitionsClient, connection.definitionId]);
  const [chosen, setChosen] = useState<string | null>(null);
  const [failure, setFailure] = useState<FrameworkFailure | null>(null);
  if (state.status !== 'ready') return <HubLoadNotice loading={state.status === 'loading'} error={state.status === 'error' ? state.error : null} noun="the definition" onRetry={reload} />;
  const { definition, versions } = state.data;
  const shown = chosen ?? versions[0]?.definitionVersionId ?? null;
  const owned = connection.definitionOwned === true;
  const canManage = useConnectorAccess().canManage;

  /** Opens the standalone definition screen (legacy and developer path). */
  function openDefinition() {
    setParams((prev) => {
      const next = new URLSearchParams(prev);
      next.delete('connection');
      next.set('section', 'definitions');
      next.set('definition', connection.definitionId);
      return next;
    });
  }

  /** Exports the shown version. */
  async function exportShown() {
    if (!shown) return;
    try {
      saveJsonText(`${definition.key}-v${versions.find((v) => v.definitionVersionId === shown)?.versionNumber ?? 0}.json`, await connectorDefinitionsClient.exportVersion(shown));
    } catch (e) {
      setFailure(describeFrameworkFailure(e, 'export this version'));
    }
  }

  return (
    <section aria-label="Advanced" className="flex flex-col gap-4" data-testid="advanced-tab">
      <ReadOnlyNote>
        {owned
          ? 'For developers. This definition was generated for this connection and is approved together with it. It cannot be published on its own.'
          : 'For developers. This connection uses a shared definition that other connections may also use. Changes to it are made, versioned and published on the definition screen.'}
      </ReadOnlyNote>
      <dl className="flex flex-wrap gap-x-6 gap-y-1 text-sm">
        <div className="flex gap-1">
          <dt className="text-ink-soft">Definition</dt>
          <dd className="font-mono">{definition.key}</dd>
        </div>
        <div className="flex gap-1">
          <dt className="text-ink-soft">Engine</dt>
          <dd className="font-mono">{`${definition.engine} / ${definition.provider}`}</dd>
        </div>
      </dl>
      {failure && <FailureAlert failure={failure} />}
      <div className="overflow-x-auto rounded-md border border-line bg-surface">
        <table className="data-table">
          <caption className="sr-only">Versions of the definition</caption>
          <thead>
            <tr>
              <th scope="col">Version</th>
              <th scope="col">Status</th>
              <th scope="col">Authored</th>
              <th scope="col">Published</th>
              <th scope="col">
                <span className="sr-only">Show</span>
              </th>
            </tr>
          </thead>
          <tbody>
            {versions.map((v) => (
              <tr key={v.definitionVersionId} data-testid={`def-version-${v.versionNumber}`}>
                <td className="tabular-nums">{`v${v.versionNumber}`}</td>
                <td>
                  <FrameworkStatusChip status={v.status} />
                </td>
                <td>{formatWhen(v.authoredAt)}</td>
                <td>{formatWhen(v.publishedAt)}</td>
                <td>
                  <Button size="sm" variant="ghost" aria-pressed={shown === v.definitionVersionId} aria-label={`Show version ${v.versionNumber}`} onClick={() => setChosen(v.definitionVersionId)}>
                    Show
                  </Button>
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>
      {shown && (
        <div className="flex flex-col gap-2">
          <h3 className="font-display text-base font-semibold text-ink">Definition JSON</h3>
          <ManifestViewer versionId={shown} />
          <div>
            <Button size="sm" onClick={() => void exportShown()}>
              Export this version
            </Button>
          </div>
        </div>
      )}
      <div className="flex flex-col gap-2">
        <h3 className="font-display text-base font-semibold text-ink">Compare versions</h3>
        <VersionCompare versions={versions.map((v) => ({ id: v.definitionVersionId, versionNumber: v.versionNumber, status: v.status }))}>
          {(fromId, toId) => <ManifestDiff fromId={fromId} toId={toId} />}
        </VersionCompare>
      </div>
      {!owned && canManage && (
        <div>
          <Button onClick={openDefinition}>Open the definition screen</Button>
        </div>
      )}
    </section>
  );
}
