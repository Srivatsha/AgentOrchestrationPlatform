/**
 * File: LinkProjectDialog.test.tsx
 * Added 2026-11-26 (build-project-connections A8). Component tests of the Link a project flow with the link and login clients faked: both
 * login choices (a Credential asset, and New login), New login sending a name and a kind and never a value (revision 3: no username or password
 * field anywhere), the vault entry name with Copy and the fields, the vault status of the chosen login, the kind line, New login greyed out with its plain reason, step 2 in both
 * modes (everything, and only what I pick with a tick needed), step 2 skipped with its line when the connection has no operations,
 * Change login stopping after step 1, Change data starting at step 2, and a refusal shown in the server's words.
 */
import { fireEvent, screen, waitFor, within } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import { ApiError } from '@/shared/api/errors';
import { renderHub } from '@/shared/test/agentHubFixtures';
import { LINK_ASSET_AP, LINK_ASSET_SHARED, LINK_CONN, LINK_PROJECT_ME, fakeLinksClient, fakeLoginsForLinks, linkRow, mailboxChoices, sqlChoices } from '@/shared/test/projectLinksFixtures';
import { LinkProjectDialog, type LinkProjectDialogProps } from './LinkProjectDialog';

/** Mounts the dialog in create mode from a connection with one project to pick. */
function mount(over: Partial<LinkProjectDialogProps> = {}, links = fakeLinksClient(), logins = fakeLoginsForLinks()) {
  const onSubmitted = vi.fn();
  renderHub(
    <LinkProjectDialog mode="create" connection={LINK_CONN} chooseProjects={[LINK_PROJECT_ME]} onClose={vi.fn()} onSubmitted={onSubmitted} {...over} />,
    { clients: { projectLinksClient: links, credentialLoginsClient: logins } },
  );
  return { links, logins, onSubmitted };
}

/** Picks the project and waits for the choices. */
async function pickProject() {
  fireEvent.change(await screen.findByLabelText('Project'), { target: { value: LINK_PROJECT_ME.id } });
  await screen.findByTestId('kind-line');
}

