/**
 * File: SqlServerRevision2.test.tsx
 * Added 2026-11-19 (build-connection-wizard part B, revision cycle 2). Tests of the Console side of the cycle-2 server changes:
 * Edit (new draft) on an Active SQL Server connection (the details and the login are saved through the wizard save, the page
 * reloads to show the Draft, an unbound login is warned about, a running test or discovery is worded, the action is hidden
 * without connectors.manage and when a Draft exists), the refused-login sentence per host decision (NotListed, NoAllowedHosts,
 * Listed, Unknown), the wizard's Details warning for a login with no allowed hosts (the server's own text), and Generate draft
 * tools over a SQL Server definition (operation keys come from the definition's tables and views).
 */
import { fireEvent, screen, waitFor, within } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import { ApiError } from '@/shared/api/errors';
import { PERMISSIONS } from '@/features/auth/permissions';
import type { CredentialScope } from '@/shared/api/IConnectionWizardClient';
import { CONNECTION, CONNECTION_DETAIL, CONN_ID, fakeConnectionsClient, fakeDefinitionsClient, renderFramework, revision, versionRecord } from '@/shared/test/connectorFrameworkFixtures';
import { SQL_CARD, SQL_DETAILS, fakeScopesClient, fakeWizardClient, relationalJob } from '@/shared/test/connectionWizardFixtures';
import { ConnectionDetail } from './ConnectionDetail';
import { ConnectionWizard } from './wizard/ConnectionWizard';
import { describeRelationalOutcome } from './wizard/relationalMessages';

const MANAGE = [PERMISSIONS.agentsView, PERMISSIONS.connectorsManage];
const SQL_CONNECTION = { ...CONNECTION, typeKey: 'sql-server', definitionOwned: true, target: 'db.example.com:1433', name: 'Orders DB', description: 'Orders' };
const SQL_MANIFEST = JSON.stringify({
  manifestVersion: 1,
  engine: 'Relational',
  operations: [
    { key: 'read_orders', displayName: 'Read orders', kind: 'readTable', object: { schema: 'dbo', name: 'orders' } },
    { key: 'read_v_open', displayName: 'Read v_open', kind: 'readTable', object: { schema: 'sales', name: 'v_open' } },
  ],
});
const BOUND: CredentialScope = { targetType: 'Relational', scopeName: 'orders-sql', isBound: true, warning: null, activeConnectionCount: 1, allowedHosts: [] };
const BOUND_2: CredentialScope = { targetType: 'Relational', scopeName: 'orders-sql-2', isBound: true, warning: null, activeConnectionCount: 0, allowedHosts: [] };
const UNBOUND: CredentialScope = {
  targetType: 'Relational',
  scopeName: 'new-sql',
  isBound: false,
  warning: 'No allowed hosts are set for login new-sql. A SQL login is never sent without them, whatever the purpose.',
  activeConnectionCount: 0,
  allowedHosts: [],
};
const ACTIVE = revision({ credentialTargetType: 'Relational', credentialScopeName: 'orders-sql' });

/** Mounts a SQL Server connection with an Active revision only (default) or with its Draft. */
function mount(opts: { draft?: boolean; codes?: readonly string[]; url?: string; wizard?: ReturnType<typeof fakeWizardClient>; scopes?: CredentialScope[] } = {}) {
  const revisions = opts.draft ? CONNECTION_DETAIL.revisions : [ACTIVE];
  const connections = fakeConnectionsClient({ getConnection: vi.fn().mockResolvedValue({ connection: SQL_CONNECTION, revisions }) });
  const wizard = opts.wizard ?? fakeWizardClient({ listTypes: vi.fn().mockResolvedValue([SQL_CARD]) });
  const definitions = fakeDefinitionsClient({ getVersion: vi.fn().mockResolvedValue(versionRecord({ engine: 'Relational', provider: 'SqlServer', manifestJson: SQL_MANIFEST })) });
  const scopes = fakeScopesClient({ list: vi.fn().mockResolvedValue(opts.scopes ?? [BOUND, BOUND_2, UNBOUND]) });
  renderFramework(<ConnectionDetail connectionId={CONN_ID} onBack={vi.fn()} pollMs={5} />, {
    codes: opts.codes ?? MANAGE,
    url: opts.url ?? '/agent-hub',
    clients: { connectionsClient: connections, connectionWizardClient: wizard, connectorDefinitionsClient: definitions, credentialScopesClient: scopes },
  });
  return { wizard, connections, scopes };
}

