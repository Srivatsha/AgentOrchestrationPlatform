/**
 * File: CredentialAssetView.test.tsx
 * Added 2026-11-26 (build-project-connections A8). Tests of the Credential asset view with the login client faked, opened from a Credential row of
 * the Assets page: Name, Kind, the line "Never shown" with NO username anywhere, Last changed, the "Signs in to these connections" list
 * from the usage route, the "One account, several systems" box, the asset form's Kind select (sent only when changed) and the CREDENTIAL_ASSET_LINKED sentence.
 * Revision 3 (owner 2026-11-26): no Replace password and no password or username input in the view; the vault status chip, "Check the vault now"
 * (poll, 429 with the server's sentence) and no check offered when the usage read is refused.
 */
import { MemoryRouter } from 'react-router-dom';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import { ClientProvider } from '@/shared/api/ClientProvider';
import { ApiError } from '@/shared/api/errors';
import type { AssetSummary, IAssetClient } from '@/shared/api/IAssetClient';
import { ALL_CODES, AuthContextTestHarness } from '@/features/auth/testHarness';
import { fakeConnectionsClient } from '@/shared/test/connectorFrameworkFixtures';
import { fakeLoginsForLinks, loginUsage } from '@/shared/test/projectLinksFixtures';
import { AssetsPage } from './AssetsPage';
import { vaultPolling } from '@/features/agent-hub/connectors/logins/VaultStatus';

const ROW: AssetSummary = {
  assetId: 'asset-1',
  name: 'AP service account',
  projectId: 'p-1',
  assetTypeName: 'Credential',
  valuePreview: null,
  credentialTargetType: 'Relational',
  credentialScopeName: 'ap-service',
  credentialKind: 'UsernamePassword',
  updatedAt: '2026-11-12T10:00:00Z',
};

/** Renders the Assets page over fake clients and returns them. */
function renderPage(logins = fakeLoginsForLinks(), rows: AssetSummary[] = [ROW]) {
  const assets = {
    listAssets: vi.fn(async () => rows),
    listAssetsPage: vi.fn(async () => ({ items: rows, totalCount: rows.length })),
    upsertValue: vi.fn(async () => undefined),
    upsertCredentialPointer: vi.fn(async () => undefined),
    deleteAsset: vi.fn(async () => undefined),
  } as unknown as IAssetClient & Record<string, ReturnType<typeof vi.fn>>;
  render(
    <MemoryRouter>
      <AuthContextTestHarness session={null} permissions={ALL_CODES}>
        <ClientProvider clients={{ assetClient: assets, credentialLoginsClient: logins, connectionsClient: fakeConnectionsClient({ listConnections: vi.fn().mockResolvedValue([]) }) }}>
          <AssetsPage />
        </ClientProvider>
      </AuthContextTestHarness>
    </MemoryRouter>,
  );
  return { assets, logins };
}

/** Opens the view of the first Credential row. */
async function openView() {
  fireEvent.click(await screen.findByRole('button', { name: 'View AP service account' }));
  return screen.findByTestId('credential-asset-view');
}