describe('Link a project: step 1 (how this project signs in)', () => {
  it('offers the Credential asset choices with the kind line, and sends the chosen asset', async () => {
    const { links } = mount();
    await pickProject();
    expect(links.getChoices).toHaveBeenCalledWith(LINK_CONN.id, LINK_PROJECT_ME.id);
    expect(screen.getByTestId('kind-line')).toHaveTextContent('Only SQL login logins are offered, because this is a SQL Server connection. The asset points to the vault; nobody sees the password.');
    const options = Array.from(screen.getByLabelText('Credential asset').querySelectorAll('option')).map((o) => o.textContent);
    expect(options[1]).toContain('Finance shared reader (shared asset · SQL login)');
    expect(options[2]).toContain('AP service account (project asset · SQL login)');
    // Next is off until a login is chosen.
    expect(screen.getByRole('button', { name: 'Next: data it can read' })).toBeDisabled();
    fireEvent.change(screen.getByLabelText('Credential asset'), { target: { value: LINK_ASSET_SHARED } });
    expect(screen.getByTestId('what-next')).toHaveTextContent('Month-end Close workflows can then use ERP database, signing in as Finance shared reader.');
    expect(screen.getByRole('button', { name: 'Next: data it can read' })).toBeEnabled();
  });

  it('creates a new login with the project id and the kind only, shows the vault entry name with Copy and the fields, and selects the new login', async () => {
    const { logins } = mount();
    await pickProject();
    fireEvent.click(screen.getByLabelText('New login'));
    expect(screen.getByLabelText('Name')).toHaveValue('ERP database login');
    // No username field and no password field anywhere in the dialog.
    expect(screen.queryByLabelText('Username')).toBeNull();
    expect(screen.queryByLabelText('Password')).toBeNull();
    expect(document.querySelector('input[type="password"]')).toBeNull();
    // Kind is the one kind this connection accepts; Belongs to offers this project (and Shared for a manager).
    const kind = screen.getByLabelText('Kind') as HTMLSelectElement;
    expect(kind).toBeDisabled();
    expect(Array.from(kind.options).map((o) => o.textContent)).toEqual(['Username and password']);
    expect((screen.getByLabelText('Belongs to') as HTMLSelectElement).value).toBe('project');
    fireEvent.change(screen.getByLabelText('Name'), { target: { value: 'Close team reader' } });
    fireEvent.click(screen.getByRole('button', { name: 'Create login' }));
    await screen.findByTestId('vault-entry-notice');
    // The project path sends the connection id, the name, the kind and the project id: no value member, no connection name or type.
    expect(logins.add).toHaveBeenCalledWith({ connectionId: LINK_CONN.id, loginName: 'Close team reader', kind: 'UsernamePassword', projectId: LINK_PROJECT_ME.id });
    const sent = logins.add.mock.calls[0][0] as Record<string, unknown>;
    for (const key of ['username', 'password', 'connectionName', 'connectionType']) expect(sent).not.toHaveProperty(key);
    expect(screen.getByTestId('vault-entry-name')).toHaveTextContent('credentials/tenant-1/relational/close-team-reader');
    expect(screen.getByTestId('vault-fields')).toHaveTextContent('fields: username, password');
    expect(screen.getByRole('button', { name: 'Copy' })).toBeInTheDocument();
    expect(screen.getByTestId('vault-entry-notice')).toHaveTextContent('Store this login in your vault at');
    // The form is back on "Use a Credential asset" with the new login selected.
    expect((screen.getByLabelText('Credential asset') as HTMLSelectElement).value).toBe('d1111111-0000-0000-0000-000000000009');
  });

  it('Copy puts the vault entry name on the clipboard', async () => {
    const writeText = vi.fn().mockResolvedValue(undefined);
    Object.defineProperty(navigator, 'clipboard', { value: { writeText }, configurable: true });
    mount();
    await pickProject();
    fireEvent.click(screen.getByLabelText('New login'));
    fireEvent.click(screen.getByRole('button', { name: 'Create login' }));
    await screen.findByTestId('vault-entry-notice');
    fireEvent.click(screen.getByRole('button', { name: 'Copy' }));
    await waitFor(() => expect(writeText).toHaveBeenCalledWith('credentials/tenant-1/relational/close-team-reader'));
    expect(await screen.findByRole('button', { name: 'Copied' })).toBeInTheDocument();
  });

  it('shows the server sentence when creating is refused', async () => {
    const err = Object.assign(new ApiError('Conflict', 409, 'unknown', 'LOGIN_NAME_TAKEN'), { detail: 'A login with this name already exists here.' });
    mount({}, fakeLinksClient(), fakeLoginsForLinks({ add: vi.fn().mockRejectedValue(err) }));
    await pickProject();
    fireEvent.click(screen.getByLabelText('New login'));
    fireEvent.click(screen.getByRole('button', { name: 'Create login' }));
    expect(await screen.findByTestId('login-failure')).toHaveTextContent('A login with this name already exists here.');
  });

  it('shows the server detail for a LOGIN_INVALID on connectionId', async () => {
    const err = Object.assign(new ApiError('Bad Request', 400, 'unknown', 'LOGIN_INVALID'), { field: 'connectionId', detail: 'That connection was not found for this login.' });
    mount({}, fakeLinksClient(), fakeLoginsForLinks({ add: vi.fn().mockRejectedValue(err) }));
    await pickProject();
    fireEvent.click(screen.getByLabelText('New login'));
    fireEvent.click(screen.getByRole('button', { name: 'Create login' }));
    expect(await screen.findByTestId('login-failure')).toHaveTextContent('That connection was not found for this login.');
  });

  it('outside a project the login is shared: connection id and kind, no project id, Belongs to fixed to Shared', async () => {
    const { logins } = mount({ allowOutside: true });
    fireEvent.change(await screen.findByLabelText('Project'), { target: { value: 'none' } });
    await screen.findByTestId('kind-line');
    fireEvent.click(screen.getByLabelText('New login'));
    expect((screen.getByLabelText('Belongs to') as HTMLSelectElement).value).toBe('shared');
    expect(screen.getByLabelText('Belongs to')).toBeDisabled();
    fireEvent.click(screen.getByRole('button', { name: 'Create login' }));
    await screen.findByTestId('vault-entry-notice');
    const sent = logins.add.mock.calls[0][0] as Record<string, unknown>;
    expect(sent).toMatchObject({ connectionId: LINK_CONN.id, kind: 'UsernamePassword' });
    expect(sent).not.toHaveProperty('projectId');
  });

  it('offers the Microsoft 365 app kind for a Microsoft 365 mailbox, from the server offeredKind', async () => {
    const links = fakeLinksClient({ getChoices: vi.fn(async () => sqlChoices({ operations: [], connectionName: 'AP inbox', connectionTypeKey: 'mailbox', canAddLogin: true, addLoginReason: null, offeredKindLabel: 'Microsoft 365 app', offeredKind: 'Microsoft365App' })) });
    const { logins } = mount({}, links);
    await pickProject();
    expect(screen.getByLabelText('New login')).toBeEnabled();
    expect(screen.getByTestId('kind-line')).toHaveTextContent('Only Microsoft 365 app logins are offered');
    fireEvent.click(screen.getByLabelText('New login'));
    expect(Array.from((screen.getByLabelText('Kind') as HTMLSelectElement).options).map((o) => o.textContent)).toEqual(['Microsoft 365 app']);
    fireEvent.click(screen.getByRole('button', { name: 'Create login' }));
    await screen.findByTestId('vault-entry-notice');
    expect(logins.add.mock.calls[0][0]).toMatchObject({ kind: 'Microsoft365App' });
  });

  it('does not offer New login when the server says it cannot add one, whatever the old reason codes were', async () => {
    const links = fakeLinksClient({ getChoices: vi.fn(async () => sqlChoices({ operations: [], connectionTypeKey: 'mailbox', canAddLogin: false, addLoginReason: 'LOGIN_KIND_NOT_PASSWORD', offeredKind: 'Microsoft365App' })) });
    mount({}, links);
    await pickProject();
    expect(screen.getByLabelText('New login')).toBeDisabled();
  });

  it('greys out New login with the plain reason for a connection type that has no logins', async () => {
    const links = fakeLinksClient({ getChoices: vi.fn(async () => sqlChoices({ canAddLogin: false, addLoginReason: 'LOGIN_TYPE_NOT_SUPPORTED', connectionTypeKey: 'rest-api' })) });
    mount({}, links);
    await pickProject();
    expect(screen.getByLabelText('New login')).toBeDisabled();
    expect(screen.getByTestId('add-login-note')).toHaveTextContent('cannot be created here');
  });

  it('shows the vault status of the chosen login, and Check the vault now posts then reads', async () => {
    const get = vi.fn().mockResolvedValueOnce({ status: 'Done', result: 'Absent', checkedAt: 't', checkId: 'c' });
    const { logins } = mount({}, fakeLinksClient(), fakeLoginsForLinks({ getVaultCheck: get }));
    await pickProject();
    expect(logins.getVaultCheck).not.toHaveBeenCalled();
    fireEvent.change(screen.getByLabelText('Credential asset'), { target: { value: LINK_ASSET_SHARED } });
    expect(await screen.findByText('Not in the vault yet')).toBeInTheDocument();
    expect(logins.getVaultCheck).toHaveBeenCalledWith(LINK_ASSET_SHARED);
    fireEvent.click(screen.getByRole('button', { name: 'Check the vault now' }));
    await waitFor(() => expect(logins.requestVaultCheck).toHaveBeenCalledWith(LINK_ASSET_SHARED));
  });
});

