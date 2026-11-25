/**
 * File: ConnectionDetail.page.test.tsx
 * Added 2026-11-20 (build-console-polish part 2a). The connection page on the shared detail layout: breadcrumb, one h1, a status chip, the
 * header actions in each state (saved draft, unsaved edits, active only, owned connection submitting for approval, view only, archived),
 * no floating action bar, the section tabs as underline tabs attached to the header, and the Details card facts. Permissions, confirmations
 * and what each action calls are covered by Connections.test.tsx; this file checks the structure and the states.
 */
import { fireEvent, screen, within } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import { PERMISSIONS } from '@/features/auth/permissions';
import { CONNECTION, CONNECTION_DETAIL, fakeConnectionsClient, renderFramework } from '@/shared/test/connectorFrameworkFixtures';
import { fakeWizardClient } from '@/shared/test/connectionWizardFixtures';
import { ConnectionDetail } from './ConnectionDetail';

const PUBLISH = [PERMISSIONS.agentsView, PERMISSIONS.connectorsManage, PERMISSIONS.connectorsPublish];
const MANAGE = [PERMISSIONS.agentsView, PERMISSIONS.connectorsManage];
const VIEW = [PERMISSIONS.agentsView];

/** Mounts the connection page. */
function mount(client = fakeConnectionsClient(), codes: readonly string[] = PUBLISH) {
  renderFramework(<ConnectionDetail connectionId={CONNECTION.connectionId} onBack={vi.fn()} />, { codes, clients: { connectionsClient: client, connectionWizardClient: fakeWizardClient() } });
  return client;
}

/** A client whose connection has only the active version. */
const activeOnly = () => fakeConnectionsClient({ getConnection: vi.fn().mockResolvedValue({ connection: CONNECTION, revisions: [CONNECTION_DETAIL.revisions[1]] }) });

/** The status chip's text. */
const chipText = () => screen.getByTestId('status-chip').textContent ?? '';

describe('ConnectionDetail page layout', () => {
  it('has a breadcrumb back to the connections, one h1, and underline tabs attached to the header', async () => {
    mount();
    await screen.findByRole('heading', { level: 1, name: 'Orders production' });
    const crumbs = screen.getByRole('navigation', { name: 'Breadcrumb' });
    // One trail only: Connections / the connection's name (no repeated Agent Hub / Connectors links).
    expect(within(crumbs).getAllByRole('link').map((l) => l.textContent)).toEqual(['Connections']);
    expect(within(crumbs).getByRole('link', { name: 'Connections' })).toHaveAttribute('href', '/connections');
    expect(screen.getAllByRole('navigation', { name: 'Breadcrumb' })).toHaveLength(1);
    expect(within(crumbs).getByText('Orders production')).toHaveAttribute('aria-current', 'page');
    expect(screen.queryByRole('button', { name: 'Back to connections' })).toBeNull();
    const tablist = screen.getByRole('tablist', { name: 'Connection sections' });
    expect(tablist).toHaveAttribute('data-variant', 'underline');
    expect(tablist.closest('header')).toBe(screen.getByRole('heading', { level: 1 }).closest('header'));
  });

  it('has no floating or reserved-space action bar; the actions sit in the header', async () => {
    mount();
    await screen.findByRole('heading', { level: 1, name: 'Orders production' });
    expect(document.querySelector('[data-reserves-space]')).toBeNull();
    const actions = screen.getByRole('group', { name: 'Connection actions' });
    expect(actions.closest('header')).not.toBeNull();
    expect(actions.className).not.toMatch(/\b(sticky|fixed|absolute)\b/);
  });

  it('the Details card shows the id (never changes), type, status, active since, created and tool count', async () => {
    mount();
    await screen.findByRole('heading', { level: 1, name: 'Orders production' });
    const card = screen.getByRole('complementary', { name: 'Details' });
    expect(within(card).getByText(CONNECTION.connectionId)).toBeInTheDocument();
    expect(within(card).getByText('never changes')).toBeInTheDocument();
    expect(await within(card).findByText('REST API')).toBeInTheDocument();
    expect(within(card).getByText('Active · v1')).toBeInTheDocument();
    expect(within(card).getByText('Active since')).toBeInTheDocument();
    expect(within(card).getByText('Created')).toBeInTheDocument();
    expect(within(card).getByText('3 tools')).toBeInTheDocument();
    expect(within(card).getByRole('button', { name: /Version history \(2\)/ })).toBeInTheDocument();
  });

  it('the Details card shows nothing about hosts or destinations', async () => {
    mount();
    await screen.findByRole('heading', { level: 1, name: 'Orders production' });
    expect(within(screen.getByRole('complementary', { name: 'Details' })).queryByText(/host|destination|https:/i)).toBeNull();
  });
});

