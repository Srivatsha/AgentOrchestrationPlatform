/**
 * File: SignInStep.tsx
 * Added 2026-11-26 (build-browser-connection-wizard, part B). The Sign-in step of the connection wizard, for Browser, SQL Server and
 * Mailbox: how the connection signs in, by login NAME. Three choices: "Use a saved login" (a select of the saved logins of this
 * connection type, each with "used by N connections", and the chosen one's vault status), "New login" and, for Browser only, "No sign-in".
 * The platform derives the credential scope and the target type: the user never types a scope here, and Advanced (collapsed) shows
 * what was derived, read only.
 * Revision 3 (build-project-connections, owner 2026-11-26): logins come only from the vault. New login asks for a Name, the Kind the connection
 * accepts (SQL Server, Browser and IMAP: Username and password; Microsoft 365: Microsoft 365 app) and Belongs to (Shared here: the connection
 * does not exist yet), and creates a pointer; after that the step shows "Store this login in your vault at <entry name>" with Copy and the fields.
 * Replace login is gone. There is no username or password input in this file: the platform never takes the values.
 */
import { useId, useState } from 'react';
import { useClients } from '@/shared/api/ClientProvider';
import type { AddedLogin, LoginConnectionType, SavedLogin } from '@/shared/api/ICredentialLoginsClient';
import { Alert } from '@/shared/ui';
import { useHubLoad } from '../../useHubLoad';
import { NewLoginForm, VaultEntryNotice } from '../logins/NewLogin';
import { VaultStatus } from '../logins/VaultStatus';
import { offeredKind, vaultChip } from '../logins/vaultWords';
import { describeCapabilityReason, describeLoginFailure } from './loginMessages';
import type { SignInChoice } from './wizardModel';

/** The words "used by N connections". */
export function usedByText(count: number): string {
  return `used by ${count} ${count === 1 ? 'connection' : 'connections'}`;
}

/**
 * The Sign-in step.
 * @param props The connection type key (browser, sql-server or mailbox), the connection name, the mailbox protocol (imap or graph) when it is a mailbox, the chosen scope name, the radio choice, the problem to show and the callbacks.
 * @returns The three choices, the saved-login select with its vault status, the New login form, the vault entry notice, Advanced and any refusal.
 * @remarks
 * Steps:
 * 1. Read whether this caller may create a login, and the saved logins of this type (a mailbox passes its protocol so only fitting logins are listed; each carries its vault state, shown in the option). A failed read is shown in words.
 * 2. "Use a saved login": pick one by name; the choice sets the wizard's scope name and the chosen login's vault status shows under it. "No sign-in" (Browser only) clears it.
 * 3. "New login": Name (prefilled "<connection name> login"), Kind and Belongs to; Create login sends the name and the kind and no value.
 * 4. On success: show the vault entry name with Copy and the fields, reload the list and select the new login.
 */