describe('Link a project: step 2 (data it can read)', () => {
  /** Walks to step 2 with the shared login. */
  async function toStep2() {
    const view = mount();
    await pickProject();
    fireEvent.change(screen.getByLabelText('Credential asset'), { target: { value: LINK_ASSET_SHARED } });
    fireEvent.click(screen.getByRole('button', { name: 'Next: data it can read' }));
    await screen.findByText(/Data it can read/);
    return view;
  }

  it('submits "everything" with no operations', async () => {
    const { links, onSubmitted } = await toStep2();
    expect(screen.getByLabelText('Everything this connection offers (3)')).toBeChecked();
    fireEvent.click(screen.getByRole('button', { name: 'Submit for approval' }));
    await waitFor(() => expect(links.request).toHaveBeenCalledWith({ connectionId: LINK_CONN.id, projectId: LINK_PROJECT_ME.id, credentialAssetId: LINK_ASSET_SHARED, dataScope: 'all', operations: [] }));
    expect(onSubmitted).toHaveBeenCalledWith(expect.stringContaining('Sent for approval'));
  });

  it('needs a tick for "only what I pick" and sends the ticked keys, with the later-addition note', async () => {
    const { links } = await toStep2();
    expect(screen.getByTestId('later-note')).toHaveTextContent('not given to this project until its link is changed');
    fireEvent.click(screen.getByLabelText('Only what I pick'));
    expect(screen.getByRole('button', { name: 'Submit for approval' })).toBeDisabled();
    const table = screen.getByRole('table', { name: 'Items this project may use' });
    fireEvent.click(within(table).getByLabelText('Allow Read vendors'));
    fireEvent.click(within(table).getByLabelText('Allow Read open purchase orders'));
    fireEvent.click(screen.getByRole('button', { name: 'Submit for approval' }));
    await waitFor(() => expect(links.request).toHaveBeenCalledWith(expect.objectContaining({ dataScope: 'selected', operations: ['read.vendors', 'read.open_pos'] })));
  });

  it('goes back to step 1', async () => {
    await toStep2();
    fireEvent.click(screen.getByRole('button', { name: 'Back' }));
    expect(await screen.findByTestId('kind-line')).toBeInTheDocument();
  });

  it('is skipped for a connection with no operations, with its line, and submits straight from step 1', async () => {
    const links = fakeLinksClient({ getChoices: vi.fn(async () => mailboxChoices()) });
    const { onSubmitted } = mount({}, links);
    await pickProject();
    expect(screen.getByTestId('no-data-step')).toHaveTextContent('This connection has no separate data to pick; the project can use all of it.');
    fireEvent.change(screen.getByLabelText('Credential asset'), { target: { value: LINK_ASSET_SHARED } });
    fireEvent.click(screen.getByRole('button', { name: 'Submit for approval' }));
    await waitFor(() => expect(links.request).toHaveBeenCalledWith({ connectionId: LINK_CONN.id, projectId: LINK_PROJECT_ME.id, credentialAssetId: LINK_ASSET_SHARED, dataScope: 'all', operations: [], allowSend: false }));
    expect(onSubmitted).toHaveBeenCalled();
  });

  it('shows the server sentence and stays open when the request is refused', async () => {
    const links = fakeLinksClient({ request: vi.fn().mockRejectedValue(Object.assign(new ApiError('Conflict', 409, 'unknown', 'LINK_EXISTS'), { detail: 'This project is already linked to this connection.' })) });
    const { onSubmitted } = mount({}, links);
    await pickProject();
    fireEvent.change(screen.getByLabelText('Credential asset'), { target: { value: LINK_ASSET_SHARED } });
    fireEvent.click(screen.getByRole('button', { name: 'Next: data it can read' }));
    fireEvent.click(await screen.findByRole('button', { name: 'Submit for approval' }));
    expect(await screen.findByTestId('link-failure')).toHaveTextContent('This project is already linked to this connection.');
    expect(onSubmitted).not.toHaveBeenCalled();
  });
});