describe('ConnectionDetail header actions by state', () => {
  it('saved draft: chip says waiting, Save is disabled with a hidden reason, Activate is enabled and primary', async () => {
    mount();
    await screen.findByRole('heading', { level: 1, name: 'Orders production' });
    expect(chipText()).toBe('Draft v2 · not activated');
    const actions = screen.getByRole('group', { name: 'Connection actions' });
    const save = within(actions).getByRole('button', { name: 'Save draft' });
    expect(save).toBeDisabled();
    expect(save).toHaveAccessibleDescription('No changes to save');
    expect(document.getElementById(save.getAttribute('aria-describedby') ?? '')).toHaveClass('sr-only');
    expect(within(actions).getByRole('button', { name: 'Activate version 2' })).toBeEnabled();
    expect(within(actions).getByRole('button', { name: 'Discard draft' })).toBeEnabled();
    expect(within(actions).getByRole('button', { name: 'Archive connection' })).toBeEnabled();
  });

  it('unsaved edits: the chip says so, Save is enabled, Activate says to save first', async () => {
    mount();
    fireEvent.change(await screen.findByLabelText('Max records per call (1 to 1,000)'), { target: { value: '321' } });
    expect(chipText()).toBe('Draft v2 · unsaved changes');
    expect(screen.getByRole('button', { name: 'Save draft' })).toBeEnabled();
    const activate = screen.getByRole('button', { name: 'Activate version 2' });
    expect(activate).toBeDisabled();
    expect(activate).toHaveAccessibleDescription(/Save your changes first/);
  });

  it('active only: Activate is disabled because there is nothing to activate', async () => {
    mount(activeOnly());
    await screen.findByRole('heading', { level: 1, name: 'Orders production' });
    expect(chipText()).toBe('Active · v1');
    const activate = screen.getByRole('button', { name: 'Activate' });
    expect(activate).toBeDisabled();
    expect(activate).toHaveAccessibleDescription(/Nothing to activate yet/);
  });

  it('view only: no actions, a view-only info line', async () => {
    mount(activeOnly(), VIEW);
    await screen.findByRole('heading', { level: 1, name: 'Orders production' });
    expect(screen.queryByRole('group', { name: 'Connection actions' })).toBeNull();
    expect(screen.getByTestId('connection-info-line')).toHaveTextContent('You can view this connection, but changing it needs permission to manage connectors.');
  });

  it('a manager without publish rights can save and archive but is not offered Activate', async () => {
    mount(undefined, MANAGE);
    await screen.findByRole('heading', { level: 1, name: 'Orders production' });
    expect(screen.getByRole('button', { name: 'Save draft' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /^Activate/ })).toBeNull();
  });

  it('archived: chip says Archived and no action is offered', async () => {
    mount(fakeConnectionsClient({ getConnection: vi.fn().mockResolvedValue({ connection: { ...CONNECTION, isArchived: true }, revisions: [CONNECTION_DETAIL.revisions[1]] }) }));
    await screen.findByRole('heading', { level: 1, name: 'Orders production' });
    expect(chipText()).toBe('Archived');
    expect(screen.getByTestId('connection-info-line')).toHaveTextContent('This connection is archived. Tools that used it stopped running.');
    expect(screen.queryByRole('group', { name: 'Connection actions' })).toBeNull();
  });

  it('an owned connection with a saved draft offers Submit for approval, not Activate', async () => {
    mount(fakeConnectionsClient({ getConnection: vi.fn().mockResolvedValue({ connection: { ...CONNECTION, definitionOwned: true }, revisions: CONNECTION_DETAIL.revisions }) }));
    await screen.findByRole('heading', { level: 1, name: 'Orders production' });
    expect(chipText()).toBe('Draft v2 · waiting for approval');
    expect(screen.getByRole('button', { name: 'Submit for approval' })).toBeEnabled();
    expect(screen.queryByRole('button', { name: /^Activate/ })).toBeNull();
  });
});
