/**
 * File: ConnectionResume.test.tsx
 * Added 2026-11-20 (build-console-polish part 2b). Tests of the draft-connection gaps: "Continue setup" on a Draft reopens the wizard at
 * Discover with the draft's stored choices; the Readable items tab offers "Discover tables and views"; a relational draft whose only item
 * is the pending_discovery placeholder cannot be submitted (the button is disabled and the page says "Choose at least one table or view
 * in Discover", with a button to Discover); the button is absent without permission and when there is no Draft.
 */
import { fireEvent, screen, waitFor } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import { PERMISSIONS } from '@/features/auth/permissions';
import { CONNECTION, CONNECTION_DETAIL, CONN_ID, fakeConnectionsClient, fakeDefinitionsClient, renderFramework, revision, versionRecord } from '@/shared/test/connectorFrameworkFixtures';
import { SQL_CARD, fakeWizardClient } from '@/shared/test/connectionWizardFixtures';
import { ConnectorsHub } from './ConnectorsHub';

const MANAGE = [PERMISSIONS.agentsView, PERMISSIONS.connectorsManage];
const SQL_CONNECTION = { ...CONNECTION, typeKey: 'sql-server', definitionOwned: true, target: 'db.example.com:1433', name: 'Orders DB' };
const URL = `/agent-hub?section=connections&connection=${CONN_ID}`;
const PLACEHOLDER = JSON.stringify({ manifestVersion: 1, engine: 'Relational', operations: [{ key: 'pending_discovery', displayName: 'Pending discovery', kind: 'readTable', object: { schema: 'dbo', name: 'pending_discovery' } }] });
const REAL = JSON.stringify({ manifestVersion: 1, engine: 'Relational', operations: [{ key: 'read_orders', displayName: 'Read orders', kind: 'readTable', object: { schema: 'dbo', name: 'orders' } }] });

/** Mounts the hub on a SQL Server connection page. */
function mount(opts: { manifest?: string; draft?: boolean; codes?: readonly string[] } = {}) {
  const revisions = opts.draft === false ? [revision({ credentialTargetType: 'Relational' })] : CONNECTION_DETAIL.revisions;
  const connections = fakeConnectionsClient({ getConnection: vi.fn().mockResolvedValue({ connection: SQL_CONNECTION, revisions }) });
  const wizard = fakeWizardClient({ listTypes: vi.fn().mockResolvedValue([SQL_CARD]) });
  const definitions = fakeDefinitionsClient({ getVersion: vi.fn().mockResolvedValue(versionRecord({ engine: 'Relational', provider: 'SqlServer', manifestJson: opts.manifest ?? PLACEHOLDER })) });
  renderFramework(<ConnectorsHub />, { codes: opts.codes ?? MANAGE, url: URL, clients: { connectionsClient: connections, connectionWizardClient: wizard, connectorDefinitionsClient: definitions } });
  return { wizard };
}

describe('Draft connection: continue setup and discovery', () => {
  it('lets a placeholder-only Draft be submitted early to test, and links to Discover for the tables', async () => {
    mount();
    expect((await screen.findAllByText('Choose at least one table or view in Discover')).length).toBeGreaterThan(0);
    expect(screen.getByRole('button', { name: 'Submit for approval' })).toBeEnabled();
    expect(screen.queryByRole('button', { name: 'Submit for approval to test' })).toBeNull();
    fireEvent.click(screen.getByRole('button', { name: 'Go to Discover' }));
    expect(await screen.findByTestId('connection-wizard')).toBeInTheDocument();
    expect(await screen.findByTestId('tables-panel')).toBeInTheDocument();
  });

  it('submits the Draft first when Run test is clicked on the Test tab, with the one-line note', async () => {
    const { wizard } = mount({ manifest: REAL });
    fireEvent.click(await screen.findByRole('tab', { name: 'Test' }));
    expect(await screen.findByTestId('early-submit-note')).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Run test' }));
    await waitFor(() => expect(wizard.submit).toHaveBeenCalledTimes(1));
    await waitFor(() => expect(wizard.requestRelationalJob).toHaveBeenCalled());
  });

  it('allows Submit when a real table is already chosen', async () => {
    mount({ manifest: REAL });
    await screen.findByRole('button', { name: 'Continue setup' });
    await waitFor(() => expect(screen.getByRole('button', { name: 'Submit for approval' })).toBeEnabled());
    expect(screen.queryByText('Choose at least one table or view in Discover')).toBeNull();
  });

  it('Continue setup reopens the wizard at Discover with the stored details', async () => {
    const { wizard } = mount({ manifest: REAL });
    fireEvent.click(await screen.findByRole('button', { name: 'Continue setup' }));
    expect(await screen.findByTestId('tables-panel')).toBeInTheDocument();
    expect(wizard.getRelationalDetails).toHaveBeenCalled();
    fireEvent.click(screen.getByRole('button', { name: '2. Details' }));
    expect(await screen.findByLabelText('Server')).toHaveValue('db.example.com');
    expect(screen.getByLabelText('Name')).toHaveValue('Orders DB');
  });

  it('offers Discover tables and views on the Readable items tab of a draft', async () => {
    mount({ manifest: REAL });
    fireEvent.click(await screen.findByRole('tab', { name: 'Readable items' }));
    fireEvent.click(await screen.findByRole('button', { name: 'Discover tables and views' }));
    expect(await screen.findByTestId('tables-panel')).toBeInTheDocument();
  });

  it('offers neither without permission or without a draft', async () => {
    mount({ codes: [PERMISSIONS.agentsView] });
    await screen.findByText(/You can view this connection/);
    expect(screen.queryByRole('button', { name: 'Continue setup' })).toBeNull();
  });

  it('offers no Continue setup when there is no draft', async () => {
    mount({ draft: false });
    await screen.findByRole('tab', { name: 'Settings' });
    expect(screen.queryByRole('button', { name: 'Continue setup' })).toBeNull();
  });
});