describe('Credential asset view', () => {
  it('shows name, kind, the vault line and last changed, and never a username or a password field', async () => {
    renderPage();
    const view = await openView();
    expect(within(view).getByText('AP service account')).toBeInTheDocument();
    expect(within(view).getByText('Username and password', { selector: 'dd' })).toBeInTheDocument();
    expect(screen.getByTestId('vault-line')).toHaveTextContent('Never shown');
    await waitFor(() => expect(within(view).getByText(/by Priya N\./)).toBeInTheDocument());
    expect(view.textContent).not.toMatch(/svc-/);
    expect(within(view).queryByLabelText(/Username/)).toBeNull();
    expect(within(view).queryByLabelText(/Password/)).toBeNull();
    expect(view.querySelector('input[type="password"]')).toBeNull();
    expect(within(view).queryByRole('button', { name: /Replace password/ })).toBeNull();
    expect(screen.getByTestId('one-account-box')).toHaveTextContent('One account, several systems');
  });

  it('shows the vault status chip for each answer of the check', async () => {
    const cases: [Parameters<typeof fakeLoginsForLinks>[0], string][] = [
      [{ getVaultCheck: vi.fn(async () => ({ status: 'Done' as const, result: 'Present' as const, checkedAt: 't', checkId: 'c' })) }, 'In the vault'],
      [{ getVaultCheck: vi.fn(async () => ({ status: 'Done' as const, result: 'Absent' as const, checkedAt: 't', checkId: 'c' })) }, 'Not in the vault yet'],
      [{ getVaultCheck: vi.fn(async () => ({ status: 'notChecked' as const, result: null, checkedAt: null, checkId: null })) }, 'Not checked yet'],
      [{ getVaultCheck: vi.fn(async () => ({ status: 'Done' as const, result: 'Unknown' as const, checkedAt: 't', checkId: 'c' })) }, 'Could not check'],
      [{ getVaultCheck: vi.fn(async () => ({ status: 'Failed' as const, result: null, checkedAt: 't', checkId: 'c' })) }, 'Could not check'],
    ];
    for (const [over, label] of cases) {
      renderPage(fakeLoginsForLinks(over));
      const view = await openView();
      expect(await within(view).findByText(label)).toBeInTheDocument();
      cleanup();
    }
  });

  it('Check the vault now posts, then reads until the check is Done', async () => {
    vaultPolling.intervalMs = 1;
    const get = vi
      .fn()
      .mockResolvedValueOnce({ status: 'notChecked', result: null, checkedAt: null, checkId: null })
      .mockResolvedValueOnce({ status: 'Pending', result: null, checkedAt: null, checkId: 'c1' })
      .mockResolvedValue({ status: 'Done', result: 'Present', checkedAt: 't', checkId: 'c1' });
    const { logins } = renderPage(fakeLoginsForLinks({ getVaultCheck: get }));
    const view = await openView();
    expect(await within(view).findByText('Not checked yet')).toBeInTheDocument();
    fireEvent.click(within(view).getByRole('button', { name: 'Check the vault now' }));
    expect(await within(view).findByText('In the vault')).toBeInTheDocument();
    expect(logins.requestVaultCheck).toHaveBeenCalledWith('asset-1');
    expect(get.mock.calls.length).toBeLessThanOrEqual(4);
  });

  it('shows the server sentence when the check is rate limited and does not poll', async () => {
    const get = vi.fn(async () => ({ status: 'notChecked' as const, result: null, checkedAt: null, checkId: null }));
    const limited = new ApiError('Too Many Requests', 429, 'unknown', 'VAULT_CHECK_RATE_LIMITED');
    limited.detail = 'You asked for too many vault checks. Try again in 8 minutes.';
    renderPage(fakeLoginsForLinks({ getVaultCheck: get, requestVaultCheck: vi.fn().mockRejectedValue(limited) }));
    const view = await openView();
    await within(view).findByText('Not checked yet');
    fireEvent.click(within(view).getByRole('button', { name: 'Check the vault now' }));
    expect(await within(view).findByTestId('vault-check-problem')).toHaveTextContent('Try again in 8 minutes.');
    expect(get).toHaveBeenCalledTimes(1);
  });

  it('lists the connections it signs in to with their approval state', async () => {
    const { logins } = renderPage();
    const view = await openView();
    const table = await within(view).findByRole('table', { name: 'Connections this login signs in to' });
    expect(logins.getUsage).toHaveBeenCalledWith('asset-1');
    const rows = within(table).getAllByRole('row').slice(1);
    expect(rows).toHaveLength(3);
    expect(rows[0]).toHaveTextContent('ERP database');
    expect(rows[0]).toHaveTextContent('for Accounts Payable');
    expect(rows[0]).toHaveTextContent('Approved');
    expect(rows[2]).toHaveTextContent('File server');
    expect(rows[2]).toHaveTextContent('Waiting for approval');
  });

  it('reads the usage by the id the asset list carries, never through the saved logins list', async () => {
    const { logins } = renderPage();
    const view = await openView();
    await within(view).findByRole('table', { name: 'Connections this login signs in to' });
    expect(logins.getUsage).toHaveBeenCalledTimes(1);
    expect(logins.getUsage).toHaveBeenCalledWith('asset-1');
    expect(logins.list).not.toHaveBeenCalled();
    expect(view.textContent).not.toContain('needs connectors.manage');
  });

  it('shows a project the caller cannot reach as "Another project"', async () => {
    const usage = loginUsage();
    usage.connections[0] = { ...usage.connections[0], projectName: 'Another project' };
    renderPage(fakeLoginsForLinks({ getUsage: vi.fn(async () => usage) }));
    const view = await openView();
    const table = await within(view).findByRole('table', { name: 'Connections this login signs in to' });
    expect(within(table).getAllByRole('row')[1]).toHaveTextContent('for Another project');
  });

  it('says plainly that where-used could not be read when the usage read fails (404)', async () => {
    renderPage(fakeLoginsForLinks({ getUsage: vi.fn().mockRejectedValue(new ApiError('Not Found', 404, 'not-found')) }));
    const view = await openView();
    expect(await within(view).findByTestId('usage-note')).toHaveTextContent('could not be read');
    expect(within(view).queryByRole('button', { name: 'Replace password' })).toBeNull();
  });

  it('shows only a plain access note, no usage list and no vault check, when the usage read is refused (403)', async () => {
    renderPage(fakeLoginsForLinks({ getUsage: vi.fn().mockRejectedValue(new ApiError('Forbidden', 403, 'forbidden')) }));
    const view = await openView();
    expect(await within(view).findByTestId('usage-note')).toHaveTextContent('You do not have access to where this login is used.');
    expect(within(view).queryByRole('table')).toBeNull();
    expect(within(view).queryByRole('button', { name: 'Check the vault now' })).toBeNull();
    expect(view.textContent).not.toContain('could not be read');
  });

  it('says where-used could not be found for a row without an id', async () => {
    renderPage(fakeLoginsForLinks(), [{ ...ROW, assetId: undefined }]);
    const view = await openView();
    expect(await within(view).findByTestId('usage-note')).toHaveTextContent('could not be found');
  });
});

