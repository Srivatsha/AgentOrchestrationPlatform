/**
 * File: TemplateConnectionPicker.tsx
 * Added 2026-11-25 (build-starter-agents phase 2). The two extra fields of the Use template dialog for a template that builds its
 * tools from connections (Data Fetcher, Web Navigator): the connections the agent should use, and for Web Navigator an optional
 * Credential asset for sign-in. It is a field group inside the existing dialog, not a screen. Connections are listed from the same
 * connections client the Connections page uses, narrowed to the template's engine and to ones that are not archived and have an
 * active revision; the server still refuses anything unapproved. A Credential asset is only ever a NAME (never a value); the list
 * reuses the Secure text picker's rule (Credential assets in the chosen project, plus shared ones).
 */
import { useId } from 'react';
import { useClients } from '@/shared/api/ClientProvider';
import type { ConnectionSummary } from '@/shared/api/IConnectorFrameworkClient';
import type { AgentTemplateConnectionTools } from '@/shared/api/IAgentTemplateClient';
import { Alert } from '@/shared/ui';
import { HubLoadNotice } from '../HubParts';
import { useHubLoad } from '../useHubLoad';
import { credentialAssetsFor } from '../connectors/SecureTextPicker';

/**
 * Tells whether a connection belongs to a template's engine.
 * @param engine The engine the template needs (`Relational` or `Browser`).
 * @param typeKey The connection list's type key (`sql-server`, `browser`, ...), or null when the server did not map one.
 * @returns True when the connection can be used by the template.
 */
export function connectionMatchesEngine(engine: string, typeKey: string | null | undefined): boolean {
  if (!typeKey) return false;
  if (engine === 'Relational') return typeKey === 'sql-server' || typeKey === 'relational';
  return typeKey === engine.toLowerCase();
}

/**
 * Keeps the connections a template may be given.
 * @param all Every connection the caller can see.
 * @param engine The template's engine.
 * @returns Connections of that engine that are not archived and have an active revision, sorted by name.
 */
export function usableConnections(all: readonly ConnectionSummary[], engine: string): ConnectionSummary[] {
  return all.filter((c) => !c.isArchived && c.activeRevisionId && connectionMatchesEngine(engine, c.typeKey)).sort((a, b) => a.name.localeCompare(b.name));
}

/**
 * Checks the connection choice against the template's bounds.
 * @param needs The template's connection needs.
 * @param connectionIds The chosen connection ids.
 * @returns The problems, empty when the choice can be sent. The server re-checks everything.
 */
export function validateConnectionChoice(needs: AgentTemplateConnectionTools, connectionIds: readonly string[]): string[] {
  if (connectionIds.length < needs.minConnections) return [`Choose at least ${needs.minConnections} ${needs.engine} connection${needs.minConnections === 1 ? '' : 's'}.`];
  if (connectionIds.length > needs.maxConnections) return [`Choose at most ${needs.maxConnections} ${needs.engine} connection${needs.maxConnections === 1 ? '' : 's'}.`];
  return [];
}

/**
 * The connection fields.
 * @param props The template's needs, the chosen ids and asset, the dialog's chosen project (for the asset list), and the change callbacks.
 * @returns A fieldset with the connection choice (a select when one is allowed, checkboxes when several are) and, when allowed, the Credential asset select.
 * @remarks
 * Steps:
 * 1. Read the connections once and keep the usable ones of the template's engine; say so when there are none.
 * 2. Max 1: a select. More: a checkbox list; at the maximum the unchecked boxes are disabled.
 * 3. When secure text is optional, read the assets once and offer the shared and same-project Credential assets, with a note that the value is typed only on the connection's own site.
 */
export function TemplateConnectionPicker({
  needs,
  connectionIds,
  credentialAsset,
  projectId,
  onConnections,
  onAsset,
}: {
  needs: AgentTemplateConnectionTools;
  connectionIds: readonly string[];
  credentialAsset: string;
  projectId: string | null;
  onConnections(ids: string[]): void;
  onAsset(name: string): void;
}) {
  const id = useId();
  const { connectionsClient, assetClient } = useClients();
  const connections = useHubLoad(() => connectionsClient.listConnections(), [connectionsClient]);
  const assets = useHubLoad(() => (needs.secureTextOptional ? assetClient.listAssets(null) : Promise.resolve([])), [assetClient, needs.secureTextOptional]);
  const list = connections.state.status === 'ready' ? usableConnections(connections.state.data, needs.engine) : [];
  const assetList = assets.state.status === 'ready' ? credentialAssetsFor(assets.state.data, projectId) : [];
  const single = needs.maxConnections === 1;
  const atMax = connectionIds.length >= needs.maxConnections;
  const range = needs.minConnections === needs.maxConnections ? `exactly ${needs.minConnections}` : `${needs.minConnections} to ${needs.maxConnections}`;
  return (
    <fieldset className="flex flex-col gap-3 rounded-md border border-line bg-surface-2 p-3" data-testid="template-connections">
      <legend className="field-label">{`Connections (${needs.engine})`}</legend>
      <HubLoadNotice loading={connections.state.status === 'loading'} error={connections.state.status === 'error' ? connections.state.error : null} noun="the connections" onRetry={connections.reload} />
      {connections.state.status === 'ready' && list.length === 0 && <Alert tone="warning">{`There is no approved ${needs.engine} connection yet. Create and approve one under Configure, Connections, then come back.`}</Alert>}
      {single ? (
        <div>
          <label className="field-label" htmlFor={`${id}-conn`}>
            Connection
          </label>
          <select id={`${id}-conn`} className="field-input" value={connectionIds[0] ?? ''} onChange={(e) => onConnections(e.target.value ? [e.target.value] : [])}>
            <option value="">Choose a connection…</option>
            {list.map((c) => (
              <option key={c.connectionId} value={c.connectionId}>
                {c.name}
              </option>
            ))}
          </select>
        </div>
      ) : (
        <ul className="flex flex-col gap-1" aria-label="Connections">
          {list.map((c) => {
            const checked = connectionIds.includes(c.connectionId);
            return (
              <li key={c.connectionId}>
                <label className="flex items-center gap-2 text-sm">
                  <input
                    type="checkbox"
                    checked={checked}
                    disabled={!checked && atMax}
                    onChange={(e) => onConnections(e.target.checked ? [...connectionIds, c.connectionId] : connectionIds.filter((x) => x !== c.connectionId))}
                  />
                  {c.name}
                </label>
              </li>
            );
          })}
        </ul>
      )}
      <p className="text-xs text-ink-muted">{`Choose ${range}. The tools are created as drafts from what each connection offers; nothing is published.`}</p>
      {needs.secureTextOptional && (
        <div>
          <label className="field-label" htmlFor={`${id}-asset`}>
            Credential asset (optional)
          </label>
          <HubLoadNotice loading={assets.state.status === 'loading'} error={assets.state.status === 'error' ? assets.state.error : null} noun="the Credential assets" onRetry={assets.reload} />
          <select id={`${id}-asset`} className="field-input" value={credentialAsset} onChange={(e) => onAsset(e.target.value)}>
            <option value="">None (no sign-in tools)</option>
            {assetList.map((a) => (
              <option key={`${a.projectId ?? 'shared'}/${a.name}`} value={a.name}>
                {a.projectId === null ? `${a.name} (shared)` : a.name}
              </option>
            ))}
          </select>
          <p className="mt-1 text-xs text-ink-muted">With an asset the agent also gets two secure sign-in tools. The username and password are typed only on the connection&apos;s own site; the model never sees them.</p>
        </div>
      )}
    </fieldset>
  );
}