/** Opens the new-draft edit and returns the details section. */
async function startEdit() {
  const section = await screen.findByTestId('relational-details');
  fireEvent.click(within(section).getByRole('button', { name: 'Edit (new draft)' }));
  return section;
}

describe('Edit (new draft) on an Active SQL Server connection', () => {
  it('offers the action with a note that the live revision keeps running, and unlocks the details and the login', async () => {
    const { scopes } = mount();
    const section = await screen.findByTestId('relational-details');
    expect(within(section).getByText(/This revision is live/)).toBeInTheDocument();
    expect(within(section).getByLabelText('Server')).toBeDisabled();
    fireEvent.click(within(section).getByRole('button', { name: 'Edit (new draft)' }));
    expect(within(section).getByLabelText('Server')).toBeEnabled();
    expect(await within(section).findByLabelText('Database login')).toHaveValue('orders-sql');
    expect(scopes.list).toHaveBeenCalledWith('Relational');
    expect(within(section).getByRole('button', { name: 'Save as new draft' })).toBeDisabled();
  });

  it('saves the details and the changed login through the wizard save, then reloads the page', async () => {
    const { wizard, connections } = mount();
    const section = await startEdit();
    const login = await within(section).findByLabelText('Database login');
    await within(section).findByRole('option', { name: 'orders-sql-2' });
    fireEvent.change(login, { target: { value: 'orders-sql-2' } });
    fireEvent.change(within(section).getByLabelText('Database'), { target: { value: 'orders2' } });
    fireEvent.click(within(section).getByRole('button', { name: 'Save as new draft' }));
    await waitFor(() =>
      expect(wizard.update).toHaveBeenCalledWith(CONN_ID, {
        typeKey: 'sql-server',
        name: 'Orders DB',
        description: 'Orders',
        credentialTargetType: 'Relational',
        credentialScopeName: 'orders-sql-2',
        relational: { ...SQL_DETAILS, database: 'orders2' },
      }),
    );
    expect(wizard.putRelationalDetails).not.toHaveBeenCalled();
    await waitFor(() => expect(connections.getConnection.mock.calls.length).toBeGreaterThan(1));
    expect(await screen.findByText('A new draft was saved. The active revision is unchanged. Test the draft, then submit it for approval.')).toBeInTheDocument();
  });

  it('a login change alone is enough to save a new draft', async () => {
    const { wizard } = mount();
    const section = await startEdit();
    await within(section).findByRole('option', { name: 'orders-sql-2' });
    fireEvent.change(await within(section).findByLabelText('Database login'), { target: { value: 'orders-sql-2' } });
    fireEvent.click(within(section).getByRole('button', { name: 'Save as new draft' }));
    await waitFor(() => expect(wizard.update).toHaveBeenCalledWith(CONN_ID, expect.objectContaining({ credentialScopeName: 'orders-sql-2', relational: SQL_DETAILS })));
  });

  it('warns before saving when the chosen login has no allowed hosts, with the server text', async () => {
    mount();
    const section = await startEdit();
    await within(section).findByRole('option', { name: 'new-sql' });
    fireEvent.change(await within(section).findByLabelText('Database login'), { target: { value: 'new-sql' } });
    expect(within(section).getByText('No allowed hosts set for this login')).toBeInTheDocument();
    expect(within(section).getByText(/never sent without them/)).toBeInTheDocument();
  });

  it('words a refusal while a test or discovery is open and keeps the form', async () => {
    const wizard = fakeWizardClient({ listTypes: vi.fn().mockResolvedValue([SQL_CARD]), update: vi.fn().mockRejectedValue(new ApiError('Open', 409, 'already-resolved', 'JOB_OPEN')) });
    mount({ wizard });
    const section = await startEdit();
    fireEvent.change(within(section).getByLabelText('Database'), { target: { value: 'x' } });
    fireEvent.click(within(section).getByRole('button', { name: 'Save as new draft' }));
    expect(await within(section).findByText('Wait for the running test or discovery to finish, then save again.')).toBeInTheDocument();
    expect(within(section).getByRole('button', { name: 'Save as new draft' })).toBeEnabled();
  });

  it('words JOB_OPEN on a Draft details save too', async () => {
    const wizard = fakeWizardClient({ listTypes: vi.fn().mockResolvedValue([SQL_CARD]), putRelationalDetails: vi.fn().mockRejectedValue(new ApiError('Open', 409, 'already-resolved', 'JOB_OPEN')) });
    mount({ wizard, draft: true });
    const section = await screen.findByTestId('relational-details');
    fireEvent.change(within(section).getByLabelText('Database'), { target: { value: 'x' } });
    fireEvent.click(within(section).getByRole('button', { name: 'Save details' }));
    expect(await within(section).findByText('Wait for the running test or discovery to finish, then save again.')).toBeInTheDocument();
  });

  it('Cancel puts the saved values back and sends nothing', async () => {
    const { wizard } = mount();
    const section = await startEdit();
    fireEvent.change(within(section).getByLabelText('Database'), { target: { value: 'x' } });
    fireEvent.click(within(section).getByRole('button', { name: 'Cancel' }));
    expect(within(section).getByLabelText('Database')).toHaveValue('orders');
    expect(within(section).getByLabelText('Database')).toBeDisabled();
    expect(wizard.update).not.toHaveBeenCalled();
  });

  it('is not offered without connectors.manage or when a Draft already exists', async () => {
    mount({ codes: [PERMISSIONS.agentsView] });
    const section = await screen.findByTestId('relational-details');
    expect(within(section).queryByRole('button', { name: 'Edit (new draft)' })).toBeNull();
  });

  it('shows no Edit (new draft) when a Draft exists (the Draft is edited with Save details)', async () => {
    mount({ draft: true });
    const section = await screen.findByTestId('relational-details');
    expect(within(section).queryByRole('button', { name: 'Edit (new draft)' })).toBeNull();
    expect(within(section).getByRole('button', { name: 'Save details' })).toBeInTheDocument();
  });
});