describe('Change login and Change data', () => {
  const existing = linkRow({ project: LINK_PROJECT_ME });

  it('Change login stops after step 1 and keeps the current data scope', async () => {
    const links = fakeLinksClient();
    const { onSubmitted } = mount({ mode: 'change', focus: 'login', project: LINK_PROJECT_ME, chooseProjects: undefined, existing }, links);
    await screen.findByTestId('kind-line');
    expect((screen.getByLabelText('Credential asset') as HTMLSelectElement).value).toBe(LINK_ASSET_AP);
    fireEvent.change(screen.getByLabelText('Credential asset'), { target: { value: LINK_ASSET_SHARED } });
    fireEvent.click(screen.getByRole('button', { name: 'Submit for approval' }));
    await waitFor(() => expect(links.change).toHaveBeenCalledWith(existing.linkId, { credentialAssetId: LINK_ASSET_SHARED, dataScope: 'all', operations: [] }));
    expect(onSubmitted).toHaveBeenCalledWith(expect.stringContaining('Until it is approved'));
  });

  it('Change data starts at step 2 and sends the same login', async () => {
    const links = fakeLinksClient();
    mount({ mode: 'change', focus: 'data', project: LINK_PROJECT_ME, chooseProjects: undefined, existing }, links);
    await screen.findByLabelText('Only what I pick');
    fireEvent.click(screen.getByLabelText('Only what I pick'));
    fireEvent.click(screen.getByLabelText('Allow Read invoices'));
    fireEvent.click(screen.getByRole('button', { name: 'Submit for approval' }));
    await waitFor(() => expect(links.change).toHaveBeenCalledWith(existing.linkId, { credentialAssetId: LINK_ASSET_AP, dataScope: 'selected', operations: ['read.invoices'] }));
  });
});