export function SignInStep({
  connectionType,
  connectionName,
  mailboxProtocol,
  scope,
  choice,
  problem,
  onChoice,
  onScope,
}: {
  connectionType: LoginConnectionType;
  connectionName: string;
  /** For a mailbox: imap or graph (Microsoft 365). */
  mailboxProtocol?: string;
  scope: string;
  choice: SignInChoice;
  problem: string | null;
  onChoice(choice: SignInChoice): void;
  onScope(scopeName: string): void;
}) {
  const { credentialLoginsClient } = useClients();
  const idBase = useId();
  const caps = useHubLoad(() => credentialLoginsClient.getCapabilities(), [credentialLoginsClient]);
  const listProtocol = connectionType === 'mailbox' ? (mailboxProtocol === 'graph' ? 'graph' : 'imap') : undefined;
  const logins = useHubLoad(() => credentialLoginsClient.list(connectionType, listProtocol), [credentialLoginsClient, connectionType, listProtocol]);
  const [created, setCreated] = useState<AddedLogin | null>(null);

  const canAdd = caps.state.status === 'ready' && caps.state.data.canAdd;
  const addNote = caps.state.status === 'ready' && !caps.state.data.canAdd ? describeCapabilityReason(caps.state.data.reason) : caps.state.status === 'error' ? describeCapabilityReason('UNKNOWN') : null;
  const list: SavedLogin[] = logins.state.status === 'ready' ? logins.state.data : [];
  const chosen = list.find((l) => l.scopeName === scope) ?? null;
  const targetType = chosen?.targetType ?? created?.targetType ?? null;
  const protocol = connectionType === 'mailbox' ? (mailboxProtocol === 'graph' ? 'graph' : 'imap') : undefined;
  const kind = offeredKind(connectionType, null, protocol);

  /** A login was created: keep its vault notice, select it and reload the list. */
  function createdLogin(result: AddedLogin) {
    setCreated(result);
    onScope(result.scopeName);
    onChoice('saved');
    logins.reload();
  }

  const missingChoice = scope !== '' && !list.some((l) => l.scopeName === scope);

  return (
    <div className="flex flex-col gap-4" data-testid="signin-step">
      <p className="text-sm text-ink-soft">How should this connection sign in? A login is kept in the vault by your vault team. It is never shown here, and it is sent only to the site of this connection after a second person approves it.</p>
      <fieldset className="flex flex-col gap-3">
        <legend className="sr-only">How the connection signs in</legend>

        <div className="flex flex-col gap-2 rounded-md border border-line p-3">
          <label className="flex items-center gap-2 text-sm font-medium text-ink">
            <input type="radio" name={`${idBase}-choice`} checked={choice === 'saved'} onChange={() => onChoice('saved')} />
            Use a saved login
          </label>
          {choice === 'saved' && (
            <div className="flex flex-col gap-2 pl-6">
              {logins.state.status === 'error' && <Alert tone="warning">{describeLoginFailure(logins.state.error)}</Alert>}
              <label className="field-label" htmlFor={`${idBase}-saved`}>
                Saved login
              </label>
              <select id={`${idBase}-saved`} className="field-input" value={scope} onChange={(e) => onScope(e.target.value)}>
                <option value="">Choose a saved login</option>
                {list.map((l) => (
                  <option key={l.assetId} value={l.scopeName}>
                    {`${l.name} (${usedByText(l.connectionCount)}) · ${vaultChip(l.vault).label}`}
                  </option>
                ))}
                {missingChoice && <option value={scope}>{scope}</option>}
              </select>
              {logins.state.status === 'ready' && list.length === 0 && <p className="text-xs text-ink-muted">No saved logins for this kind of connection yet. Create one below.</p>}
              {chosen && created?.assetId !== chosen.assetId && <VaultStatus key={chosen.assetId} assetId={chosen.assetId} />}
            </div>
          )}
        </div>

        <div className="flex flex-col gap-2 rounded-md border border-line p-3">
          <label className={`flex items-center gap-2 text-sm font-medium ${canAdd ? 'text-ink' : 'text-disabled-ink'}`}>
            <input type="radio" name={`${idBase}-choice`} checked={choice === 'add'} disabled={!canAdd} aria-describedby={addNote ? `${idBase}-add-note` : undefined} onChange={() => onChoice('add')} />
            New login
          </label>
          {addNote && (
            <p id={`${idBase}-add-note`} className="pl-6 text-xs text-ink-muted" data-testid="add-login-note">
              {addNote}
            </p>
          )}
          {choice === 'add' && canAdd && (
            <div className="pl-6">
              <NewLoginForm
                connection={{ connectionType, connectionName: connectionName.trim(), ...(protocol ? { mailboxProtocol: protocol } : {}) }}
                kind={kind}
                defaultName={`${connectionName.trim() || 'New connection'} login`}
                home={{ project: null, allowShared: true }}
                onCreated={createdLogin}
              />
            </div>
          )}
        </div>

        {connectionType === 'browser' && (
          <div className="rounded-md border border-line p-3">
            <label className="flex items-center gap-2 text-sm font-medium text-ink">
              <input type="radio" name={`${idBase}-choice`} checked={choice === 'none'} onChange={() => onChoice('none')} />
              No sign-in
            </label>
            {choice === 'none' && <p className="pl-6 pt-1 text-xs text-ink-muted">The start page is public. The browser opens it without a login.</p>}
          </div>
        )}
      </fieldset>

      {created && <VaultEntryNotice created={created} />}
      {problem && (
        <p role="alert" className="text-sm text-danger" data-testid="signin-problem">
          {problem}
        </p>
      )}

      <details className="rounded-md border border-line p-3">
        <summary className="cursor-pointer text-sm font-medium text-ink-soft">Advanced</summary>
        <dl className="mt-2 grid grid-cols-1 gap-x-6 gap-y-1 text-sm sm:grid-cols-[10rem_1fr]">
          <dt className="text-ink-soft">Credential target type</dt>
          <dd className="font-mono text-xs text-ink" data-testid="advanced-target">{targetType ?? 'Set by the platform'}</dd>
          <dt className="text-ink-soft">Credential scope name</dt>
          <dd className="font-mono text-xs text-ink" data-testid="advanced-scope">{choice === 'none' || scope === '' ? 'Set by the platform when you create a login' : scope}</dd>
        </dl>
        <p className="mt-2 text-xs text-ink-muted">The platform picks these from the connection's name and type. You do not type them.</p>
      </details>
    </div>
  );
}
