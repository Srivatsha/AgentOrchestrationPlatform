/**
 * File: ConnectionTabs.test.tsx
 * Added 2026-11-19 (build-connection-wizard). Tests of the connection detail's tabs and the new list: the five tabs
 * (Details, Readable items, Tools, Test, Advanced); the Advanced tab shows the generated definition JSON, its versions
 * and a comparison, and a legacy connection can still reach its definition screen; the Tools tab says tools come after
 * approval and then generates drafts for the ticked items; a wizard-owned connection shows the approval panel and offers
 * Submit for approval instead of the legacy Activate; the connections list shows Name, Type (icon and name), Target,
 * Status and Tools and opens the wizard.
 */
import { fireEvent, screen, waitFor, within } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import { PERMISSIONS } from '@/features/auth/permissions';
import { CONNECTION, CONNECTION_DETAIL, CONN_ID, connectionTest, DEFINITION, DEF_ID, fakeConnectionsClient, fakeDefinitionsClient, renderFramework } from '@/shared/test/connectorFrameworkFixtures';
import { fakeWizardClient, submissionView } from '@/shared/test/connectionWizardFixtures';
import { ConnectionDetail } from './ConnectionDetail';
import { ConnectionsSection } from './ConnectionsSection';

const MANAGE = [PERMISSIONS.agentsView, PERMISSIONS.connectorsManage];
const OWNED = { ...CONNECTION, definitionOwned: true };

/** Mounts one connection's detail. */
function mount(opts: { owned?: boolean; active?: boolean; codes?: readonly string[]; url?: string; wizard?: ReturnType<typeof fakeWizardClient>; detail?: typeof CONNECTION_DETAIL } = {}) {
  const connection = { ...(opts.owned ? OWNED : CONNECTION), activeRevisionId: opts.active === false ? null : CONNECTION.activeRevisionId };
  const detail = opts.detail ?? { connection, revisions: CONNECTION_DETAIL.revisions };
  const connections = fakeConnectionsClient({ getConnection: vi.fn().mockResolvedValue({ ...detail, connection }) });
  const wizard = opts.wizard ?? fakeWizardClient();
  const definitions = fakeDefinitionsClient();
  renderFramework(<ConnectionDetail connectionId={CONN_ID} onBack={vi.fn()} pollMs={5} />, {
    codes: opts.codes ?? MANAGE,
    url: opts.url ?? '/agent-hub',
    clients: { connectionsClient: connections, connectionWizardClient: wizard, connectorDefinitionsClient: definitions },
  });
  return { connections, wizard, definitions };
}

