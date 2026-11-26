/**
 * File: AssetsPage.credentialForm.test.tsx
 * Added 2026-11-26 (build-browser-connection-wizard, part B). Component tests of the Credential asset form with the asset and connections
 * clients faked: it asks a Name and the Connection it is for (only connections that have a login), choosing one sets the target type and
 * scope and says "Uses the login of <connection>", the raw target type and scope sit under Advanced (collapsed) and clear the Connection
 * choice when edited, and editing an existing Credential asset preselects the connection whose login matches.
 */
import { MemoryRouter } from 'react-router-dom';
import { describe, expect, it, vi } from 'vitest';
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { AssetsPage } from './AssetsPage';
import { ClientProvider } from '@/shared/api/ClientProvider';
import type { AssetSummary, IAssetClient } from '@/shared/api/IAssetClient';
import { ALL_CODES, AuthContextTestHarness } from '@/features/auth/testHarness';
import { CONNECTION, fakeConnectionsClient } from '@/shared/test/connectorFrameworkFixtures';

const PORTAL = { ...CONNECTION, connectionId: 'conn-portal', name: 'Demo Portal', typeKey: 'browser', credentialTargetType: 'Browser', credentialScopeName: 'demo-portal' };
const ORDERS = { ...CONNECTION, connectionId: 'conn-orders', name: 'Orders DB', typeKey: 'sql-server', credentialTargetType: 'Relational', credentialScopeName: 'orders-read' };
const NO_LOGIN = { ...CONNECTION, connectionId: 'conn-open', name: 'Open API', typeKey: 'rest-api', credentialTargetType: null, credentialScopeName: null };

/** Renders the page over fake clients. */
function renderPage(rows: AssetSummary[] = []) {
  const assets = {
    listAssets: vi.fn(async () => rows),
    listAssetsPage: vi.fn(async () => ({ items: rows, totalCount: rows.length })),
    upsertValue: vi.fn(async () => undefined),
    upsertCredentialPointer: vi.fn(async () => undefined),
    deleteAsset: vi.fn(async () => undefined),
  } as unknown as IAssetClient & Record<string, ReturnType<typeof vi.fn>>;
  const connections = fakeConnectionsClient({ listConnections: vi.fn().mockResolvedValue([PORTAL, ORDERS, NO_LOGIN]) });
  render(
    <MemoryRouter>
      <AuthContextTestHarness session={null} permissions={ALL_CODES}>
        <ClientProvider clients={{ assetClient: assets, connectionsClient: connections }}>
          <AssetsPage />
        </ClientProvider>
      </AuthContextTestHarness>
    </MemoryRouter>,
  );
  return assets;
}

/** Opens New asset and picks the Credential type. */
async function openCredentialForm() {
  fireEvent.click(await screen.findByRole('button', { name: /New asset/ }));
  const dialog = await screen.findByRole('dialog');
  fireEvent.change(within(dialog).getByLabelText('Type'), { target: { value: 'Credential' } });
  await within(dialog).findByRole('option', { name: 'Demo Portal' });
  return dialog;
}

describe('Credential asset form', () => {
  it('asks a Name and a Connection, lists only connections that have a login, and keeps target type and scope under Advanced', async () => {
    renderPage();
    const dialog = await openCredentialForm();
    const options = Array.from(within(dialog).getByLabelText('Connection').querySelectorAll('option')).map((o) => o.textContent);
    expect(options).toEqual(['Choose the connection this login is for', 'Demo Portal', 'Orders DB']);
    const advanced = dialog.querySelector('details') as HTMLDetailsElement;
    expect(advanced.open).toBe(false);
    expect(advanced).toHaveTextContent('Advanced');
  });

  it('sets the pair from the chosen connection, says whose login it uses, and creates the pointer', async () => {
    const assets = renderPage();
    const dialog = await openCredentialForm();
    fireEvent.change(within(dialog).getByLabelText('Name'), { target: { value: 'portal-login' } });
    fireEvent.change(within(dialog).getByLabelText('Connection'), { target: { value: 'conn-portal' } });
    expect(within(dialog).getByTestId('asset-uses-login')).toHaveTextContent('Uses the login of Demo Portal');
    expect(within(dialog).getByLabelText('Credential target type')).toHaveValue('Browser');
    expect(within(dialog).getByLabelText('Credential scope name')).toHaveValue('demo-portal');
    fireEvent.click(within(dialog).getByRole('button', { name: 'Create asset' }));
    await waitFor(() => expect(assets.upsertCredentialPointer).toHaveBeenCalledWith('portal-login', null, 'Browser', 'demo-portal', true));
  });

  it('clears the Connection choice when the scope is edited under Advanced', async () => {
    renderPage();
    const dialog = await openCredentialForm();
    fireEvent.change(within(dialog).getByLabelText('Connection'), { target: { value: 'conn-portal' } });
    fireEvent.change(within(dialog).getByLabelText('Credential scope name'), { target: { value: 'other-scope' } });
    expect(within(dialog).getByLabelText('Connection')).toHaveValue('');
    expect(within(dialog).queryByTestId('asset-uses-login')).toBeNull();
    expect(within(dialog).getByLabelText('Credential scope name')).toHaveValue('other-scope');
  });

  it('preselects the connection whose login matches when editing an existing Credential asset', async () => {
    const row: AssetSummary = { name: 'orders-login', projectId: null, assetTypeName: 'Credential', valuePreview: null, credentialTargetType: 'Relational', credentialScopeName: 'orders-read', updatedAt: '2026-11-07T00:00:00Z' };
    renderPage([row]);
    fireEvent.click(await screen.findByRole('button', { name: 'Edit orders-login' }));
    const dialog = await screen.findByRole('dialog');
    await waitFor(() => expect(within(dialog).getByLabelText('Connection')).toHaveValue('conn-orders'));
    expect(within(dialog).getByTestId('asset-uses-login')).toHaveTextContent('Uses the login of Orders DB');
  });
});
