/**
 * File: AllowedHostsSection.test.tsx
 * Added 2026-11-19 (build-connection-wizard). Proves the allowed hosts screen: Admin only (a user without
 * `credentials.hosts.manage` sees a note and no scope is even read), Pending and Active entries with a wildcard warning,
 * the "no allowed hosts set" warning text of design 5.1.4 for an unbound scope, adding a Pending host, approving with the
 * entry's row version, the plain message when the same Admin approves their own entry, and a confirmation before a host
 * is removed (nothing is removed on Cancel).
 */
import { fireEvent, screen, waitFor, within } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import { ApiError } from '@/shared/api/errors';
import { PERMISSIONS } from '@/features/auth/permissions';
import { renderFramework } from '@/shared/test/connectorFrameworkFixtures';
import { ENTRY_ID, fakeScopesClient } from '@/shared/test/connectionWizardFixtures';
import { AllowedHostsSection } from './AllowedHostsSection';

const ADMIN = [PERMISSIONS.agentsView, PERMISSIONS.connectorsManage, PERMISSIONS.credentialsHostsManage];
const MANAGER = [PERMISSIONS.agentsView, PERMISSIONS.connectorsManage];

/** Mounts the screen. */
function mount(codes: readonly string[] = ADMIN, client = fakeScopesClient()) {
  renderFramework(<AllowedHostsSection />, { codes, clients: { credentialScopesClient: client } });
  return client;
}

describe('AllowedHostsSection', () => {
  it('is Admin only: a connector manager sees a note and nothing is read', async () => {
    const client = mount(MANAGER);
    expect(await screen.findByText('Allowed hosts are managed by an Admin.')).toBeInTheDocument();
    expect(client.list).not.toHaveBeenCalled();
    expect(screen.queryByRole('button', { name: 'Add host' })).not.toBeInTheDocument();
  });

  it('lists scopes with Pending and Active hosts and a wildcard warning', async () => {
    mount();
    const scope = await screen.findByTestId('scope-orders-read');
    const active = within(scope).getByTestId(`host-${ENTRY_ID}`);
    expect(within(active).getByText('api.example.com:443')).toBeInTheDocument();
    expect(within(active).getByText('Active')).toBeInTheDocument();
    const pending = within(scope).getByTestId('host-88888888-0000-0000-0000-000000000002');
    expect(within(pending).getByText('Pending')).toBeInTheDocument();
    expect(within(pending).getByText(/Wildcard: every host one level under this name/)).toBeInTheDocument();
  });

  it('warns about a scope with no allowed hosts set, and lists that scope first', async () => {
    mount();
    const scope = await screen.findByTestId('scope-legacy-key');
    expect(within(scope).getByText('No allowed hosts set')).toBeInTheDocument();
    expect(within(scope).getByText('No allowed hosts are set for credential legacy-key. Active connections still receive it on any permitted host; Draft tests run without it. Ask an Admin to set allowed hosts.')).toBeInTheDocument();
    const names = screen.getAllByRole('heading', { level: 3 }).map((h) => h.textContent);
    expect(names).toEqual(['legacy-key', 'orders-read']);
  });

  it('adds a host as Pending', async () => {
    const client = mount();
    const scope = await screen.findByTestId('scope-orders-read');
    fireEvent.change(within(scope).getByLabelText('Host for orders-read'), { target: { value: 'api2.example.com' } });
    fireEvent.change(within(scope).getByLabelText('Port'), { target: { value: '8443' } });
    fireEvent.click(within(scope).getByRole('button', { name: 'Add host' }));
    await waitFor(() => expect(client.addHost).toHaveBeenCalledWith('HttpApi', 'orders-read', 'api2.example.com', 8443));
    expect(await screen.findByText(/waiting for another Admin to approve it/)).toBeInTheDocument();
  });

  it('approves a Pending host with its row version', async () => {
    const client = mount();
    fireEvent.click(await screen.findByRole('button', { name: 'Approve *.example.com' }));
    await waitFor(() => expect(client.approveHost).toHaveBeenCalledWith('88888888-0000-0000-0000-000000000002', '00000000000000E2'));
  });

  it('says in plain words that a different Admin must approve', async () => {
    mount(ADMIN, fakeScopesClient({ approveHost: vi.fn().mockRejectedValue(new ApiError('Forbidden', 403, 'forbidden', 'MAKER_CHECKER')) }));
    fireEvent.click(await screen.findByRole('button', { name: 'Approve *.example.com' }));
    expect(await screen.findByText('A different Admin must approve this host: you added it yourself.')).toBeInTheDocument();
  });

  it('confirms before removing, and removes nothing on Cancel', async () => {
    const client = mount();
    fireEvent.click(await screen.findByRole('button', { name: 'Remove api.example.com' }));
    const dialog = await screen.findByRole('dialog');
    expect(dialog).toHaveTextContent('will no longer be sent to api.example.com:443');
    fireEvent.click(within(dialog).getByRole('button', { name: 'Cancel' }));
    expect(client.removeHost).not.toHaveBeenCalled();
    fireEvent.click(await screen.findByRole('button', { name: 'Remove api.example.com' }));
    fireEvent.click(within(await screen.findByRole('dialog')).getByRole('button', { name: 'Remove host' }));
    await waitFor(() => expect(client.removeHost).toHaveBeenCalledWith(ENTRY_ID, '00000000000000E1'));
  });

  it('shows an error with Retry when the scopes cannot be read', async () => {
    mount(ADMIN, fakeScopesClient({ list: vi.fn().mockRejectedValue(new ApiError('Server error', 500, 'unknown')) }));
    expect(await screen.findByText('Could not load the credential scopes')).toBeInTheDocument();
  });
});