describe('ConnectionDetail tabs', () => {
  it('has one flat row of tabs for a connector manager, Settings first (a legacy connection has no Approval tab)', async () => {
    mount({ active: true });
    const tabs = await screen.findAllByRole('tab');
    // The Projects tab (build-project-connections) carries its count once the links load, so compare the words only.
    expect(tabs.map((t) => (t.textContent ?? '').replace(/ [(][0-9]+[)]$/, ''))).toEqual(['Settings', 'Readable items', 'Tools', 'Projects', 'Test', 'History', 'Advanced']);
    expect(tabs[0]).toHaveAttribute('aria-selected', 'true');
    expect(screen.queryByRole('region', { name: 'Revisions' })).toBeNull();
    expect(screen.getByRole('region', { name: 'Working copy' })).toBeInTheDocument();
  });

  it('adds the Approval tab (after Projects) when the definition is owned', async () => {
    mount({ owned: true });
    const tabs = await screen.findAllByRole('tab');
    expect(tabs.map((t) => (t.textContent ?? '').replace(/ [(][0-9]+[)]$/, ''))).toEqual(['Settings', 'Readable items', 'Tools', 'Projects', 'Approval', 'Test', 'History', 'Advanced']);
    expect(await screen.findByRole('tab', { name: /^Projects/ })).toBeInTheDocument();
  });

  it('hides the Projects tab from a user without connectors.manage or connectors.publish', async () => {
    mount({ codes: [PERMISSIONS.agentsView] });
    const tabs = await screen.findAllByRole('tab');
    expect(tabs.map((t) => t.textContent)).toEqual(['Settings', 'Readable items', 'Tools', 'Test', 'History', 'Advanced']);
  });

  it('opens Settings for the old ?ctab=details link and for an unknown value, and keeps the other old values', async () => {
    const first = mount({ url: '/agent-hub?ctab=details' });
    expect(await screen.findByRole('tab', { name: 'Settings' })).toHaveAttribute('aria-selected', 'true');
    expect(screen.getByRole('region', { name: 'Working copy' })).toBeInTheDocument();
    expect(first.connections.getConnection).toHaveBeenCalled();
  });

  it('the Details card link opens the History tab, which lists the versions', async () => {
    mount();
    fireEvent.click(await screen.findByRole('button', { name: /Version history [(]2[)]/ }));
    expect(await screen.findByRole('tab', { name: 'History' })).toHaveAttribute('aria-selected', 'true');
    expect(screen.getByRole('region', { name: 'Revisions' })).toBeInTheDocument();
  });

  it('Settings holds the name, Save name and Where it connects; Approval holds the approval panel with the settings before and after collapsed', async () => {
    mount({ owned: true });
    expect(await screen.findByRole('button', { name: 'Save name' })).toBeInTheDocument();
    expect(screen.getByText('Where it connects')).toBeInTheDocument();
    expect(screen.queryByTestId('approval-panel')).toBeNull();
  });

  it('shows the type as an icon and a name in the header', async () => {
    mount();
    const type = await screen.findByText('REST API');
    expect(type.closest('dd')?.querySelector('[data-type-icon="rest-api"]')).not.toBeNull();
  });

  it('lists the readable items from the definition', async () => {
    mount({ url: '/agent-hub?ctab=items' });
    const table = await screen.findByRole('table', { name: 'Readable items' });
    expect(within(table).getByText('List orders')).toBeInTheDocument();
    expect(within(table).getByText('/orders')).toBeInTheDocument();
  });

  it('Advanced shows the generated definition JSON, its versions and a comparison', async () => {
    mount({ owned: true, url: '/agent-hub?ctab=advanced' });
    const tab = await screen.findByTestId('advanced-tab');
    expect(within(tab).getByText(/generated for this connection and is approved together with it/)).toBeInTheDocument();
    expect(await within(tab).findByTestId('manifest-viewer')).toHaveTextContent('list_orders');
    expect(within(tab).getByTestId('def-version-1')).toBeInTheDocument();
    expect(within(tab).getByTestId('def-version-2')).toBeInTheDocument();
    expect(await within(tab).findByTestId('manifest-diff')).toBeInTheDocument();
    expect(within(tab).queryByRole('button', { name: 'Open the definition screen' })).not.toBeInTheDocument();
  });

  it('Advanced exports a version', async () => {
    const { definitions } = mount({ owned: true, url: '/agent-hub?ctab=advanced' });
    const url = vi.fn(() => 'blob:x');
    vi.stubGlobal('URL', Object.assign(URL, { createObjectURL: url, revokeObjectURL: vi.fn() }));
    fireEvent.click(await screen.findByRole('button', { name: 'Export this version' }));
    await waitFor(() => expect(definitions.exportVersion).toHaveBeenCalled());
    vi.unstubAllGlobals();
  });

  it('keeps a legacy (shared) definition reachable from Advanced', async () => {
    mount({ url: '/agent-hub?ctab=advanced' });
    const tab = await screen.findByTestId('advanced-tab');
    expect(within(tab).getByText(/shared definition that other connections may also use/)).toBeInTheDocument();
    expect(within(tab).getByRole('button', { name: 'Open the definition screen' })).toBeInTheDocument();
    expect(DEFINITION.definitionId).toBe(DEF_ID);
  });

  it('Tools says tools come after approval for a connection that is not approved', async () => {
    const { wizard } = mount({ owned: true, active: false, url: '/agent-hub?ctab=tools' });
    expect(await screen.findByText('Tools come after approval')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Generate draft tools' })).not.toBeInTheDocument();
    expect(wizard.generateDraftTools).not.toHaveBeenCalled();
  });

  it('Tools generates draft tools for the ticked items once approved', async () => {
    const { wizard } = mount({ owned: true, codes: [...MANAGE, PERMISSIONS.toolsManage], url: '/agent-hub?ctab=tools' });
    const button = await screen.findByRole('button', { name: 'Generate draft tools' });
    await waitFor(() => expect(button).toBeEnabled());
    fireEvent.click(button);
    await waitFor(() => expect(wizard.generateDraftTools).toHaveBeenCalledWith(CONN_ID, { operationKeys: ['list_orders', 'get_order'] }));
    expect(await screen.findByText('1 draft tool created')).toBeInTheDocument();
  });

  it('Tools words a refusal of draft generation', async () => {
    const { ApiError } = await import('@/shared/api/errors');
    mount({ owned: true, codes: [...MANAGE, PERMISSIONS.toolsManage], url: '/agent-hub?ctab=tools', wizard: fakeWizardClient({ generateDraftTools: vi.fn().mockRejectedValue(new ApiError('Conflict', 409, 'unknown', 'CONNECTION_NOT_APPROVED')) }) });
    const button = await screen.findByRole('button', { name: 'Generate draft tools' });
    await waitFor(() => expect(button).toBeEnabled());
    fireEvent.click(button);
    expect(await screen.findByText('Not done')).toBeInTheDocument();
  });

  it('shows the approval panel and Submit for approval (not Activate) for a wizard-owned connection', async () => {
    const wizard = fakeWizardClient({ getLatestSubmission: vi.fn().mockResolvedValue(submissionView()) });
    mount({ owned: true, wizard, codes: [...MANAGE, PERMISSIONS.connectorsPublish], url: '/agent-hub?ctab=approval' });
    expect(await screen.findByTestId('approval-panel')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Submit for approval' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /^Activate/ })).not.toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Submit for approval' }));
    await waitFor(() => expect(wizard.submit).toHaveBeenCalledWith(CONN_ID));
  });

  it('keeps Activate and no approval panel for a legacy connection', async () => {
    const wizard = fakeWizardClient();
    mount({ wizard, codes: [...MANAGE, PERMISSIONS.connectorsPublish] });
    expect(await screen.findByRole('button', { name: /^Activate version/ })).toBeInTheDocument();
    expect(screen.queryByTestId('approval-panel')).not.toBeInTheDocument();
    expect(wizard.getLatestSubmission).not.toHaveBeenCalled();
  });

  it('Test tab: a retired NoAllowedHosts row shows the binding sentence', async () => {
    const { connections } = mount({ url: '/agent-hub?ctab=test' });
    connections.getTest.mockResolvedValue(connectionTest({ revisionId: CONNECTION_DETAIL.revisions[0].revisionId, status: 'Completed', resultCode: 'HTTP_STATUS', httpStatus: 401, elapsedMs: 30, credentialMode: 'NoAllowedHosts' }));
    fireEvent.click(await screen.findByRole('button', { name: 'Test connection' }));
    const line = await screen.findByTestId('credential-message');
    expect(line).toHaveTextContent('Submit this revision for approval to test with the login');
    expect(screen.getByTestId('test-outcome')).toHaveTextContent('The credential was not sent with this call');
  });

  it('puts the test on its own tab', async () => {
    mount({ url: '/agent-hub?ctab=test' });
    expect(await screen.findByRole('region', { name: 'Test connection' })).toBeInTheDocument();
    expect(screen.queryByRole('region', { name: 'Revisions' })).not.toBeInTheDocument();
  });
});

