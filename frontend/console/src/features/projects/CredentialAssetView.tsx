/**
 * File: CredentialAssetView.tsx
 * Added 2026-11-26 (build-project-connections A8). The view of one Credential asset on the Assets page: its Name, Kind, the line "Username and
 * password: in the vault, never shown" (the platform never reads a vault value back, so no user name is shown here), when it was last changed
 * and by whom, "Replace password", and "Signs in to these connections" (every connection and project link that uses this login, with its
 * approval state). The replace confirmation names every one of those connections first, because replacing changes the login for all of
 * them. A box explains that one account can serve several systems and only reaches the connections listed here.
 * The usage route takes the asset id, which the asset list does not carry; it is found by name and project among the saved logins (a
 * read that needs permission to manage connectors). Without it the view says where-used is shown to people who manage connectors.
 * Secrets: the replace form holds the user name and password only while typed; both are sent once in a request body, the password is
 * cleared whatever happens, and neither goes into a URL, storage or a log. The password input uses `autocomplete="new-password"`.
 */
import { useEffect, useState } from 'react';
import { useClients } from '@/shared/api/ClientProvider';
import type { AssetSummary } from '@/shared/api/IAssetClient';
import type { LoginUsage, SavedLogin } from '@/shared/api/ICredentialLoginsClient';
import { Alert, Button, StatusChip } from '@/shared/ui';
import { Dialog } from '@/shared/ui/Dialog';
import { describeLoginFailure } from '@/features/agent-hub/connectors/wizard/loginMessages';
import { SecretFields } from '@/features/agent-hub/connectors/wizard/SignInStep';
import { connectionTypeWords, linkStatusWords } from '@/features/agent-hub/connectors/links/linkWords';

/** The connection types whose saved logins can be listed (the credential-logins route's types). */
const LOGIN_LIST_TYPES = ['browser', 'sql-server', 'mailbox'] as const;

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
 * The confirmation sentence of Replace password.
 * @param usage Where the login is used (names only).
 * @returns A sentence that names every connection, or says none uses it.
 */
export function replaceConfirmText(usage: LoginUsage | null): string {
  const names = [...new Set((usage?.connections ?? []).map((c) => (c.projectName ? `${c.connectionName} (${c.projectName})` : c.connectionName)))];
  if (names.length === 0) return 'No connection uses this login yet. The old username and password cannot be recovered.';
  return `Replacing the password changes it for every connection listed: ${names.join(', ')}. The old username and password cannot be recovered.`;
}

/**
 * The Credential asset dialog.
 * @param props The asset row and the close callback.
 * @returns The details, the Replace password flow and the usage list.
 * @remarks
 * Steps:
 * 1. Find the asset's id among the saved logins (name and project must match); then read its usage. A failed lookup is shown as a plain note, not an error page.
 * 2. Show Name, Kind, the vault line, Last changed and the connections it signs in to.
 * 3. Replace password opens a confirmation that names every connection from the usage, with the two fields; sending clears the password at once.
 */
export function CredentialAssetView({ asset, onClose }: { asset: AssetSummary; onClose(): void }) {
  const { credentialLoginsClient } = useClients();
  const [assetId, setAssetId] = useState<string | null>(null);
  const [usage, setUsage] = useState<LoginUsage | null>(null);
  const [note, setNote] = useState<string | null>(null);
  const [loading, setLoading] = useState(true);
  const [replacing, setReplacing] = useState(false);
  const [username, setUsername] = useState('');
  const [password, setPassword] = useState('');
  const [busy, setBusy] = useState(false);
  const [failure, setFailure] = useState<string | null>(null);
  const [replaced, setReplaced] = useState<string | null>(null);
  const [reload, setReload] = useState(0);

  useEffect(() => {
    let cancelled = false;
    setLoading(true);
    (async () => {
      try {
        let found: SavedLogin | undefined;
        for (const t of LOGIN_LIST_TYPES) {
          const list = await credentialLoginsClient.list(t);
          found = list.find((l) => l.name === asset.name && l.projectId === asset.projectId && l.scopeName === asset.credentialScopeName);
          if (found) break;
        }
        if (cancelled) return;
        if (!found) {
          setNote('Where this login is used could not be found. It may not be a login added for a connection.');
          setLoading(false);
          return;
        }
        setAssetId(found.assetId);
        const u = await credentialLoginsClient.getUsage(found.assetId);
        if (cancelled) return;
        setUsage(u);
        setNote(null);
      } catch {
        if (!cancelled) setNote('Where this login is used is shown to people who can manage connectors.');
      } finally {
        if (!cancelled) setLoading(false);
      }
    })();
    return () => {
      cancelled = true;
    };
  }, [credentialLoginsClient, asset.name, asset.projectId, asset.credentialScopeName, reload]);

  /**
   * Sends the new login once, then clears the typed values.
   * @remarks Steps: send the user name and password in one request body; whatever happens clear the password; on success close the form, clear the user name, say it was replaced and reload the usage; on failure show the plain sentence.
   */
  async function replace() {
    if (!assetId) return;
    setBusy(true);
    setFailure(null);
    const user = username;
    const pass = password;
    try {
      await credentialLoginsClient.replace(assetId, { username: user, password: pass });
      setUsername('');
      setReplacing(false);
      setReplaced('Replaced in the vault. It is never shown again.');
      setReload((n) => n + 1);
    } catch (e) {
      setFailure(describeLoginFailure(e));
    } finally {
      setPassword('');
      setBusy(false);
    }
  }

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
              In the vault, never shown
            </dd>
          </div>
          <div className="grid grid-cols-1 gap-x-4 sm:grid-cols-[11rem_1fr]">
            <dt className="text-ink-soft">Last changed</dt>
            <dd className="text-ink">{changed ?? (loading ? 'Loading…' : 'Not known')}</dd>
          </div>
        </dl>

        {replaced && (
          <Alert tone="success">
            <span role="status">{replaced}</span>
          </Alert>
        )}
        {assetId && !replacing && (
          <div>
            <Button size="sm" onClick={() => { setReplacing(true); setFailure(null); setReplaced(null); }}>
              Replace password
            </Button>
          </div>
        )}
        {replacing && (
          <div className="flex flex-col gap-3 rounded-md border border-line p-3" data-testid="replace-form">
            <Alert tone="warning">
              <span data-testid="replace-confirm">{replaceConfirmText(usage)}</span>
            </Alert>
            <SecretFields idBase="cred-replace" username={username} password={password} onUsername={setUsername} onPassword={setPassword} />
            <p className="text-xs text-ink-muted">Enter the username and the new password. Both go straight to the vault and are never shown again, not even to you.</p>
            {failure && (
              <p role="alert" className="text-sm text-danger" data-testid="replace-failure">
                {failure}
              </p>
            )}
            <div className="flex gap-2">
              <Button variant="danger" size="sm" disabled={busy || username === '' || password === ''} onClick={() => void replace()}>
                {busy ? 'Replacing...' : 'Replace password'}
              </Button>
              <Button
                size="sm"
                disabled={busy}
                onClick={() => {
                  setReplacing(false);
                  setUsername('');
                  setPassword('');
                }}
              >
                Cancel
              </Button>
            </div>
          </div>
        )}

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
          <p className="mt-1">Replacing the password changes it for every connection listed, so the warning names them all first.</p>
        </div>

        <div className="flex justify-end">
          <Button onClick={onClose}>Close</Button>
        </div>
      </div>
    </Dialog>
  );
}