describe('Credential form: Kind', () => {
  it('has a Kind select under Advanced, preselected from the asset, and sends it only when changed', async () => {
    const { assets } = renderPage();
    fireEvent.click(await screen.findByRole('button', { name: 'Edit AP service account' }));
    const dialog = await screen.findByRole('dialog');
    const select = within(dialog).getByLabelText('Kind') as HTMLSelectElement;
    expect(select.closest('details')).not.toBeNull();
    expect(Array.from(select.options).map((o) => o.textContent)).toEqual(['Not stated', 'Username and password', 'Microsoft 365 app', 'API credential']);
    expect(select.value).toBe('UsernamePassword');
    fireEvent.click(within(dialog).getByRole('button', { name: 'Save changes' }));
    await waitFor(() => expect(assets.upsertCredentialPointer).toHaveBeenCalledWith('AP service account', 'p-1', 'Relational', 'ap-service', false));
    fireEvent.click(await screen.findByRole('button', { name: 'Edit AP service account' }));
    const again = await screen.findByRole('dialog');
    fireEvent.change(within(again).getByLabelText('Kind'), { target: { value: 'Microsoft365App' } });
    fireEvent.click(within(again).getByRole('button', { name: 'Save changes' }));
    await waitFor(() => expect(assets.upsertCredentialPointer).toHaveBeenLastCalledWith('AP service account', 'p-1', 'Relational', 'ap-service', false, 'Microsoft365App'));
  });

  it('shows the server sentence naming the connections when a linked asset cannot be changed', async () => {
    const { assets } = renderPage();
    (assets.upsertCredentialPointer as ReturnType<typeof vi.fn>).mockRejectedValue(Object.assign(new ApiError('This login is used by project links.', 409, 'unknown', 'CREDENTIAL_ASSET_LINKED'), { detail: 'This login is used by ERP database and AP inbox, so its kind cannot change.' }));
    fireEvent.click(await screen.findByRole('button', { name: 'Edit AP service account' }));
    const dialog = await screen.findByRole('dialog');
    fireEvent.change(within(dialog).getByLabelText('Kind'), { target: { value: 'ApiCredential' } });
    fireEvent.click(within(dialog).getByRole('button', { name: 'Save changes' }));
    expect(await within(dialog).findByRole('alert')).toHaveTextContent('This login is used by ERP database and AP inbox, so its kind cannot change.');
  });
});