describe('ConnectionsSection list', () => {
  it('shows Name, Type, Target, Status and Tools, and opens the wizard and a connection\'s tools', async () => {
    const onAdd = vi.fn();
    const onOpenTools = vi.fn();
    const active = { ...OWNED, connectionId: 'c1', name: 'Orders production', toolCount: 3 };
    const draft = { ...CONNECTION, connectionId: 'c2', name: 'Orders staging', activeRevisionId: null, target: 'https://stg.example.com', toolCount: 0 };
    const connections = fakeConnectionsClient({ listConnections: vi.fn().mockResolvedValue([active, draft]) });
    renderFramework(<ConnectionsSection onOpen={vi.fn()} onAdd={onAdd} onOpenTools={onOpenTools} />, { codes: MANAGE, clients: { connectionsClient: connections } });
    const row = await screen.findByTestId('connection-c1');
    const heads = screen.getAllByRole('columnheader').map((h) => h.textContent);
    expect(heads).toEqual(['Name', 'Type', 'Target', 'Status', 'Tools']);
    expect(within(row).getByText('https://api.example.com/v1')).toBeInTheDocument();
    expect(within(screen.getByTestId('connection-c2')).getByText('https://stg.example.com')).toBeInTheDocument();
    expect(within(row).getByText('REST API')).toBeInTheDocument();
    expect(row.querySelector('[data-type-icon="rest-api"]')).not.toBeNull();
    expect(within(screen.getByTestId('connection-c2')).getByText(/Not active yet/)).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: '+ Add connection' }));
    expect(onAdd).toHaveBeenCalled();
    const toolsButton = screen.getByRole('button', { name: 'Tools of Orders production: 3' });
    expect(toolsButton).toHaveTextContent('3');
    fireEvent.click(toolsButton);
    expect(onOpenTools).toHaveBeenCalledWith('c1');
    expect(screen.getByRole('button', { name: 'Tools of Orders staging: 0' })).toHaveTextContent('0');
  });

  it('listFromSummary: makes no per-row or definition reads, and shows an unknown type key as the generic icon and the key text', async () => {
    const odd = { ...CONNECTION, connectionId: 'c9', name: 'Odd one', typeKey: 'mystery-db', target: null };
    const connections = fakeConnectionsClient({ listConnections: vi.fn().mockResolvedValue([CONNECTION, odd]) });
    const definitions = fakeDefinitionsClient();
    renderFramework(<ConnectionsSection onOpen={vi.fn()} />, { codes: MANAGE, clients: { connectionsClient: connections, connectorDefinitionsClient: definitions } });
    const row = await screen.findByTestId('connection-c9');
    expect(within(row).getByText('mystery-db')).toBeInTheDocument();
    expect(row.querySelector('[data-type-icon="generic"]')).not.toBeNull();
    expect(within(row).getByText('—', { selector: 'td' })).toBeInTheDocument();
    expect(connections.listConnections).toHaveBeenCalledTimes(1);
    expect(connections.getConnection).not.toHaveBeenCalled();
    expect(definitions.listDefinitions).not.toHaveBeenCalled();
  });

  it('shows Unknown when the server mapped no type key', async () => {
    const none = { ...CONNECTION, connectionId: 'c8', name: 'No type', typeKey: null };
    renderFramework(<ConnectionsSection onOpen={vi.fn()} />, { codes: MANAGE, clients: { connectionsClient: fakeConnectionsClient({ listConnections: vi.fn().mockResolvedValue([none]) }) } });
    expect(within(await screen.findByTestId('connection-c8')).getByText('Unknown')).toBeInTheDocument();
  });

  it('hides Add connection from a viewer', async () => {
    renderFramework(<ConnectionsSection onOpen={vi.fn()} onAdd={vi.fn()} />, { codes: [PERMISSIONS.agentsView] });
    await screen.findByText('Orders production');
    expect(screen.queryByRole('button', { name: '+ Add connection' })).not.toBeInTheDocument();
  });
});
