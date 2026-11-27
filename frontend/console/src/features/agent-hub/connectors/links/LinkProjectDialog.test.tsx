/**
 * File: LinkProjectDialog.test.tsx
 * Added 2026-11-26 (build-project-connections A8). Component tests of the Link a project flow with the link and login clients faked: both
 * login choices (a Credential asset, and Add a new login), the add-login fields being cleared after the save with the new login selected
 * and the password sent only in the one request body, the kind line, Add a new login greyed out with its plain reason, step 2 in both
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

  it('adds a new login with the project id, clears every typed field, selects the new login and never keeps the password', async () => {
    const { logins } = mount();
    await pickProject();
    fireEvent.click(screen.getByLabelText('Add a new login'));
    expect(screen.getByLabelText('Login name')).toHaveValue('ERP database login');
    const password = screen.getByLabelText('Password') as HTMLInputElement;
    expect(password).toHaveAttribute('type', 'password');
    expect(password).toHaveAttribute('autocomplete', 'new-password');
    fireEvent.change(screen.getByLabelText('Login name'), { target: { value: 'Close team reader' } });
    fireEvent.change(screen.getByLabelText('Username'), { target: { value: 'svc-close' } });
    fireEvent.change(password, { target: { value: 'S3cret-value' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save login' }));
    await screen.findByTestId('login-saved');
    // The project path sends the connection id and projectId only: no connection name or type.
    expect(logins.add).toHaveBeenCalledWith({
      connectionId: LINK_CONN.id,
      loginName: 'Close team reader',
      username: 'svc-close',
      password: 'S3cret-value',
      projectId: LINK_PROJECT_ME.id,
    });
    const sent = logins.add.mock.calls[0][0] as Record<string, unknown>;
    expect(sent).not.toHaveProperty('connectionName');
    expect(sent).not.toHaveProperty('connectionType');
    expect(screen.getByTestId('login-saved')).toHaveTextContent('Login Close team reader saved to the vault. It is never shown again.');
    // The form is back on "Use a Credential asset" with the new login selected; no typed value remains anywhere in the document.
    const select = screen.getByLabelText('Credential asset') as HTMLSelectElement;
    expect(select.value).toBe('d1111111-0000-0000-0000-000000000009');
    expect(document.body.innerHTML).not.toContain('S3cret-value');
    expect(document.body.innerHTML).not.toContain('svc-close');
    fireEvent.click(screen.getByLabelText('Add a new login'));
    expect((screen.getByLabelText('Password') as HTMLInputElement).value).toBe('');
    expect((screen.getByLabelText('Username') as HTMLInputElement).value).toBe('');
  });

  it('clears the password and says why when adding is refused', async () => {
    const logins = fakeLoginsForLinks({ add: vi.fn().mockRejectedValue(new ApiError('Conflict', 409, 'unknown', 'LOGIN_NAME_TAKEN')) });
    mount({}, fakeLinksClient(), logins);
    await pickProject();
    fireEvent.click(screen.getByLabelText('Add a new login'));
    fireEvent.change(screen.getByLabelText('Username'), { target: { value: 'u' } });
    fireEvent.change(screen.getByLabelText('Password'), { target: { value: 'p' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save login' }));
    expect(await screen.findByTestId('login-failure')).toHaveTextContent('A login with this name already exists');
    expect((screen.getByLabelText('Password') as HTMLInputElement).value).toBe('');
  });

  it('shows the server detail for a LOGIN_INVALID on connectionId', async () => {
    const err = Object.assign(new ApiError('Bad Request', 400, 'unknown', 'LOGIN_INVALID'), { field: 'connectionId', detail: 'That connection was not found for this login.' });
    mount({}, fakeLinksClient(), fakeLoginsForLinks({ add: vi.fn().mockRejectedValue(err) }));
    await pickProject();
    fireEvent.click(screen.getByLabelText('Add a new login'));
    fireEvent.change(screen.getByLabelText('Username'), { target: { value: 'u' } });
    fireEvent.change(screen.getByLabelText('Password'), { target: { value: 'p' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save login' }));
    expect(await screen.findByTestId('login-failure')).toHaveTextContent('That connection was not found for this login.');
    expect((screen.getByLabelText('Password') as HTMLInputElement).value).toBe('');
  });

  it('outside a project (a shared login) still sends the connection type and name, with no connection id', async () => {
    const { logins } = mount({ allowOutside: true });
    fireEvent.change(await screen.findByLabelText('Project'), { target: { value: 'none' } });
    await screen.findByTestId('kind-line');
    fireEvent.click(screen.getByLabelText('Add a new login'));
    fireEvent.change(screen.getByLabelText('Username'), { target: { value: 'svc-x' } });
    fireEvent.change(screen.getByLabelText('Password'), { target: { value: 'pw-x' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save login' }));
    await screen.findByTestId('login-saved');
    const sent = logins.add.mock.calls[0][0] as Record<string, unknown>;
    expect(sent).toMatchObject({ connectionType: 'sql-server', connectionName: 'ERP database' });
    expect(sent).not.toHaveProperty('connectionId');
    expect(sent).not.toHaveProperty('projectId');
  });

  it('greys out Add a new login with the plain reason when the server says it cannot be added', async () => {
    const links = fakeLinksClient({ getChoices: vi.fn(async () => sqlChoices({ canAddLogin: false, addLoginReason: 'LOGIN_KIND_NOT_PASSWORD', offeredKindLabel: 'Microsoft 365 app' })) });
    mount({}, links);
    await pickProject();
    expect(screen.getByLabelText('Add a new login')).toBeDisabled();
    expect(screen.getByTestId('add-login-note')).toHaveTextContent('does not sign in with a username and password');
    expect(screen.getByTestId('kind-line')).toHaveTextContent('Only Microsoft 365 app logins are offered');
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
    expect(screen.getByTestId('later-note')).toHaveTextContent('not given to this project automatically');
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
    await waitFor(() => expect(links.request).toHaveBeenCalledWith({ connectionId: LINK_CONN.id, projectId: LINK_PROJECT_ME.id, credentialAssetId: LINK_ASSET_SHARED, dataScope: 'all', operations: [] }));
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
