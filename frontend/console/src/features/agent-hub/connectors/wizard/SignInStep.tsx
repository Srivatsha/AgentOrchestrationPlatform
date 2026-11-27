/**
 * File: SignInStep.tsx
 * Added 2026-11-26 (build-browser-connection-wizard, part B). The Sign-in step of the connection wizard, for Browser, SQL Server and
 * Mailbox: how the connection signs in, by login NAME. Three choices: "Use a saved login" (a select of the saved logins of this
 * connection type, each with "used by N connections"), "Add a login" (login name, user name and password, sent once to the vault
 * and never shown again) and, for Browser only, "No sign-in". The platform derives the credential scope and the target type: the
 * user never types a scope here, and Advanced (collapsed) shows what was derived, read only. "Replace login" next to a chosen saved
 * login opens the same two fields and replaces the stored login.
 * Secrets: the user name and password live only in this component's state while they are typed. They are sent in one request body,
 * then cleared at once (the password on success and on failure alike). They never go into a URL, storage, a log, the wizard's state
 * or the save body; the password input is `type="password"` with `autocomplete="new-password"`.
 */
import { useId, useState } from 'react';
import { useClients } from '@/shared/api/ClientProvider';
import type { LoginConnectionType, SavedLogin } from '@/shared/api/ICredentialLoginsClient';
import { Alert, Button } from '@/shared/ui';
import { useHubLoad } from '../../useHubLoad';
import { describeCapabilityReason, describeLoginFailure, replaceWarning } from './loginMessages';
import type { SignInChoice } from './wizardModel';

/** What the step reports back to the wizard when a login was added. */
export interface AddedLoginInfo {
  loginName: string;
  targetType: string;
  scopeName: string;
}

/** The words "used by N connections". */
export function usedByText(count: number): string {
  return `used by ${count} ${count === 1 ? 'connection' : 'connections'}`;
}

/**
 * The two secret inputs shared by Add a login and Replace login.
 * @param props The ids prefix, the two values and their setters.
 * @returns A user name text input and a password input (`autocomplete="new-password"`).
 */
export function SecretFields({ idBase, username, password, onUsername, onPassword }: { idBase: string; username: string; password: string; onUsername(v: string): void; onPassword(v: string): void }) {
  return (
    <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
      <div>
        <label className="field-label" htmlFor={`${idBase}-user`}>
          Username
        </label>
        <input id={`${idBase}-user`} className="field-input" type="text" autoComplete="off" spellCheck={false} maxLength={256} value={username} onChange={(e) => onUsername(e.target.value)} />
      </div>
      <div>
        <label className="field-label" htmlFor={`${idBase}-pass`}>
          Password
        </label>
        <input id={`${idBase}-pass`} className="field-input" type="password" autoComplete="new-password" maxLength={1024} value={password} onChange={(e) => onPassword(e.target.value)} />
      </div>
    </div>
  );
}

/**
 * The Sign-in step.
 * @param props The connection type key (browser, sql-server or mailbox), the connection name, whether Microsoft 365 (saved logins only) applies, the chosen scope name, the radio choice, the problem to show and the callbacks.
 * @returns The three choices, the saved-login select, the add form, the success line, Advanced and any refusal.
 * @remarks
 * Steps:
 * 1. Read whether the platform takes logins from the Console, and the saved logins of this type. A failed read is shown in words.
 * 2. "Use a saved login": pick one by name; the choice sets the wizard's scope name. "No sign-in" (Browser only) clears it.
 * 3. "Add a login": needs a login name (prefilled "<connection name> login"), a user name and a password. Save login sends them once; whatever the outcome, the password is cleared at once (and the user name on success).
 * 4. On success: say "Login <name> saved to the vault. It is never shown again.", reload the list and select the new login.
 * 5. Replace login (shown beside a chosen saved login when adding is possible): the same two fields, sent to the replace call, then cleared.
 */
