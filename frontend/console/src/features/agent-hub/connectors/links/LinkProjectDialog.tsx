/**
 * File: LinkProjectDialog.tsx
 * Added 2026-11-26 (build-project-connections A8). The Link a project flow, in a dialog, used four ways:
 *  - from a connection's Projects tab ("+ Link a project": pick a project, then how it signs in, then the data it may read);
 *  - from a project's Connections tab ("+ Use a connection": the project is fixed, pick a connection from the linkable ones);
 *  - Change login and Change data on an existing link (the same two steps with the current values; Change login stops after step 1
 *    and Change data starts at step 2). A change starts from the link's approved picks (`operations` on the row), so Change login keeps
 *    them without a second visit to step 2; "Also change the data" goes there by choice.
 * Step 1 is "How this project signs in": "Use a Credential asset" (a select of the logins the server's kind rule offers, with the
 * kind line under it, and the chosen login's vault status) or "New login" (Name, Kind, Belongs to: creates a pointer with the project id, shows
 * where the vault team stores it and selects the new login). Step 2 is "Data it can read": everything the connection offers, or only the ticked items; it is
 * skipped, with one line saying why, for a connection that has no separate data to pick. Submitting asks a second person to approve;
 * nothing changes for runs until they do.
 * Revision 3 (owner 2026-11-26): the Console takes no username or password. New login sends a name and a kind only; after it the dialog shows
 * "Store this login in your vault at <entry name>" with Copy and the fields. A link may be requested for a login that is not in the vault yet.
 * Updated 2026-11-27 (build-project-connections-b, B4; screen 9): step 2 shows each item's kind label (Table, View, Indexed view, Query...), lists items that wait for the connection's approval
 * disabled with "(waiting for approval)", adds an "In a workflow" card (how a picked query appears as a Run tool step with its @inputs bound), and says items added later are not given until the link is changed.
 * Updated 2026-11-29 (build-send-email-step): a mailbox link's step 1 adds "This project may": Read email (always part of the link) and Send email; the request and change carry `allowSend`.
 */
import { useCallback, useEffect, useId, useRef, useState } from 'react';
import { useClients } from '@/shared/api/ClientProvider';
import { PERMISSIONS, useHasPermission } from '@/features/auth/permissions';
import type { LinkChoices, LinkConnection, LinkProject, LinkableConnection, ProjectLinkRow } from '@/shared/api/IProjectLinksClient';
import type { AddedLogin } from '@/shared/api/ICredentialLoginsClient';
import { Alert, Button } from '@/shared/ui';
import { Dialog } from '@/shared/ui/Dialog';
import { NewLoginForm, VaultEntryNotice } from '../logins/NewLogin';
import { VaultStatus } from '../logins/VaultStatus';
import { offeredKindFromCode } from '../logins/vaultWords';
import { NO_SEPARATE_DATA_LINE, OUTSIDE_PROJECT_LABEL, addLoginReasonWords, connectionTypeWords, describeLinkFailure, kindLine } from './linkWords';

/** What the dialog is asked to do. */
export interface LinkProjectDialogProps {
  /** create a new link, or change an existing one. */
  mode: 'create' | 'change';
  /** Change only: which part to change; login stops after step 1, data starts at step 2. */
  focus?: 'login' | 'data';
  /** The connection when it is fixed (the connection side, and every change). */
  connection?: LinkConnection;
  /** The project when it is fixed (the project side, and every change); null means workflows outside a project. */
  project?: LinkProject | null;
  /** Create from a connection: the projects not yet linked to pick from. */
  chooseProjects?: LinkProject[];
  /** Create from a connection: also offer "Workflows outside a project" (a tenant Admin's choice). */
  allowOutside?: boolean;
  /** Create from a project: the linkable connections to pick from. */
  chooseConnections?: LinkableConnection[];
  /** Change: the link row being changed. */
  existing?: ProjectLinkRow;
  /** Closes without saving. */
  onClose(): void;
  /** Called with a plain sentence after the request was accepted. */
  onSubmitted(message: string): void;
}

