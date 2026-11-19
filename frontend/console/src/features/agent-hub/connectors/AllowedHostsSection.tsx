/**
 * File: AllowedHostsSection.tsx
 * Added 2026-11-19 (build-connection-wizard). The Admin screen for the allowed hosts of each credential scope: the
 * hosts (and ports) a scope's secret may be sent to. Only an Admin (`credentials.hosts.manage`) sees it; anyone else
 * gets a short note if they reach it by link, and the hub does not list it for them. Each scope shows its entries as
 * Pending (added, not yet approved) or Active, a wildcard warning, and the design's "no allowed hosts set" warning
 * (5.1.4) when the scope has no list. Adding creates a PENDING entry; approving needs a DIFFERENT Admin than the one who
 * added it (the server answers 403 MAKER_CHECKER and the page says so in plain words); removing takes effect at once, so
 * it asks for confirmation first (owner decision, 23). Host texts are plain text.
 */
import { useState } from 'react';
import { useClients } from '@/shared/api/ClientProvider';
import type { AllowedHostEntry, CredentialScope } from '@/shared/api/IConnectionWizardClient';
import { PERMISSIONS, useHasPermission } from '@/features/auth/permissions';
import { Alert, Button, EmptyState, ReadOnlyNote } from '@/shared/ui';
import { ConfirmDialog } from '@/shared/ui/ConfirmDialog';
import { HubLoadNotice } from '../HubParts';
import { useHubLoad } from '../useHubLoad';
import { TONE_CLASSES } from '@/shared/ui/StatusBadgeRegistry';
import { FailureAlert, describeFrameworkFailure, formatWhen, type FrameworkFailure } from './connectorDisplay';
import { noAllowedHostsWarning } from './wizard/wizardModel';

/** The plain sentence when the same Admin tries to approve their own entry. */
export const HOST_MAKER_CHECKER_MESSAGE = 'A different Admin must approve this host: you added it yourself.';

/** The wildcard warning (design 5.1.2). */
const WILDCARD_WARNING = 'Wildcard: every host one level under this name may receive the credential. Add it only if you trust all of them.';

/** An action waiting for confirmation. */
interface PendingRemoval {
  scope: CredentialScope;
  entry: AllowedHostEntry;
}

/**
 * The add form of one scope.
 * @param props The scope, the busy flag and the add callback.
 * @returns A host box, an optional port box and an Add button.
 */
function AddHostForm({ scope, busy, onAdd }: { scope: CredentialScope; busy: boolean; onAdd(host: string, port?: number): void }) {
  const [host, setHost] = useState('');
  const [port, setPort] = useState('');
  const id = `${scope.targetType}-${scope.scopeName}`;
  return (
    <form
      className="flex flex-wrap items-end gap-2"
      onSubmit={(e) => {
        e.preventDefault();
        onAdd(host.trim(), port.trim() === '' ? undefined : Number(port));
        setHost('');
        setPort('');
      }}
    >
      <div>
        <label className="field-label" htmlFor={`host-${id}`}>
          {`Host for ${scope.scopeName}`}
        </label>
        <input id={`host-${id}`} className="field-input" value={host} placeholder="api.example.com or *.example.com" onChange={(e) => setHost(e.target.value)} />
      </div>
      <div>
        <label className="field-label" htmlFor={`port-${id}`}>
          Port
        </label>
        <input id={`port-${id}`} className="field-input w-24" type="number" min={1} max={65535} value={port} placeholder="443" onChange={(e) => setPort(e.target.value)} />
      </div>
      <Button type="submit" disabled={busy || host.trim() === ''}>
        Add host
      </Button>
    </form>
  );
}

/**
 * The allowed hosts screen.
 * @returns A note for a non-Admin; else loading, error or the list of scopes with their entries and actions.
 * @remarks
 * Steps:
 * 1. Without `credentials.hosts.manage` show only a note (the hub hides the entry point for them).
 * 2. Load the scopes; unbound scopes that active connections use sort first.
 * 3. Add posts a Pending entry. Approve sends the entry's row version as If-Match. Remove asks for confirmation, then sends the row version.
 * 4. Every failure is worded, the maker-checker one in plain words; after a change the list reloads.
 */
