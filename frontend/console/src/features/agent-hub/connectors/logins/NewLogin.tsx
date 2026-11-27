/**
 * File: NewLogin.tsx
 * Added 2026-11-26 (build-project-connections revision 3, R3-B7). The two parts of "New login", shared by the link dialog and the wizard's Sign-in step:
 *  - `NewLoginForm`: Name, Kind (only the kind the connection accepts) and Belongs to (This project, or Shared where allowed). Create login sends
 *    the name and the kind and NEVER a value: the platform takes no username or password; the login is stored in the vault by the vault team.
 *  - `VaultEntryNotice`: after a login was created, "Store this login in your vault at <vault entry name>" with a Copy button, "fields: ..." and the
 *    login's vault status with Check the vault now.
 * There is no username input and no password input anywhere here.
 */
import { useId, useRef, useState } from 'react';
import { useClients } from '@/shared/api/ClientProvider';
import type { AddLoginInput, AddedLogin } from '@/shared/api/ICredentialLoginsClient';
import { Alert, Button } from '@/shared/ui';
import { describeLoginFailure } from '../wizard/loginMessages';
import { VaultStatus } from './VaultStatus';
import type { OfferedKind } from './vaultWords';

/** Where a new login may belong. */
export interface LoginHome {
  /** The project the login can belong to, or null when the caller is not working inside a project. */
  project: { id: string; name: string } | null;
  /** Whether "Shared" (a tenant login) is offered. */
  allowShared: boolean;
}

/**
 * The New login form.
 * @param props The id prefix, the connection part of the request (id, or type and name), the one kind the connection accepts, the default name, where the login may belong and the callbacks.
 * @returns Name, Kind (read only), Belongs to and Create login, with the refusal sentence under them.
 * @remarks
 * Steps:
 * 1. Name is prefilled; Kind shows the one accepted kind (a single fixed choice); Belongs to defaults to This project when there is one, else Shared.
 * 2. Create login sends `{ connectionId | connectionType + connectionName, loginName, kind, projectId? }`: no value member.
 * 3. On success the result (entry name, fields) goes to `onCreated`; a refusal shows the server's own sentence for the coded refusals.
 */
export function NewLoginForm({
  connection,
  kind,
  defaultName,
  home,
  onCreated,
}: {
  connection: Pick<AddLoginInput, 'connectionId' | 'connectionType' | 'connectionName' | 'mailboxProtocol'>;
  kind: OfferedKind;
  defaultName: string;
  home: LoginHome;
  onCreated(created: AddedLogin): void;
}) {
  const { credentialLoginsClient } = useClients();
  const idBase = useId();
  const [name, setName] = useState(defaultName);
  const [belongs, setBelongs] = useState<'project' | 'shared'>(home.project ? 'project' : 'shared');
  const [busy, setBusy] = useState(false);
  const [failure, setFailure] = useState<string | null>(null);
  const busyRef = useRef(false);

  /** Creates the login (a pointer; nothing goes to the vault). */
  async function create() {
    if (busyRef.current) return;
    busyRef.current = true;
    setBusy(true);
    setFailure(null);
    try {
      const body: AddLoginInput = { ...connection, loginName: name.trim(), kind: kind.kind };
      if (belongs === 'project' && home.project) body.projectId = home.project.id;
      onCreated(await credentialLoginsClient.add(body));
    } catch (e) {
      setFailure(describeLoginFailure(e));
    } finally {
      busyRef.current = false;
      setBusy(false);
    }
  }

  const sharedOnly = !home.project;
  return (
    <div className="flex flex-col gap-3" data-testid="new-login-form">
      <div className="grid grid-cols-1 gap-3 sm:grid-cols-3">
        <div>
          <label className="field-label" htmlFor={`${idBase}-name`}>
            Name
          </label>
          <input id={`${idBase}-name`} className="field-input" maxLength={100} value={name} onChange={(e) => setName(e.target.value)} />
        </div>
        <div>
          <label className="field-label" htmlFor={`${idBase}-kind`}>
            Kind
          </label>
          <select id={`${idBase}-kind`} className="field-input" value={kind.kind} disabled>
            <option value={kind.kind}>{kind.label}</option>
          </select>
        </div>
        <div>
          <label className="field-label" htmlFor={`${idBase}-belongs`}>
            Belongs to
          </label>
          <select id={`${idBase}-belongs`} className="field-input" value={belongs} disabled={sharedOnly || !home.allowShared} onChange={(e) => setBelongs(e.target.value as 'project' | 'shared')}>
            {home.project && <option value="project">{`This project (${home.project.name})`}</option>}
            {(home.allowShared || sharedOnly) && <option value="shared">Shared</option>}
          </select>
        </div>
      </div>
      <p className="text-xs text-ink-muted">The platform never takes a username or password. After you create the login, it shows where your vault team stores it.</p>
      {failure && (
        <p role="alert" className="text-sm text-danger" data-testid="login-failure">
          {failure}
        </p>
      )}
      <div>
        <Button variant="primary" size="sm" disabled={busy || name.trim() === ''} onClick={() => void create()}>
          {busy ? 'Creating...' : 'Create login'}
        </Button>
      </div>
    </div>
  );
}

/**
 * What to tell the vault team after a login was created.
 * @param props The created login.
 * @returns "Store this login in your vault at <entry name>", a Copy button, "fields: ...", and the vault status.
 * @remarks Steps: show the entry name the server returned (never composed here) with a Copy that puts it on the clipboard and says Copied; list the field names; show the vault status of the new login with Check the vault now.
 */
export function VaultEntryNotice({ created }: { created: AddedLogin }) {
  const [copied, setCopied] = useState(false);
  const timer = useRef<ReturnType<typeof setTimeout> | undefined>(undefined);

  /** Copies the entry name and says Copied briefly. */
  async function copy() {
    try {
      await navigator.clipboard.writeText(created.vaultEntryName);
      setCopied(true);
      clearTimeout(timer.current);
      timer.current = setTimeout(() => setCopied(false), 1800);
    } catch {
      setCopied(false);
    }
  }

  return (
    <Alert tone="success" title={`Login ${created.loginName} created`}>
      <div className="flex flex-col gap-2" data-testid="vault-entry-notice">
        <p>
          Store this login in your vault at <span className="font-mono text-xs" data-testid="vault-entry-name">{created.vaultEntryName}</span>
        </p>
        <div className="flex flex-wrap items-center gap-2">
          <Button size="sm" onClick={() => void copy()}>
            {copied ? 'Copied' : 'Copy'}
          </Button>
          <span role="status" aria-live="polite" className="sr-only">
            {copied ? 'Copied to clipboard' : ''}
          </span>
          <span className="text-xs text-ink-soft" data-testid="vault-fields">{`fields: ${created.fields.join(', ')}`}</span>
        </div>
        <VaultStatus assetId={created.assetId} />
      </div>
    </Alert>
  );
}
