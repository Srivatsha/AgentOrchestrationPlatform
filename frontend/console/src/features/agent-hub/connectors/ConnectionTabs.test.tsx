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
import { CONNECTION, CONNECTION_DETAIL, CONN_ID, DEFINITION, DEF_ID, fakeConnectionsClient, fakeDefinitionsClient, renderFramework, revision } from '@/shared/test/connectorFrameworkFixtures';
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
  it('has the five tabs, Details first', async () => {
    mount();
    const tabs = await screen.findAllByRole('tab');
    expect(tabs.map((t) => t.textContent)).toEqual(['Details', 'Readable items', 'Tools', 'Test', 'Advanced']);
    expect(tabs[0]).toHaveAttribute('aria-selected', 'true');
    expect(await screen.findByRole('region', { name: 'Revisions' })).toBeInTheDocument();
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
    mount({ owned: true, wizard, codes: [...MANAGE, PERMISSIONS.connectorsPublish] });
    expect(await screen.findByTestId('approval-panel')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Submit for approval' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /^Activate/ })).not.toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Submit for approval' }));
    await waitFor(() => expect(wizard.submit).toHaveBeenCalledWith(CONN_ID));
  });

  it('keeps Activate and no approval panel for a legacy connection', async () => {
    const wizard = fakeWizardClient();
    mount({ wizard, codes: [...MANAGE, PERMISSIONS.connectorsPublish] });
    expect(await screen.findByRole('button', { name: /^Activate revision/ })).toBeInTheDocument();
    expect(screen.queryByTestId('approval-panel')).not.toBeInTheDocument();
    expect(wizard.getLatestSubmission).not.toHaveBeenCalled();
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
    const active = { ...OWNED, connectionId: 'c1', name: 'Orders production' };
    const draft = { ...CONNECTION, connectionId: 'c2', name: 'Orders staging', activeRevisionId: null };
    const connections = fakeConnectionsClient({
      listConnections: vi.fn().mockResolvedValue([active, draft]),
      getConnection: vi.fn().mockImplementation(async (id: string) => ({ connection: id === 'c1' ? active : draft, revisions: [revision({ baseUrl: id === 'c1' ? 'https://api.example.com/v1' : 'https://stg.example.com' })] })),
    });
    renderFramework(<ConnectionsSection onOpen={vi.fn()} onAdd={onAdd} onOpenTools={onOpenTools} />, { codes: MANAGE, clients: { connectionsClient: connections } });
    const row = await screen.findByTestId('connection-c1');
    const heads = screen.getAllByRole('columnheader').map((h) => h.textContent);
    expect(heads).toEqual(['Name', 'Type', 'Target', 'Status', 'Tools']);
    await waitFor(() => expect(within(row).getByText('https://api.example.com/v1')).toBeInTheDocument());
    expect(within(row).getByText('REST API')).toBeInTheDocument();
    expect(row.querySelector('[data-type-icon="rest-api"]')).not.toBeNull();
    expect(within(screen.getByTestId('connection-c2')).getByText(/Not active yet/)).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: '+ Add connection' }));
    expect(onAdd).toHaveBeenCalled();
    fireEvent.click(screen.getByRole('button', { name: 'Tools of Orders production' }));
    expect(onOpenTools).toHaveBeenCalledWith('c1');
  });

  it('hides Add connection from a viewer', async () => {
    renderFramework(<ConnectionsSection onOpen={vi.fn()} onAdd={vi.fn()} />, { codes: [PERMISSIONS.agentsView] });
    await screen.findByText('Orders production');
    expect(screen.queryByRole('button', { name: '+ Add connection' })).not.toBeInTheDocument();
  });
});
