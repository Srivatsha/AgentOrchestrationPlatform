/**
 * File: SqlServerConnectionDetail.test.tsx
 * Added 2026-11-19 (build-connection-wizard part B). Tests of a SQL Server connection's detail page: the Details tab shows the
 * server, database and cost-limit details of the Draft revision and saves them through the details API, shows them read-only
 * with the reason when the revision is frozen (Active) or the user cannot manage, and words a refusal; the Readable items tab
 * lists tables and views (schema.object and what each does); the Test tab runs the relational test job. The approval panel's
 * relational changes are tested in ApprovalPanel.relational.test.tsx.
 */
import { fireEvent, screen, waitFor, within } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import { ApiError } from '@/shared/api/errors';
import { PERMISSIONS } from '@/features/auth/permissions';
import { CONNECTION, CONNECTION_DETAIL, CONN_ID, fakeConnectionsClient, fakeDefinitionsClient, renderFramework, revision, versionRecord } from '@/shared/test/connectorFrameworkFixtures';
import { SQL_CARD, SQL_DETAILS, fakeWizardClient, relationalJob } from '@/shared/test/connectionWizardFixtures';
import { ConnectionDetail } from './ConnectionDetail';

const MANAGE = [PERMISSIONS.agentsView, PERMISSIONS.connectorsManage];
const SQL_CONNECTION = { ...CONNECTION, typeKey: 'sql-server', definitionOwned: true, target: 'db.example.com:1433', name: 'Orders DB' };
const SQL_MANIFEST = JSON.stringify({
  manifestVersion: 1,
  engine: 'Relational',
  operations: [
    { key: 'read_orders', displayName: 'Read orders', kind: 'readTable', object: { schema: 'dbo', name: 'orders' } },
    { key: 'read_v_open', displayName: 'Read v_open', kind: 'readTable', object: { schema: 'sales', name: 'v_open' } },
  ],
});

/** Mounts a SQL Server connection with a Draft (default) or only an Active revision. */
function mount(opts: { draft?: boolean; codes?: readonly string[]; url?: string; wizard?: ReturnType<typeof fakeWizardClient> } = {}) {
  const revisions = opts.draft === false ? [revision({ credentialTargetType: 'Relational' })] : CONNECTION_DETAIL.revisions;
  const connections = fakeConnectionsClient({ getConnection: vi.fn().mockResolvedValue({ connection: SQL_CONNECTION, revisions }) });
  const wizard = opts.wizard ?? fakeWizardClient({ listTypes: vi.fn().mockResolvedValue([SQL_CARD]) });
  const definitions = fakeDefinitionsClient({ getVersion: vi.fn().mockResolvedValue(versionRecord({ engine: 'Relational', provider: 'SqlServer', manifestJson: SQL_MANIFEST })) });
  renderFramework(<ConnectionDetail connectionId={CONN_ID} onBack={vi.fn()} pollMs={5} />, { codes: opts.codes ?? MANAGE, url: opts.url ?? '/agent-hub', clients: { connectionsClient: connections, connectionWizardClient: wizard, connectorDefinitionsClient: definitions } });
  return { wizard, connections };
}