export function AllowedHostsSection() {
  const { credentialScopesClient } = useClients();
  const canManage = useHasPermission(PERMISSIONS.credentialsHostsManage);
  const { state, reload } = useHubLoad(() => (canManage ? credentialScopesClient.list() : Promise.resolve([])), [credentialScopesClient, canManage]);
  const [removal, setRemoval] = useState<PendingRemoval | null>(null);
  const [busy, setBusy] = useState(false);
  const [failure, setFailure] = useState<FrameworkFailure | null>(null);
  const [notice, setNotice] = useState<string | null>(null);

  if (!canManage) return <ReadOnlyNote>Allowed hosts are managed by an Admin.</ReadOnlyNote>;

  /** Runs one change and reports it. */
  async function run(action: () => Promise<unknown>, done: string, what: string) {
    setBusy(true);
    setFailure(null);
    setNotice(null);
    try {
      await action();
      setNotice(done);
      reload();
    } catch (e) {
      setFailure(describeFrameworkFailure(e, what, HOST_MAKER_CHECKER_MESSAGE));
    } finally {
      setBusy(false);
      setRemoval(null);
    }
  }

  const scopes = state.status === 'ready' ? [...state.data].sort((a, b) => Number(a.isBound) - Number(b.isBound) || b.activeConnectionCount - a.activeConnectionCount || a.scopeName.localeCompare(b.scopeName)) : [];

  return (
    <section aria-label="Allowed hosts" className="flex flex-col gap-3">
      <ReadOnlyNote>
        A credential is sent only to the hosts listed for its scope. A new host is Pending until a different Admin approves it. Removing a host stops the credential going there at once.
      </ReadOnlyNote>
      <HubLoadNotice loading={state.status === 'loading'} error={state.status === 'error' ? state.error : null} noun="the credential scopes" onRetry={reload} />
      {notice && <Alert tone="success">{notice}</Alert>}
      {failure && <FailureAlert failure={failure} onReload={reload} />}
      {state.status === 'ready' && scopes.length === 0 && <EmptyState title="No credential scopes" description="The platform has no credential scopes for your tenant yet." />}
      {scopes.map((s) => (
        <article key={`${s.targetType}/${s.scopeName}`} aria-label={`Scope ${s.scopeName}`} className="flex flex-col gap-2 rounded-md border border-line bg-surface p-3" data-testid={`scope-${s.scopeName}`}>
          <header className="flex flex-wrap items-center gap-2">
            <h3 className="font-mono text-sm font-semibold text-ink">{s.scopeName}</h3>
            <span className="text-xs text-ink-muted">{`${s.targetType}, ${s.activeConnectionCount} active ${s.activeConnectionCount === 1 ? 'connection' : 'connections'}`}</span>
          </header>
          {!s.isBound && (
            <Alert tone="warning" title="No allowed hosts set">
              {s.warning ?? noAllowedHostsWarning(s.scopeName)}
            </Alert>
          )}
          {s.allowedHosts.length > 0 && (
            <table className="data-table">
              <caption className="sr-only">{`Allowed hosts of ${s.scopeName}`}</caption>
              <thead>
                <tr>
                  <th scope="col">Host</th>
                  <th scope="col">Status</th>
                  <th scope="col">Added</th>
                  <th scope="col">
                    <span className="sr-only">Actions</span>
                  </th>
                </tr>
              </thead>
              <tbody>
                {s.allowedHosts.map((e) => (
                  <tr key={e.entryId} data-testid={`host-${e.entryId}`}>
                    <td>
                      <span className="font-mono text-xs">{`${e.host}:${e.port}`}</span>
                      {e.isWildcard && <span className="block text-xs text-warning">{WILDCARD_WARNING}</span>}
                    </td>
                    <td>
                      <span className={`inline-flex items-center rounded-sm px-2 py-0.5 text-xs font-medium ${TONE_CLASSES[e.status === 'Active' ? 'success' : 'warning']}`}>{e.status}</span>
                    </td>
                    <td className="text-xs">{formatWhen(e.addedAt)}</td>
                    <td className="whitespace-nowrap text-right">
                      {e.status === 'Pending' && (
                        <Button size="sm" disabled={busy} aria-label={`Approve ${e.host}`} onClick={() => void run(() => credentialScopesClient.approveHost(e.entryId, e.rowVersion), `${e.host} is approved.`, 'approve this host')}>
                          Approve
                        </Button>
                      )}
                      <Button variant="danger-text" size="sm" disabled={busy} aria-label={`Remove ${e.host}`} onClick={() => setRemoval({ scope: s, entry: e })}>
                        Remove
                      </Button>
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          )}
          <AddHostForm scope={s} busy={busy} onAdd={(host, port) => void run(() => credentialScopesClient.addHost(s.targetType, s.scopeName, host, port), `${host} was added and is waiting for another Admin to approve it.`, 'add this host')} />
        </article>
      ))}
      {removal && (
        <ConfirmDialog
          title="Remove allowed host"
          confirmLabel="Remove host"
          tone="danger"
          busy={busy}
          onCancel={() => setRemoval(null)}
          onConfirm={() => void run(() => credentialScopesClient.removeHost(removal.entry.entryId, removal.entry.rowVersion), `${removal.entry.host} was removed.`, 'remove this host')}
        >
          {`The credential ${removal.scope.scopeName} will no longer be sent to ${removal.entry.host}:${removal.entry.port}. Connections that need that host stop working with it at once. The scope keeps its list: removing the last host does not turn the restriction off.`}
        </ConfirmDialog>
      )}
    </section>
  );
}