describe('refused login wording per host decision', () => {
  const refused = (hostDecision?: string) => relationalJob({ status: 'Failed', outcomeCode: 'LOGIN_REFUSED', hostDecision });

  it('NotListed names the login and says to ask an Admin to allow the server', () => {
    const o = describeRelationalOutcome(refused('NotListed'), 'orders-sql');
    expect(o.message).toBe('This server is not on the allowed hosts for login orders-sql; ask an Admin to allow it.');
    expect(o.suggestAllowedHosts).toBe(true);
  });

  it('NoAllowedHosts says the login is never sent', () => {
    const o = describeRelationalOutcome(refused('NoAllowedHosts'), 'orders-sql');
    expect(o.message).toMatch(/No allowed hosts are set for login orders-sql, so it is never sent/);
    expect(o.suggestAllowedHosts).toBe(true);
  });

  it('Listed says the cause is elsewhere and offers no allowed-hosts link', () => {
    const o = describeRelationalOutcome(refused('Listed'), 'orders-sql');
    expect(o.message).toMatch(/is on the allowed hosts for login orders-sql, so the refusal has another cause/);
    expect(o.suggestAllowedHosts).toBe(false);
  });

  it.each([['Unknown'], [undefined]])('%s gives the generic sentence without the word usually', (d) => {
    const o = describeRelationalOutcome(refused(d), null);
    expect(o.message).toMatch(/did not hand the database login to the Runner/);
    expect(o.message).not.toMatch(/usually|usual/);
  });

  it('shows the NotListed sentence in the Test tab with the login from the working revision', async () => {
    const wizard = fakeWizardClient({ listTypes: vi.fn().mockResolvedValue([SQL_CARD]), getRelationalJob: vi.fn().mockResolvedValue(refused('NotListed')) });
    mount({ wizard, url: '/agent-hub?ctab=test', codes: [...MANAGE, PERMISSIONS.credentialsHostsManage] });
    fireEvent.click(await screen.findByRole('button', { name: 'Run test' }));
    expect(await screen.findByText('This server is not on the allowed hosts for login orders-sql; ask an Admin to allow it.')).toBeInTheDocument();
    expect(within(screen.getByTestId('allowed-hosts-hint')).getByRole('link', { name: /Open Allowed hosts/ })).toBeInTheDocument();
  });

  it('shows no allowed-hosts hint when the server is listed', async () => {
    const wizard = fakeWizardClient({ listTypes: vi.fn().mockResolvedValue([SQL_CARD]), getRelationalJob: vi.fn().mockResolvedValue(refused('Listed')) });
    mount({ wizard, url: '/agent-hub?ctab=test' });
    fireEvent.click(await screen.findByRole('button', { name: 'Run test' }));
    await screen.findByTestId('relational-outcome');
    expect(screen.queryByTestId('allowed-hosts-hint')).toBeNull();
  });
});