describe('SQL Server connection Details tab', () => {
  it('shows the details of the Draft revision, editable, with no base URL form', async () => {
    const { wizard } = mount();
    const section = await screen.findByTestId('relational-details');
    expect(wizard.getRelationalDetails).toHaveBeenCalledWith(CONN_ID, CONNECTION_DETAIL.revisions[0].revisionId);
    expect(within(section).getByLabelText('Server')).toHaveValue('db.example.com');
    expect(within(section).getByLabelText('Server')).toBeEnabled();
    expect(within(section).getByLabelText('Port')).toHaveValue(1433);
    expect(within(section).queryByLabelText('Custom cost limit')).toBeNull();
    expect(screen.queryByLabelText('Base URL')).toBeNull();
    expect(within(section).queryByLabelText('Database login')).toBeNull();
  });

  it('saves changed details through the details API and keeps the cost limit only for Custom', async () => {
    const { wizard } = mount();
    const section = await screen.findByTestId('relational-details');
    const save = within(section).getByRole('button', { name: 'Save details' });
    expect(save).toBeDisabled();
    fireEvent.change(within(section).getByLabelText('Database'), { target: { value: 'orders2' } });
    fireEvent.change(within(section).getByLabelText('Query cost limit'), { target: { value: 'Custom' } });
    fireEvent.change(within(section).getByLabelText('Custom cost limit'), { target: { value: '500' } });
    fireEvent.click(save);
    await waitFor(() => expect(wizard.putRelationalDetails).toHaveBeenCalledWith(CONN_ID, { ...SQL_DETAILS, database: 'orders2', costGuardMode: 'Custom', costGuardLimit: 500 }));
    expect(await within(section).findByText(/Details saved/)).toBeInTheDocument();
  });

  it('warns that turning the cost limit off needs a second person', async () => {
    mount();
    const section = await screen.findByTestId('relational-details');
    fireEvent.change(within(section).getByLabelText('Query cost limit'), { target: { value: 'Off' } });
    expect(within(section).getByText('The query cost limit is off')).toBeInTheDocument();
  });

  it('words a frozen refusal from the server', async () => {
    const wizard = fakeWizardClient({ listTypes: vi.fn().mockResolvedValue([SQL_CARD]), putRelationalDetails: vi.fn().mockRejectedValue(new ApiError('Frozen', 409, 'already-resolved', 'DETAILS_FROZEN')) });
    mount({ wizard });
    const section = await screen.findByTestId('relational-details');
    fireEvent.change(within(section).getByLabelText('Database'), { target: { value: 'x' } });
    fireEvent.click(within(section).getByRole('button', { name: 'Save details' }));
    expect(await within(section).findByText(/frozen because the revision was submitted or approved/)).toBeInTheDocument();
  });

  it('is read-only with the reason when only an Active revision exists', async () => {
    mount({ draft: false });
    const section = await screen.findByTestId('relational-details');
    expect(within(section).getByText(/revision 1, which is Active. They are frozen/)).toBeInTheDocument();
    expect(within(section).getByLabelText('Server')).toBeDisabled();
    expect(within(section).getByLabelText('Database')).toBeDisabled();
    expect(within(section).queryByRole('button', { name: 'Save details' })).toBeNull();
  });

  it('is read-only without permission to manage connectors', async () => {
    mount({ codes: [PERMISSIONS.agentsView] });
    const section = await screen.findByTestId('relational-details');
    expect(within(section).getByText(/changing them needs permission to manage connectors/)).toBeInTheDocument();
    expect(within(section).getByLabelText('Server')).toBeDisabled();
    expect(within(section).queryByRole('button', { name: 'Save details' })).toBeNull();
  });
});

describe('SQL Server connection other tabs', () => {
  it('lists tables and views on the Data tab (the old items value opens it)', async () => {
    mount({ url: '/agent-hub?ctab=items' });
    const table = await screen.findByRole('table', { name: 'Data items' });
    expect(within(table).getByRole('columnheader', { name: 'Kind' })).toBeInTheDocument();
    expect(within(table).getByText('dbo.orders')).toBeInTheDocument();
    expect(within(table).getByText('sales.v_open')).toBeInTheDocument();
    expect(within(table).getByText('Table')).toBeInTheDocument();
    expect(within(table).getByText('View')).toBeInTheDocument();
    expect(within(table).queryByText('GET')).toBeNull();
    expect(screen.getByRole('tab', { name: 'Data (4)' })).toBeInTheDocument();
    expect(screen.queryByRole('tab', { name: 'Readable items' })).toBeNull();
  });

  it('runs the relational test on the Test tab', async () => {
    const { wizard } = mount({ url: '/agent-hub?ctab=test', wizard: fakeWizardClient({ listTypes: vi.fn().mockResolvedValue([SQL_CARD]), getRelationalJob: vi.fn().mockResolvedValue(relationalJob({ warningCodes: ['LOGIN_CAN_WRITE'] })) }) });
    fireEvent.click(await screen.findByRole('button', { name: 'Run test' }));
    await waitFor(() => expect(wizard.requestRelationalJob).toHaveBeenCalledWith(CONN_ID, 'test'));
    expect(await screen.findByText('This login can write data. Use a read-only login.')).toBeInTheDocument();
    expect(screen.queryByLabelText('Revision to test')).toBeNull();
  });
});