export function SignInStep({
  connectionType,
  connectionName,
  savedOnly = false,
  scope,
  choice,
  problem,
  onChoice,
  onScope,
}: {
  connectionType: LoginConnectionType;
  connectionName: string;
  /** True when only saved logins may be used (a Microsoft 365 mailbox): Add a login is greyed out. */
  savedOnly?: boolean;
  scope: string;
  choice: SignInChoice;
  problem: string | null;
  onChoice(choice: SignInChoice): void;
  onScope(scopeName: string): void;
}) {
  const { credentialLoginsClient } = useClients();
  const idBase = useId();
  const caps = useHubLoad(() => credentialLoginsClient.getCapabilities(), [credentialLoginsClient]);
  const logins = useHubLoad(() => credentialLoginsClient.list(connectionType), [credentialLoginsClient, connectionType]);
  const [loginName, setLoginName] = useState(`${connectionName.trim() || 'New connection'} login`);
  const [username, setUsername] = useState('');
  const [password, setPassword] = useState('');
  const [busy, setBusy] = useState(false);
  const [failure, setFailure] = useState<string | null>(null);
  const [success, setSuccess] = useState<string | null>(null);
  const [added, setAdded] = useState<AddedLoginInfo | null>(null);
  const [replacing, setReplacing] = useState(false);

  const canAdd = caps.state.status === 'ready' && caps.state.data.canAdd && !savedOnly;
  const addNote = savedOnly
    ? 'A Microsoft 365 mailbox uses a saved login only. Ask your platform team to store it, then choose it here.'
    : caps.state.status === 'ready' && !caps.state.data.canAdd
      ? describeCapabilityReason(caps.state.data.reason)
      : caps.state.status === 'error'
        ? describeCapabilityReason(null)
        : null;
  const list: SavedLogin[] = logins.state.status === 'ready' ? logins.state.data : [];
  const chosen = list.find((l) => l.scopeName === scope) ?? null;
  const targetType = chosen?.targetType ?? added?.targetType ?? null;

  /**
   * Sends the typed login once, then clears the typed values.
   * @param mode add (a new login) or replace (the chosen saved login).
   * @remarks Steps: send the user name and password in the request body; whatever happens, clear the password (and the user name on success) at once; on success say it is saved and never shown again, select the new login and reload the list; on failure show the plain sentence.
   */
  async function sendLogin(mode: 'add' | 'replace') {
    setBusy(true);
    setFailure(null);
    setSuccess(null);
    const user = username;
    const pass = password;
    try {
      if (mode === 'add') {
        const name = loginName.trim();
        const result = await credentialLoginsClient.add({ connectionType, connectionName: connectionName.trim(), loginName: name, username: user, password: pass });
        setUsername('');
        setAdded({ loginName: result.loginName, targetType: result.targetType, scopeName: result.scopeName });
        setSuccess(`Login ${result.loginName} saved to the vault. It is never shown again.`);
        onScope(result.scopeName);
        onChoice('saved');
        logins.reload();
      } else if (chosen) {
        await credentialLoginsClient.replace(chosen.assetId, { username: user, password: pass });
        setUsername('');
        setReplacing(false);
        setSuccess(`Login ${chosen.name} replaced in the vault. It is never shown again.`);
        logins.reload();
      }
    } catch (e) {
      setFailure(describeLoginFailure(e));
    } finally {
      setPassword('');
      setBusy(false);
    }
  }

  const missingChoice = scope !== '' && !list.some((l) => l.scopeName === scope);

  return (
    <div className="flex flex-col gap-4" data-testid="signin-step">
      <p className="text-sm text-ink-soft">How should this connection sign in? A login is kept in the vault. It is never shown here, and it is sent only to the site of this connection after a second person approves it.</p>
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
                    {`${l.name} (${usedByText(l.connectionCount)})`}
                  </option>
                ))}
                {missingChoice && <option value={scope}>{scope}</option>}
              </select>
              {logins.state.status === 'ready' && list.length === 0 && <p className="text-xs text-ink-muted">No saved logins for this kind of connection yet. Add one below.</p>}
              {chosen && canAdd && !replacing && (
                <div>
                  <Button size="sm" onClick={() => { setReplacing(true); setFailure(null); setSuccess(null); }}>
                    Replace login
                  </Button>
                </div>
              )}
              {chosen && replacing && (
                <div className="flex flex-col gap-2 rounded-md bg-section-head p-3" data-testid="replace-login">
                  {(chosen.activeConnectionCount ?? 0) > 0 && (
                    <Alert tone="warning">
                      <span data-testid="replace-warning">{replaceWarning(chosen.activeConnectionCount ?? 0)}</span>
                    </Alert>
                  )}
                  <p className="text-xs text-ink-soft">{`This replaces the login for everything that uses ${chosen.name} (${usedByText(chosen.connectionCount)}). The old one cannot be recovered.`}</p>
                  <SecretFields idBase={`${idBase}-replace`} username={username} password={password} onUsername={setUsername} onPassword={setPassword} />
                  <div className="flex gap-2">
                    <Button variant="primary" size="sm" disabled={busy || username === '' || password === ''} onClick={() => void sendLogin('replace')}>
                      {busy ? 'Saving...' : 'Replace login'}
                    </Button>
                    <Button size="sm" disabled={busy} onClick={() => { setReplacing(false); setUsername(''); setPassword(''); }}>
                      Cancel
                    </Button>
                  </div>
                </div>
              )}
            </div>
          )}
        </div>

        <div className="flex flex-col gap-2 rounded-md border border-line p-3">
          <label className={`flex items-center gap-2 text-sm font-medium ${canAdd ? 'text-ink' : 'text-disabled-ink'}`}>
            <input type="radio" name={`${idBase}-choice`} checked={choice === 'add'} disabled={!canAdd} aria-describedby={addNote ? `${idBase}-add-note` : undefined} onChange={() => onChoice('add')} />
            Add a login
          </label>
          {addNote && (
            <p id={`${idBase}-add-note`} className="pl-6 text-xs text-ink-muted" data-testid="add-login-note">
              {addNote}
            </p>
          )}
          {choice === 'add' && canAdd && (
            <div className="flex flex-col gap-3 pl-6">
              <div>
                <label className="field-label" htmlFor={`${idBase}-name`}>
                  Login name
                </label>
                <input id={`${idBase}-name`} className="field-input" value={loginName} maxLength={100} onChange={(e) => setLoginName(e.target.value)} />
              </div>
              <SecretFields idBase={`${idBase}-add`} username={username} password={password} onUsername={setUsername} onPassword={setPassword} />
              <p className="text-xs text-ink-muted">The user name and password go straight to the vault. They are never shown again, not even to you.</p>
              <div>
                <Button variant="primary" size="sm" disabled={busy || loginName.trim() === '' || username === '' || password === ''} onClick={() => void sendLogin('add')}>
                  {busy ? 'Saving...' : 'Save login'}
                </Button>
              </div>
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

      {success && (
        <Alert tone="success">
          <span role="status" data-testid="login-saved">{success}</span>
        </Alert>
      )}
      {failure && (
        <p role="alert" className="text-sm text-danger" data-testid="login-failure">
          {failure}
        </p>
      )}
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
          <dd className="font-mono text-xs text-ink" data-testid="advanced-scope">{choice === 'none' || scope === '' ? 'Set by the platform when you save a login' : scope}</dd>
        </dl>
        <p className="mt-2 text-xs text-ink-muted">The platform picks these from the connection's name and type. You do not type them.</p>
      </details>
    </div>
  );
}
