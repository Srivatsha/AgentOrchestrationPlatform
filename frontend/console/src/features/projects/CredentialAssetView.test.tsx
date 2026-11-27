/**
 * File: CredentialAssetView.test.tsx
 * Added 2026-11-26 (build-project-connections A8). Tests of the Credential asset view with the login client faked, opened from a Credential row of
 * the Assets page: Name, Kind, the line "In the vault, never shown" with NO username anywhere, Last changed, the "Signs in to these connections" list
 * from the usage route, the Replace password confirmation naming every connection first, the password being cleared after the send, a refusal worded,
 * the "One account, several systems" box, the asset form's Kind select (sent only when changed) and the CREDENTIAL_ASSET_LINKED sentence.
 */
import { MemoryRouter } from 'react-router-dom';
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import { ClientProvider } from '@/shared/api/ClientProvider';
import { ApiError } from '@/shared/api/errors';
import type { AssetSummary, IAssetClient } from '@/shared/api/IAssetClient';
import { ALL_CODES, AuthContextTestHarness } from '@/features/auth/testHarness';
import { fakeConnectionsClient } from '@/shared/test/connectorFrameworkFixtures';
import { fakeLoginsForLinks, loginUsage } from '@/shared/test/projectLinksFixtures';
import { AssetsPage } from './AssetsPage';
import { replaceConfirmText } from './CredentialAssetView';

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

describe('replaceConfirmText', () => {
  it('names every connection once, with the project of a link', () => {
    expect(replaceConfirmText(loginUsage())).toBe(
      'Replacing the password changes it for every connection listed: ERP database (Accounts Payable), AP inbox, File server (Vendor Onboarding). The old username and password cannot be recovered.',
    );
    expect(replaceConfirmText(null)).toContain('No connection uses this login yet.');
  });
});

describe('Credential asset view', () => {
  it('shows name, kind, the vault line and last changed, and never a username', async () => {
    renderPage();
    const view = await openView();
    expect(within(view).getByText('AP service account')).toBeInTheDocument();
    expect(within(view).getByText('Username and password', { selector: 'dd' })).toBeInTheDocument();
    expect(screen.getByTestId('vault-line')).toHaveTextContent('In the vault, never shown');
    await waitFor(() => expect(within(view).getByText(/by Priya N\./)).toBeInTheDocument());
    expect(view.textContent).not.toMatch(/svc-/);
    expect(within(view).queryByLabelText('Username')).toBeNull();
    expect(screen.getByTestId('one-account-box')).toHaveTextContent('One account, several systems');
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

  it('names every connection in the replace confirmation first, sends once and clears the password', async () => {
    const { logins } = renderPage();
    const view = await openView();
    await within(view).findByRole('table', { name: 'Connections this login signs in to' });
    fireEvent.click(within(view).getByRole('button', { name: 'Replace password' }));
    const confirm = screen.getByTestId('replace-confirm');
    expect(confirm).toHaveTextContent('ERP database (Accounts Payable)');
    expect(confirm).toHaveTextContent('AP inbox');
    expect(confirm).toHaveTextContent('File server (Vendor Onboarding)');
    expect(logins.replace).not.toHaveBeenCalled();
    const password = screen.getByLabelText('Password') as HTMLInputElement;
    expect(password).toHaveAttribute('autocomplete', 'new-password');
    fireEvent.change(screen.getByLabelText('Username'), { target: { value: 'svc-new' } });
    fireEvent.change(password, { target: { value: 'Another-secret' } });
    fireEvent.click(within(screen.getByTestId('replace-form')).getByRole('button', { name: 'Replace password' }));
    await waitFor(() => expect(logins.replace).toHaveBeenCalledWith('asset-1', { username: 'svc-new', password: 'Another-secret' }));
    await screen.findByText('Replaced in the vault. It is never shown again.');
    expect(document.body.innerHTML).not.toContain('Another-secret');
    expect(document.body.innerHTML).not.toContain('svc-new');
  });

  it('words a refused replace and clears the password', async () => {
    const logins = fakeLoginsForLinks({
      replace: vi.fn().mockRejectedValue(new ApiError('Forbidden', 403, 'forbidden', 'PUBLISH_REQUIRED')),
    });
    renderPage(logins);
    const view = await openView();
    await within(view).findByRole('table', { name: 'Connections this login signs in to' });
    fireEvent.click(within(view).getByRole('button', { name: 'Replace password' }));
    fireEvent.change(screen.getByLabelText('Username'), { target: { value: 'u' } });
    fireEvent.change(screen.getByLabelText('Password'), { target: { value: 'p' } });
    fireEvent.click(within(screen.getByTestId('replace-form')).getByRole('button', { name: 'Replace password' }));
    expect(await screen.findByTestId('replace-failure')).toHaveTextContent('Only someone who can publish connections may replace a login');
    expect((screen.getByLabelText('Password') as HTMLInputElement).value).toBe('');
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

  it('shows only a plain access note, no usage list and no Replace password, when the usage read is refused (403)', async () => {
    renderPage(fakeLoginsForLinks({ getUsage: vi.fn().mockRejectedValue(new ApiError('Forbidden', 403, 'forbidden')) }));
    const view = await openView();
    expect(await within(view).findByTestId('usage-note')).toHaveTextContent('You do not have access to where this login is used.');
    expect(within(view).queryByRole('table')).toBeNull();
    expect(within(view).queryByRole('button', { name: 'Replace password' })).toBeNull();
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