/** The connection types whose login can be added from the Console (the credential-logins route's types). */
const LOGIN_TYPES: readonly string[] = ['browser', 'sql-server', 'mailbox'];

/**
 * The Link a project dialog.
 * @param props See {@link LinkProjectDialogProps}.
 * @returns The two-step dialog.
 * @remarks
 * Steps:
 * 1. Work out the target: the fixed connection and project, or the ones picked in the first fields.
 * 2. Load the choices for that target (logins the kind rule offers, operations, whether a login can be added). A reload after Add a new login keeps the form on screen.
 * 3. Step 1: pick a login or add one; adding sends the typed values once with the project id, clears them, selects the new login and reloads the choices.
 * 4. Step 2 (only when the connection has operations): everything, or tick the items; a selected scope needs at least one tick.
 * 5. Submit sends the request or the change; a refusal shows the server's plain sentence and the dialog stays open.
 */
export function LinkProjectDialog(props: LinkProjectDialogProps) {
  const { mode, focus, existing, onClose, onSubmitted } = props;
  const { projectLinksClient } = useClients();
  const canShare = useHasPermission(PERMISSIONS.connectorsManage) && useHasPermission(PERMISSIONS.assetsManage);
  const idBase = useId();
  const [connId, setConnId] = useState(props.connection?.id ?? '');
  const [projKey, setProjKey] = useState(props.project === undefined ? '' : props.project === null ? 'none' : props.project.id);
  const fixedProject = props.project !== undefined;
  const projectId = projKey === '' || projKey === 'none' ? null : projKey;
  const projectReady = fixedProject || projKey !== '';
  const target = connId !== '' && projectReady ? { connectionId: connId, projectId } : null;
  const projectName = props.project?.name ?? props.chooseProjects?.find((p) => p.id === projKey)?.name ?? (projKey === 'none' || props.project === null ? OUTSIDE_PROJECT_LABEL : '');

  const [choices, setChoices] = useState<LinkChoices | null>(null);
  const [choicesError, setChoicesError] = useState<string | null>(null);
  const [step, setStep] = useState<'login' | 'data'>(mode === 'change' && focus === 'data' ? 'data' : 'login');
  const [loginMode, setLoginMode] = useState<'asset' | 'add'>('asset');
  const [loginId, setLoginId] = useState(existing?.login?.assetId ?? '');
  const [justAdded, setJustAdded] = useState<AddedLogin | null>(null);
  const [dataScope, setDataScope] = useState<'all' | 'selected'>(existing?.dataScope === 'selected' ? 'selected' : 'all');
  const [ticked, setTicked] = useState<ReadonlySet<string>>(new Set(existing?.operations ?? []));
  const [allowSend, setAllowSend] = useState(existing?.allowSend === true);
  const [submitting, setSubmitting] = useState(false);
  const [failure, setFailure] = useState<string | null>(null);
  const requestSeq = useRef(0);

  /** Loads the choices for the current target without clearing what is on screen. */
  const loadChoices = useCallback(async () => {
    if (!target) return;
    const seq = ++requestSeq.current;
    try {
      const result = await projectLinksClient.getChoices(target.connectionId, target.projectId);
      if (seq !== requestSeq.current) return;
      setChoices(result);
      setChoicesError(null);
    } catch (e) {
      if (seq !== requestSeq.current) return;
      setChoices(null);
      setChoicesError(describeLinkFailure(e, 'read the choices for this link'));
    }
    // The target's two ids are the only inputs.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [projectLinksClient, target?.connectionId, target?.projectId]);

  useEffect(() => {
    setChoices(null);
    setChoicesError(null);
    void loadChoices();
  }, [loadChoices]);

  const hasOps = (choices?.operations.length ?? 0) > 0;
  const needsLogin = choices?.needsLogin ?? true;
  /** Whether Next goes to step 2: only a new link with operations (a change already holds the current picks and can go there by choice). */
  const goesToData = hasOps && mode === 'create';
  const loginChosen = !needsLogin || loginId !== '';
  /** The one kind of login this connection accepts, exactly as the server offers it (`offeredKind`). */
  const kind = choices ? offeredKindFromCode(choices.offeredKind) : null;
  /** New login is possible when the server says so (permissions and connection type) for a connection type that has logins. */
  const canAdd = !!choices && LOGIN_TYPES.includes(choices.connectionTypeKey) && choices.canAddLogin && kind !== null;
  const logins = choices?.logins ?? [];
  const connectionLabel = choices?.connectionName ?? props.connection?.name ?? props.chooseConnections?.find((c) => c.connectionId === connId)?.name ?? 'the connection';
  const chosenLogin = logins.find((l) => l.assetId === loginId) ?? (justAdded && justAdded.assetId === loginId ? { name: justAdded.loginName } : null);

  /**
   * A login was created: keep its vault notice, select it, switch to "Use a Credential asset" and reload the choices.
   * @param result The created login (names, the vault entry name and the fields to store; never a value).
   */
  function createdLogin(result: AddedLogin) {
    setJustAdded(result);
    setLoginId(result.assetId);
    setLoginMode('asset');
    void loadChoices();
  }

  /**
   * Sends the request or the change.
   * @remarks Steps: build the body from the chosen login and data (a selected scope lists the ticked keys; an everything scope lists none); create posts the connection and project too, change puts to the link; on success hand the plain sentence to the caller; on a refusal show the server's sentence.
   */
  async function submit() {
    if (!target) return;
    setSubmitting(true);
    setFailure(null);
    const operations = dataScope === 'selected' ? [...ticked] : [];
    // The Send email permission is only part of a mailbox link's body (build-send-email-step); other connection types send the body they always did.
    const body = { credentialAssetId: needsLogin ? loginId : null, dataScope, operations, ...(choices?.connectionTypeKey === 'mailbox' ? { allowSend } : {}) };
    try {
      if (mode === 'create') {
        await projectLinksClient.request({ ...body, connectionId: target.connectionId, projectId: target.projectId });
        onSubmitted(`Sent for approval. ${projectName || 'The project'} can use ${connectionLabel} once a second person approves it.`);
      } else if (existing) {
        await projectLinksClient.change(existing.linkId, body);
        onSubmitted('The change was sent for approval. Until it is approved, runs keep using the current login and data.');
      }
    } catch (e) {
      setFailure(describeLinkFailure(e, mode === 'create' ? 'request this link' : 'request this change'));
    } finally {
      setSubmitting(false);
    }
  }

  /** Handles the primary button of step 1: go on to the data, or submit when there is nothing to pick. */
  function next() {
    if (goesToData) setStep('data');
    else void submit();
  }

  const title = mode === 'create' ? 'Link a project' : focus === 'data' ? 'Change data' : 'Change login';
  const dataInvalid = dataScope === 'selected' && ticked.size === 0;
  const subtitle = mode === 'create' ? `${projectName ? `${projectName} and ` : ''}${connectionLabel}` : `${projectName} and ${connectionLabel}`;

  return (
    <Dialog title={title} onClose={onClose} widthClass="max-w-2xl">
      <div className="flex flex-col gap-4" data-testid="link-dialog">
        {step === 'login' && (
          <>
            {mode === 'create' && (
              <div className="flex flex-col gap-3">
                {props.chooseConnections && (
                  <div>
                    <label className="field-label" htmlFor={`${idBase}-connection`}>
                      Connection
                    </label>
                    <select id={`${idBase}-connection`} className="field-input" value={connId} onChange={(e) => setConnId(e.target.value)}>
                      <option value="">Choose a connection</option>
                      {props.chooseConnections.map((c) => (
                        <option key={c.connectionId} value={c.connectionId}>
                          {`${c.name} (${connectionTypeWords(c.typeKey)})`}
                        </option>
                      ))}
                    </select>
                    {props.chooseConnections.length === 0 && <p className="mt-1 text-xs text-ink-muted">Every active connection is already linked to this project.</p>}
                  </div>
                )}
                {props.chooseProjects && (
                  <div>
                    <label className="field-label" htmlFor={`${idBase}-project`}>
                      Project
                    </label>
                    <select id={`${idBase}-project`} className="field-input" value={projKey} onChange={(e) => setProjKey(e.target.value)}>
                      <option value="">Choose a project</option>
                      {props.chooseProjects.map((p) => (
                        <option key={p.id} value={p.id}>
                          {p.name}
                        </option>
                      ))}
                      {props.allowOutside && <option value="none">{OUTSIDE_PROJECT_LABEL}</option>}
                    </select>
                    <p className="mt-1 text-xs text-ink-muted">Projects that are not linked yet are listed. Only a project admin can request a link; you are told here if you are not one.</p>
                  </div>
                )}
              </div>
            )}
            {mode === 'change' && <p className="text-sm text-ink-soft">{subtitle}</p>}

            {!target && <p className="text-sm text-ink-soft">{mode === 'create' ? 'Choose what to link first.' : ''}</p>}
            {target && choicesError && <Alert tone="warning">{choicesError}</Alert>}
            {target && !choices && !choicesError && <p className="text-sm text-ink-soft">Loading the choices…</p>}

            {choices && (
              <>
                <h3 className="font-display text-base font-semibold text-ink">How this project signs in</h3>
                {!needsLogin ? (
                  <p className="text-sm text-ink-soft" data-testid="no-login-needed">
                    This connection does not use a login, so there is nothing to choose here.
                  </p>
                ) : (
                  <fieldset className="flex flex-col gap-3">
                    <legend className="sr-only">How this project signs in</legend>
                    <div className="flex flex-col gap-2 rounded-md border border-line p-3">
                      <label className="flex items-center gap-2 text-sm font-medium text-ink">
                        <input type="radio" name={`${idBase}-mode`} checked={loginMode === 'asset'} onChange={() => setLoginMode('asset')} />
                        Use a Credential asset
                      </label>
                      {loginMode === 'asset' && (
                        <div className="flex flex-col gap-2 pl-6">
                          <label className="field-label" htmlFor={`${idBase}-login`}>
                            Credential asset
                          </label>
                          <select id={`${idBase}-login`} className="field-input" value={loginId} onChange={(e) => setLoginId(e.target.value)}>
                            <option value="">Choose a login</option>
                            {logins.map((l) => (
                              <option key={l.assetId} value={l.assetId}>
                                {`${l.name} (${l.scope === 'project' ? 'project asset' : 'shared asset'} · ${l.kindLabel})${l.isConnectionLogin ? ' · this connection\'s own login' : ''}`}
                              </option>
                            ))}
                            {justAdded && !logins.some((l) => l.assetId === justAdded.assetId) && <option value={justAdded.assetId}>{justAdded.loginName}</option>}
                          </select>
                          {loginId !== '' && justAdded?.assetId !== loginId && <VaultStatus key={loginId} assetId={loginId} />}
                          {logins.length === 0 && !justAdded && <p className="text-xs text-ink-muted">No logins fit this connection yet. Create a new one below.</p>}
                          <p className="text-xs text-ink-muted" data-testid="kind-line">
                            {kindLine(choices.offeredKindLabel, choices.connectionTypeKey)}
                          </p>
                        </div>
                      )}
                    </div>

                    <div className="flex flex-col gap-2 rounded-md border border-line p-3">
                      <label className={`flex items-center gap-2 text-sm font-medium ${canAdd ? 'text-ink' : 'text-disabled-ink'}`}>
                        <input
                          type="radio"
                          name={`${idBase}-mode`}
                          checked={loginMode === 'add'}
                          disabled={!canAdd}
                          aria-describedby={!canAdd ? `${idBase}-add-note` : undefined}
                          onChange={() => setLoginMode('add')}
                        />
                        New login
                      </label>
                      {!canAdd && (
                        <p id={`${idBase}-add-note`} className="pl-6 text-xs text-ink-muted" data-testid="add-login-note">
                          {addLoginReasonWords(choices.addLoginReason)}
                        </p>
                      )}
                      {canAdd && loginMode !== 'add' && (
                        <p className="pl-6 text-xs text-ink-muted">{`Creates a Credential asset${projectId ? ' in this project' : ''}. Your vault team stores the username and password in the vault; the platform never takes them.`}</p>
                      )}
                      {canAdd && loginMode === 'add' && kind && target && (
                        <div className="pl-6">
                          <NewLoginForm
                            connection={{ connectionId: target.connectionId }}
                            kind={kind}
                            defaultName={`${choices.connectionName} login`}
                            home={{ project: projectId ? { id: projectId, name: projectName || 'this project' } : null, allowShared: canShare }}
                            onCreated={createdLogin}
                          />
                        </div>
                      )}
                    </div>
                  </fieldset>
                )}
                {justAdded && <VaultEntryNotice created={justAdded} />}
                {choices.connectionTypeKey === 'mailbox' && (
                  <fieldset className="flex flex-col gap-2 rounded-md border border-line p-3" data-testid="link-permissions">
                    <legend className="px-1 text-sm font-semibold text-ink">This project may</legend>
                    <label className="flex items-center gap-2 text-sm text-ink">
                      <input type="checkbox" checked disabled aria-describedby={`${idBase}-perm-hint`} />
                      Read email
                    </label>
                    <label className="flex items-center gap-2 text-sm text-ink">
                      <input type="checkbox" checked={allowSend} aria-describedby={`${idBase}-perm-hint`} onChange={(e) => setAllowSend(e.target.checked)} />
                      Send email
                    </label>
                    <p id={`${idBase}-perm-hint`} className="text-xs text-ink-muted">
                      Same as picking tables for a database link: the project gets only what is ticked. Reading email is part of every mailbox link. Sending also needs the connection itself to be approved for sending, and is approved with the link.
                    </p>
                  </fieldset>
                )}
                {!hasOps && mode === 'create' && (
                  <p className="text-sm text-ink-soft" data-testid="no-data-step">
                    {NO_SEPARATE_DATA_LINE}
                  </p>
                )}
                {mode === 'change' && focus !== 'data' && hasOps && (
                  <p className="text-sm text-ink-soft" data-testid="keeps-data-note">
                    {existing?.dataScope === 'selected' ? 'The items this link allows stay as they are.' : 'The data this link can read stays as it is.'}
                  </p>
                )}

                <div className="rounded-md bg-section-head p-3 text-sm text-ink-soft" data-testid="what-next">
                  <p className="text-xs font-semibold uppercase tracking-wide text-ink-muted">What happens next</p>
                  <ul className="mt-1 flex list-disc flex-col gap-1 pl-5">
                    <li>A second person approves the link and the login it uses.</li>
                    <li>
                      {chosenLogin
                        ? `${projectName || 'The project'} workflows can then use ${connectionLabel}, signing in as ${chosenLogin.name}.`
                        : `${projectName || 'The project'} workflows can then use ${connectionLabel}.`}
                    </li>
                    {choices.connectionTypeKey === 'mailbox' && allowSend && <li>{`${projectName || 'The project'} workflows can also send email through ${connectionLabel}, using this project's own login.`}</li>}
                    <li>Other projects keep their own logins. Nothing changes for them.</li>
                    {mode === 'change' && <li>Until it is approved, runs keep using the current login and data.</li>}
                    <li>The same Credential asset can be linked to other connections too, for example one service account for a database and a mailbox.</li>
                  </ul>
                </div>
              </>
            )}
          </>
        )}

        {step === 'data' && choices && (
          <>
            <h3 className="font-display text-base font-semibold text-ink">{`Data it can read${subtitle ? ` · ${subtitle}` : ''}`}</h3>
            <fieldset className="flex flex-col gap-2">
              <legend className="sr-only">Which data</legend>
              <label className="flex items-center gap-2 text-sm font-medium text-ink">
                <input type="radio" name={`${idBase}-scope`} checked={dataScope === 'all'} onChange={() => setDataScope('all')} />
                {`Everything this connection offers (${choices.operations.length})`}
              </label>
              <label className="flex items-center gap-2 text-sm font-medium text-ink">
                <input type="radio" name={`${idBase}-scope`} checked={dataScope === 'selected'} onChange={() => setDataScope('selected')} />
                Only what I pick
              </label>
            </fieldset>
            {dataScope === 'selected' && (
              <div className="overflow-x-auto rounded-md border border-line bg-surface">
                <table className="data-table">
                  <caption className="sr-only">Items this project may use</caption>
                  <thead>
                    <tr>
                      <th scope="col">Allowed</th>
                      <th scope="col">Name</th>
                      <th scope="col">Kind</th>
                    </tr>
                  </thead>
                  <tbody>
                    {choices.operations.map((o) => (
                      <tr key={o.key}>
                        <td>
                          <input
                            type="checkbox"
                            aria-label={`Allow ${o.displayName}`}
                            checked={ticked.has(o.key)}
                            onChange={(e) => {
                              const nextSet = new Set(ticked);
                              if (e.target.checked) nextSet.add(o.key);
                              else nextSet.delete(o.key);
                              setTicked(nextSet);
                            }}
                          />
                        </td>
                        <td>{o.displayName}</td>
                        <td className="text-ink-soft">{o.kindLabel ?? o.kind}</td>
                      </tr>
                    ))}
                    {(choices.waitingOperations ?? []).map((w) => (
                      <tr key={`waiting-${w.key}`} data-testid={`waiting-${w.key}`} className="text-ink-muted">
                        <td>
                          <input type="checkbox" disabled checked={false} aria-label={`Allow ${w.displayName} (waiting for approval)`} />
                        </td>
                        <td>{`${w.displayName} (waiting for approval)`}</td>
                        <td>{w.kindLabel}</td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            )}
            {dataScope === 'selected' && dataInvalid && <p className="text-xs text-ink-muted">Tick at least one item, or choose everything.</p>}
            {choices.operations.some((o) => o.kindLabel === 'Query' || /query/i.test(o.kind)) && (
              <div className="rounded-md bg-section-head p-3 text-sm text-ink-soft" data-testid="in-a-workflow">
                <p className="text-xs font-semibold uppercase tracking-wide text-ink-muted">In a workflow</p>
                <p className="mt-1">A query you pick appears as a tool for a Run tool step. Its inputs are written @name; the step fills each one from a binding, for example {'{{item.VendorId}}'} inside a For Each.</p>
              </div>
            )}
            <p className="text-xs text-ink-muted" data-testid="later-note">
              Items added later are not given to this project until its link is changed.
            </p>
          </>
        )}

        {failure && (
          <p role="alert" className="text-sm text-danger" data-testid="link-failure">
            {failure}
          </p>
        )}

        <div className="flex justify-end gap-2 pt-1">
          <Button onClick={onClose}>Cancel</Button>
          {step === 'login' && mode === 'change' && focus !== 'data' && hasOps && <Button onClick={() => setStep('data')}>Also change the data</Button>}
          {step === 'data' && mode === 'create' && <Button onClick={() => setStep('login')}>Back</Button>}
          {step === 'data' && mode === 'change' && focus !== 'data' && <Button onClick={() => setStep('login')}>Back</Button>}
          {step === 'login' ? (
            <Button variant="primary" disabled={!choices || !loginChosen || submitting || (!goesToData && dataInvalid)} onClick={next}>
              {goesToData ? 'Next: data it can read' : submitting ? 'Sending...' : 'Submit for approval'}
            </Button>
          ) : (
            <Button variant="primary" disabled={!choices || dataInvalid || !loginChosen || submitting} onClick={() => void submit()}>
              {submitting ? 'Sending...' : 'Submit for approval'}
            </Button>
          )}
        </div>
      </div>
    </Dialog>
  );
}