describe('Change keeps the current picks', () => {
  const selected = linkRow({ project: LINK_PROJECT_ME, dataScope: 'selected', operationCount: 2, operations: ['read.invoices', 'read.vendors'] });

  it('Change login on a Selected link sends the current keys without visiting step 2', async () => {
    const links = fakeLinksClient();
    mount({ mode: 'change', focus: 'login', project: LINK_PROJECT_ME, chooseProjects: undefined, existing: selected }, links);
    await screen.findByTestId('kind-line');
    expect(screen.getByTestId('keeps-data-note')).toHaveTextContent('stay as they are');
    fireEvent.change(screen.getByLabelText('Credential asset'), { target: { value: LINK_ASSET_SHARED } });
    fireEvent.click(screen.getByRole('button', { name: 'Submit for approval' }));
    await waitFor(() => expect(links.change).toHaveBeenCalledWith(selected.linkId, { credentialAssetId: LINK_ASSET_SHARED, dataScope: 'selected', operations: ['read.invoices', 'read.vendors'] }));
  });

  it('Change login can still go to step 2 by choice, with the current items ticked', async () => {
    mount({ mode: 'change', focus: 'login', project: LINK_PROJECT_ME, chooseProjects: undefined, existing: selected });
    await screen.findByTestId('kind-line');
    fireEvent.click(screen.getByRole('button', { name: 'Also change the data' }));
    expect(await screen.findByLabelText('Only what I pick')).toBeChecked();
    expect(screen.getByLabelText('Allow Read invoices')).toBeChecked();
    expect(screen.getByLabelText('Allow Read vendors')).toBeChecked();
    expect(screen.getByLabelText('Allow Read open purchase orders')).not.toBeChecked();
  });

  it('Change data preselects the approved keys and sends the edited set', async () => {
    const links = fakeLinksClient();
    mount({ mode: 'change', focus: 'data', project: LINK_PROJECT_ME, chooseProjects: undefined, existing: selected }, links);
    await screen.findByLabelText('Only what I pick');
    expect(screen.getByLabelText('Allow Read invoices')).toBeChecked();
    fireEvent.click(screen.getByLabelText('Allow Read open purchase orders'));
    fireEvent.click(screen.getByLabelText('Allow Read vendors'));
    fireEvent.click(screen.getByRole('button', { name: 'Submit for approval' }));
    await waitFor(() => expect(links.change).toHaveBeenCalledWith(selected.linkId, { credentialAssetId: LINK_ASSET_AP, dataScope: 'selected', operations: ['read.invoices', 'read.open_pos'] }));
  });
});

describe('Refusals with their own codes', () => {
  it('shows the plain detail of LOGIN_REPLACED_ON_CONNECTION on request', async () => {
    const detail = 'This connection no longer signs in with that login. Pick a different login.';
    const links = fakeLinksClient({ request: vi.fn().mockRejectedValue(Object.assign(new ApiError('Bad Request', 400, 'unknown', 'LOGIN_REPLACED_ON_CONNECTION'), { detail })) });
    const { onSubmitted } = mount({}, links);
    await pickProject();
    fireEvent.change(screen.getByLabelText('Credential asset'), { target: { value: LINK_ASSET_SHARED } });
    fireEvent.click(screen.getByRole('button', { name: 'Next: data it can read' }));
    fireEvent.click(await screen.findByRole('button', { name: 'Submit for approval' }));
    expect(await screen.findByTestId('link-failure')).toHaveTextContent(detail);
    expect(onSubmitted).not.toHaveBeenCalled();
  });
});

describe('Use a connection (project side)', () => {
  it('picks a connection from the linkable ones with the project fixed', async () => {
    const links = fakeLinksClient();
    mount(
      { connection: undefined, chooseProjects: undefined, project: LINK_PROJECT_ME, chooseConnections: [{ connectionId: LINK_CONN.id, name: LINK_CONN.name, typeKey: LINK_CONN.typeKey, target: null }] },
      links,
    );
    fireEvent.change(await screen.findByLabelText('Connection'), { target: { value: LINK_CONN.id } });
    await screen.findByTestId('kind-line');
    expect(links.getChoices).toHaveBeenCalledWith(LINK_CONN.id, LINK_PROJECT_ME.id);
  });
});