describe('Wizard Details step and a login with no allowed hosts', () => {
  it('warns with the server text for a SQL Server login that has no allowed hosts', async () => {
    const client = fakeWizardClient({ listTypes: vi.fn().mockResolvedValue([SQL_CARD]) });
    renderFramework(<ConnectionWizard onClose={vi.fn()} onOpenConnection={vi.fn()} pollMs={5} />, {
      codes: MANAGE,
      clients: { connectionWizardClient: client, credentialScopesClient: fakeScopesClient({ list: vi.fn().mockResolvedValue([BOUND, UNBOUND]) }) },
    });
    fireEvent.click(await screen.findByTestId('type-card-sql-server'));
    fireEvent.click(screen.getByRole('button', { name: 'Next' }));
    await screen.findByRole('option', { name: 'new-sql' });
    fireEvent.change(screen.getByLabelText('Database login'), { target: { value: 'new-sql' } });
    expect(screen.getByText('No allowed hosts set for this credential')).toBeInTheDocument();
    expect(screen.getByText(/never sent without them/)).toBeInTheDocument();
    expect(screen.queryByText(/Active connections still receive it/)).toBeNull();
    fireEvent.change(screen.getByLabelText('Database login'), { target: { value: 'orders-sql' } });
    expect(screen.queryByText('No allowed hosts set for this credential')).toBeNull();
  });
});

describe('Generate draft tools over a SQL Server connection', () => {
  it('lists tables and views and sends the operation keys from the definition', async () => {
    const { wizard } = mount({ url: '/agent-hub?ctab=tools', codes: [...MANAGE, PERMISSIONS.toolsManage] });
    expect(await screen.findByText('dbo.orders')).toBeInTheDocument();
    expect(screen.getByText('sales.v_open')).toBeInTheDocument();
    expect(screen.queryByText(/^GET/)).toBeNull();
    const button = screen.getByRole('button', { name: 'Generate draft tools' });
    await waitFor(() => expect(button).toBeEnabled());
    fireEvent.click(screen.getByLabelText(/sales\.v_open/));
    fireEvent.click(button);
    await waitFor(() => expect(wizard.generateDraftTools).toHaveBeenCalledWith(CONN_ID, { operationKeys: ['read_orders'] }));
    expect(await screen.findByText('1 draft tool created')).toBeInTheDocument();
  });
});
