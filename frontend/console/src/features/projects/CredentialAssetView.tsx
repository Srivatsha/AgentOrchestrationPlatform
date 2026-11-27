/**
 * File: CredentialAssetView.tsx
 * Added 2026-11-26 (build-project-connections A8). The view of one Credential asset on the Assets page: its Name, Kind, the line "Username and
 * password: never shown" (the platform never takes or reads a login value, so no user name is shown here), the vault status of the login ("In the vault",
 * "Not in the vault yet", "Not checked yet", "Could not check") with "Check the vault now", when it was last changed and by whom, and "Signs in to these
 * connections" (every connection and project link that uses this login, with its approval state). A box explains that one account can serve several
 * systems and only reaches the connections listed here.
 * The usage route takes the asset id, which the asset list carries (`assetId`); the server answers it for members of a project login and, for a
 * shared login, holders of assets.manage, connectors.manage or connectors.publish and tenant Admins (a project the caller cannot reach shows as
 * "Another project"). On 403 (revision cycle 2, SE-A07) the view shows only the plain note "You do not have access to where this login is used."
 * with no usage list and no vault status (the vault check follows the same visibility rules).
 * Revision 3 (owner 2026-11-26): logins live only in the vault. "Replace password" is gone (the route answers 410): a change is made in the vault.
 * There is no username or password input in this file.
 */
import { useEffect, useState } from 'react';
import { useClients } from '@/shared/api/ClientProvider';
import { ApiError } from '@/shared/api/errors';
import type { AssetSummary } from '@/shared/api/IAssetClient';
import type { LoginUsage } from '@/shared/api/ICredentialLoginsClient';
import { Button, StatusChip } from '@/shared/ui';
import { Dialog } from '@/shared/ui/Dialog';
import { VaultStatus } from '@/features/agent-hub/connectors/logins/VaultStatus';
import { connectionTypeWords, linkStatusWords } from '@/features/agent-hub/connectors/links/linkWords';

/**
 * Words a Credential asset's kind.
 * @param kind UsernamePassword, Microsoft365App, ApiCredential or null.
 * @returns The label ("Username and password", "Microsoft 365 app", "API credential" or "Not stated").
 */
export function credentialKindWords(kind: string | null | undefined): string {
  switch (kind) {
    case 'UsernamePassword':
      return 'Username and password';
    case 'Microsoft365App':
      return 'Microsoft 365 app';
    case 'ApiCredential':
      return 'API credential';
    default:
      return 'Not stated';
  }
}

/**
 * The Credential asset dialog.
 * @param props The asset row and the close callback.
 * @returns The details, the vault status and the usage list.
 * @remarks
 * Steps:
 * 1. Read the usage with the asset's own id. A missing id or a failed read is shown as a plain note, not an error page.
 * 2. Show Name, Kind, the vault line, Last changed and the connections it signs in to.
 * 3. Once the usage was read (so the caller is allowed to see this login), show the vault status of the login with Check the vault now; it asks the vault only on that action.
 */
export function CredentialAssetView({ asset, onClose }: { asset: AssetSummary; onClose(): void }) {
  const { credentialLoginsClient } = useClients();
  const assetId = asset.assetId ?? null;
  const [usage, setUsage] = useState<LoginUsage | null>(null);
  const [note, setNote] = useState<string | null>(null);
  const [loading, setLoading] = useState(true);
  const [denied, setDenied] = useState(false);

  useEffect(() => {
    let cancelled = false;
    setLoading(true);
    if (!assetId) {
      setNote('Where this login is used could not be found.');
      setLoading(false);
      return () => {};
    }
    (async () => {
      try {
        const u = await credentialLoginsClient.getUsage(assetId);
        if (cancelled) return;
        setUsage(u);
        setDenied(false);
        setNote(null);
      } catch (e) {
        if (cancelled) return;
        if (e instanceof ApiError && e.status === 403) {
          setUsage(null);
          setDenied(true);
          setNote('You do not have access to where this login is used.');
        } else {
          setNote('Where this login is used could not be read. It may have been removed. Close this window and try again.');
        }
      } finally {
        if (!cancelled) setLoading(false);
      }
    })();
    return () => {
      cancelled = true;
    };
  }, [credentialLoginsClient, assetId]);

  const changed = usage?.lastChangedAt ? `${new Date(usage.lastChangedAt).toLocaleDateString()}${usage.lastChangedByName ? ` by ${usage.lastChangedByName}` : ''}` : null;
  return (
    <Dialog title="Credential asset" onClose={onClose} widthClass="max-w-2xl">
      <div className="flex flex-col gap-4" data-testid="credential-asset-view">
        <dl className="flex flex-col gap-2 text-sm">
          <div className="grid grid-cols-1 gap-x-4 sm:grid-cols-[11rem_1fr]">
            <dt className="text-ink-soft">Name</dt>
            <dd className="font-medium text-ink">{asset.name}</dd>
          </div>
          <div className="grid grid-cols-1 gap-x-4 sm:grid-cols-[11rem_1fr]">
            <dt className="text-ink-soft">Kind</dt>
            <dd className="text-ink">{credentialKindWords(asset.credentialKind)}</dd>
          </div>
          <div className="grid grid-cols-1 gap-x-4 sm:grid-cols-[11rem_1fr]">
            <dt className="text-ink-soft">Username and password</dt>
            <dd className="text-ink" data-testid="vault-line">
              Never shown. Kept in the vault by your vault team.
            </dd>
          </div>
          {assetId && usage && !denied && (
            <div className="grid grid-cols-1 gap-x-4 sm:grid-cols-[11rem_1fr]">
              <dt className="text-ink-soft">Vault status</dt>
              <dd>
                <VaultStatus assetId={assetId} />
              </dd>
            </div>
          )}
          <div className="grid grid-cols-1 gap-x-4 sm:grid-cols-[11rem_1fr]">
            <dt className="text-ink-soft">Last changed</dt>
            <dd className="text-ink">{changed ?? (loading ? 'Loading…' : 'Not known')}</dd>
          </div>
        </dl>

        <div className="flex flex-col gap-2">
          <h3 className="font-display text-base font-semibold text-ink">Signs in to these connections</h3>
          {loading && <p className="text-sm text-ink-soft">Loading…</p>}
          {note && <p className="text-sm text-ink-soft" data-testid="usage-note">{note}</p>}
          {usage && usage.connections.length === 0 && <p className="text-sm text-ink-soft">No connection uses this login yet.</p>}
          {usage && usage.connections.length > 0 && (
            <div className="overflow-x-auto rounded-md border border-line bg-surface">
              <table className="data-table">
                <caption className="sr-only">Connections this login signs in to</caption>
                <thead>
                  <tr>
                    <th scope="col">Connection</th>
                    <th scope="col">Type</th>
                    <th scope="col">Status</th>
                  </tr>
                </thead>
                <tbody>
                  {usage.connections.map((c, i) => {
                    const status = linkStatusWords(c.status);
                    return (
                      <tr key={`${c.connectionId}-${c.projectName ?? ''}-${i}`}>
                        <td className="font-medium text-ink">
                          {c.connectionName}
                          {c.projectName && <span className="block text-xs font-normal text-ink-muted">{`for ${c.projectName}`}</span>}
                        </td>
                        <td className="text-ink-soft">{connectionTypeWords(c.typeKey)}</td>
                        <td>
                          <StatusChip label={status.label} tone={status.tone} />
                        </td>
                      </tr>
                    );
                  })}
                </tbody>
              </table>
            </div>
          )}
        </div>

        <div className="rounded-md bg-section-head p-3 text-sm text-ink-soft" data-testid="one-account-box">
          <p className="text-xs font-semibold uppercase tracking-wide text-ink-muted">One account, several systems</p>
          <p className="mt-1">One service account can sign in to the server, the database and the mailbox.</p>
          <p className="mt-1">It only reaches the connections listed here, each one approved by a second person. It can never be pointed at another host.</p>
          <p className="mt-1">To change the login, change it in your vault; the platform reads it from there at run time.</p>
        </div>

        <div className="flex justify-end">
          <Button onClick={onClose}>Close</Button>
        </div>
      </div>
    </Dialog>
  );
}
