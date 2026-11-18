/**
 * File: AssetsPage.test.tsx
 * Added 2026-11-07 (build-console-module-fixes, G11-G14). Component tests for the Assets page with the
 * `IAssetClient` interface faked (never the network): delete uses the ROW's own projectId and rows of
 * the same name in different scopes stay distinct (G12); delete asks first and a failed delete is an
 * alert (G13); Bool sends what it shows, Integer/Json/credential fields are validated before anything
 * is sent, and a server 400 message is shown (G14); create is create-only and a 409 is reported, Edit
 * upserts the row's own scope with name and type fixed (G11); credential rows and the credential edit
 * form expose no value and no reveal control.
 * Updated 2026-11-11 (build-asset-secrets): secret Text asset tests.
 */
import { MemoryRouter } from 'react-router-dom';
import { describe, expect, it, vi } from 'vitest';
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { AssetsPage } from './AssetsPage';
import { ClientProvider } from '@/shared/api/ClientProvider';
import { ApiError } from '@/shared/api/errors';
import type { AssetSummary, IAssetClient } from '@/shared/api/IAssetClient';
import { ALL_CODES, AuthContextTestHarness, codesFor } from '@/features/auth/testHarness';
import type { ConsoleAction } from '@/features/auth/permissionMatrix';

const PROJECT = 'proj-1';

/** Builds a row with sensible defaults. */
function row(over: Partial<AssetSummary>): AssetSummary {
  return {
    name: 'greeting',
    projectId: null,
    assetTypeName: 'Text',
    valuePreview: 'hello',
    credentialTargetType: null,
    credentialScopeName: null,
    updatedAt: '2026-11-07T00:00:00Z',
    ...over,
  };
}

/** Renders the page over a fake client; returns the client's spies. */
function renderPage(rows: AssetSummary[], over: Partial<IAssetClient> = {}, projectId: string | null = null, codes: readonly string[] = ALL_CODES) {
  const client = {
    listAssets: vi.fn(async () => rows),
    listAssetsPage: vi.fn(async (_projectId: string | null | undefined, _sharedOnly: boolean, page: number, pageSize: number) => ({ items: rows.slice((page - 1) * pageSize, page * pageSize), totalCount: rows.length })),
    upsertValue: vi.fn(async () => undefined),
    upsertCredentialPointer: vi.fn(async () => undefined),
    deleteAsset: vi.fn(async () => undefined),
    ...over,
  } as unknown as IAssetClient & Record<string, ReturnType<typeof vi.fn>>;
  render(
    <MemoryRouter>
      <AuthContextTestHarness session={null} permissions={codes}>
        <ClientProvider clients={{ assetClient: client }}>
          <AssetsPage projectId={projectId} />
        </ClientProvider>
      </AuthContextTestHarness>
    </MemoryRouter>,
  );
  return client;
}

/** Fills the New asset form's name, type and value. */
function fillNew(name: string, type: string, value?: string) {
  fireEvent.click(screen.getByRole('button', { name: /new asset/i }));
  fireEvent.change(screen.getByLabelText('Name'), { target: { value: name } });
  fireEvent.change(screen.getByLabelText('Type'), { target: { value: type } });
  if (value !== undefined) fireEvent.change(screen.getByLabelText('Value'), { target: { value } });
}

describe('AssetsPage delete (G12, G13)', () => {
  it('deletes a project row with that row projectId, not the page scope, after confirmation', async () => {
    const client = renderPage([row({ projectId: PROJECT }), row({ projectId: null })]);
    await screen.findAllByText('greeting');
    // Two rows with the same name are both present (unique keys per scope).
    expect(screen.getAllByText('greeting')).toHaveLength(2);

    fireEvent.click(screen.getAllByRole('button', { name: 'Delete greeting' })[0]);
    expect(client.deleteAsset).not.toHaveBeenCalled(); // confirmation first
    const dialog = screen.getByRole('dialog');
    expect(within(dialog).getByText(/project asset/i)).toBeInTheDocument();
    fireEvent.click(within(dialog).getByRole('button', { name: 'Delete' }));

    await waitFor(() => expect(client.deleteAsset).toHaveBeenCalledWith('greeting', PROJECT));
    expect(client.deleteAsset).toHaveBeenCalledTimes(1);
  });

  it('styles the delete confirm as the danger button', async () => {
    renderPage([row({})]);
    await screen.findByText('greeting');
    fireEvent.click(screen.getByRole('button', { name: 'Delete greeting' }));
    expect(within(screen.getByRole('dialog')).getByRole('button', { name: 'Delete' })).toHaveClass('btn-danger');
  });

  it('cancelling the confirmation deletes nothing', async () => {
    const client = renderPage([row({})]);
    await screen.findByText('greeting');
    fireEvent.click(screen.getByRole('button', { name: 'Delete greeting' }));
    fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Cancel' }));
    expect(client.deleteAsset).not.toHaveBeenCalled();
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
  });

  it('shows a failed delete as an alert', async () => {
    renderPage([row({})], { deleteAsset: vi.fn(async () => { throw new ApiError('Forbidden by policy.', 403, 'forbidden'); }) });
    await screen.findByText('greeting');
    fireEvent.click(screen.getByRole('button', { name: 'Delete greeting' }));
    fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Delete' }));
    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('Could not delete "greeting"');
    expect(alert).toHaveTextContent('Forbidden by policy.');
  });
});

describe('AssetsPage create (G11, G14)', () => {
  it('Bool shows true and sends true without touching the control', async () => {
    const client = renderPage([]);
    await screen.findByText('No assets yet.');
    fillNew('flag', 'Bool');
    expect(screen.getByLabelText('Value')).toHaveValue('true');
    fireEvent.click(screen.getByRole('button', { name: 'Create asset' }));
    await waitFor(() => expect(client.upsertValue).toHaveBeenCalledWith('flag', null, 'Bool', 'true', true));
  });

  it('sends create-only, scoped to the page project', async () => {
    const client = renderPage([], {}, PROJECT);
    await screen.findByText('No assets yet.');
    fillNew('motd', 'Text', 'hi');
    fireEvent.click(screen.getByRole('button', { name: 'Create asset' }));
    await waitFor(() => expect(client.upsertValue).toHaveBeenCalledWith('motd', PROJECT, 'Text', 'hi', true));
  });

  it('reports a 409 as name-taken instead of overwriting', async () => {
    renderPage([], { upsertValue: vi.fn(async () => { throw new ApiError('exists', 409, 'unknown'); }) });
    await screen.findByText('No assets yet.');
    fillNew('motd', 'Text', 'hi');
    fireEvent.click(screen.getByRole('button', { name: 'Create asset' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('already exists');
  });

  it.each([['abc'], ['1.5'], ['']])('rejects Integer "%s" at the form and sends nothing', async (bad) => {
    const client = renderPage([]);
    await screen.findByText('No assets yet.');
    fillNew('count', 'Integer', bad);
    fireEvent.click(screen.getByRole('button', { name: 'Create asset' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('whole-number');
    expect(client.upsertValue).not.toHaveBeenCalled();
  });

  it('rejects invalid Json at the form and sends nothing', async () => {
    const client = renderPage([]);
    await screen.findByText('No assets yet.');
    fillNew('cfg', 'Json', '{nope');
    fireEvent.click(screen.getByRole('button', { name: 'Create asset' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('valid JSON');
    expect(client.upsertValue).not.toHaveBeenCalled();
  });

  it('rejects blank credential fields at the form and sends nothing', async () => {
    const client = renderPage([]);
    await screen.findByText('No assets yet.');
    fillNew('cred', 'Credential');
    fireEvent.click(screen.getByRole('button', { name: 'Create asset' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('target type');
    expect(client.upsertCredentialPointer).not.toHaveBeenCalled();
  });

  it('shows the server 400 message when the server still refuses', async () => {
    renderPage([], { upsertValue: vi.fn(async () => { throw new ApiError('A Json asset needs a valid JSON value.', 400, 'validation'); }) });
    await screen.findByText('No assets yet.');
    fillNew('cfg', 'Json', '{}');
    fireEvent.click(screen.getByRole('button', { name: 'Create asset' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('A Json asset needs a valid JSON value.');
  });
});

describe('AssetsPage edit (G11)', () => {
  it('edits a row with name and type fixed, as an upsert against the row own scope', async () => {
    const client = renderPage([row({ projectId: PROJECT, assetTypeName: 'Integer', valuePreview: '7', name: 'limit' })]);
    await screen.findByText('limit');
    fireEvent.click(screen.getByRole('button', { name: 'Edit limit' }));
    expect(screen.getByLabelText('Name')).toBeDisabled();
    expect(screen.getByLabelText('Type')).toBeDisabled();
    expect(screen.getByLabelText('Value')).toHaveValue('7');
    fireEvent.change(screen.getByLabelText('Value'), { target: { value: '9' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save changes' }));
    await waitFor(() => expect(client.upsertValue).toHaveBeenCalledWith('limit', PROJECT, 'Integer', '9', false));
  });

  it('prefills a Bool row from the server casing', async () => {
    renderPage([row({ assetTypeName: 'Bool', valuePreview: 'False', name: 'flag' })]);
    await screen.findByText('flag');
    fireEvent.click(screen.getByRole('button', { name: 'Edit flag' }));
    expect(screen.getByLabelText('Value')).toHaveValue('false');
  });
});

describe('AssetsPage credentials never expose a value', () => {
  const cred = row({ name: 'sf', assetTypeName: 'Credential', valuePreview: null, credentialTargetType: 'Salesforce', credentialScopeName: 'read-only' });

  it('the credential row shows the pointer only and no reveal control', async () => {
    renderPage([cred]);
    await screen.findByText('sf');
    expect(screen.getByText(/Salesforce\/read-only \(never shown\)/)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /reveal|show|copy/i })).not.toBeInTheDocument();
  });

  it('the credential edit form holds only target and scope, no value field, no reveal control', async () => {
    const client = renderPage([cred]);
    await screen.findByText('sf');
    fireEvent.click(screen.getByRole('button', { name: 'Edit sf' }));
    const dialog = screen.getByRole('dialog');
    expect(within(dialog).getByLabelText('Credential target type')).toHaveValue('Salesforce');
    expect(within(dialog).getByLabelText('Credential scope name')).toHaveValue('read-only');
    expect(within(dialog).queryByLabelText('Value')).not.toBeInTheDocument();
    expect(within(dialog).queryByRole('button', { name: /reveal|show|copy/i })).not.toBeInTheDocument();
    expect(within(dialog).queryByLabelText(/secret|password|token/i)).not.toBeInTheDocument();
    fireEvent.change(within(dialog).getByLabelText('Credential scope name'), { target: { value: 'write' } });
    fireEvent.click(within(dialog).getByRole('button', { name: 'Save changes' }));
    await waitFor(() => expect(client.upsertCredentialPointer).toHaveBeenCalledWith('sf', null, 'Salesforce', 'write', false));
  });
});

describe('AssetsPage permission gating', () => {
  const ASSET_ACTIONS: ConsoleAction[] = ['asset.create', 'asset.edit', 'asset.delete'];
  const probe: Record<string, () => HTMLElement | null> = {
    'asset.create': () => screen.queryByRole('button', { name: /new asset/i }),
    'asset.edit': () => screen.queryByRole('button', { name: 'Edit greeting' }),
    'asset.delete': () => screen.queryByRole('button', { name: 'Delete greeting' }),
  };

  it.each(ASSET_ACTIONS)('shows %s to a user whose permission allows it', async (action) => {
    renderPage([row({})], {}, null, codesFor(action));
    await screen.findByText('greeting');
    expect(probe[action]()).toBeInTheDocument();
  });

  it.each(ASSET_ACTIONS)('hides %s from a user whose permission does not allow it', async (action) => {
    renderPage([row({})], {}, null, []);
    await screen.findByText('greeting');
    expect(probe[action]()).not.toBeInTheDocument();
  });

  it('hides every action and shows a read-only note when no asset permission is held', async () => {
    renderPage([row({})], {}, null, []);
    await screen.findByText('greeting');
    for (const a of ASSET_ACTIONS) expect(probe[a]()).not.toBeInTheDocument();
    expect(screen.queryByRole('columnheader', { name: 'Actions' })).not.toBeInTheDocument();
    expect(screen.getByRole('note')).toHaveTextContent(/do not allow creating, editing or deleting/);
  });

  it('shows all three actions and no read-only note to a user holding the permission', async () => {
    renderPage([row({})]);
    await screen.findByText('greeting');
    for (const a of ASSET_ACTIONS) expect(probe[a]()).toBeInTheDocument();
    expect(screen.queryByRole('note')).not.toBeInTheDocument();
  });
});

describe('AssetsPage secret Text assets (build-asset-secrets)', () => {
  const secretRow = row({ name: 'hook', isSecret: true, valueWithheld: true, valuePreview: null });

  it('shows the Secret checkbox only for the Text type', () => {
    renderPage([]);
    fillNew('n', 'Text');
    expect(screen.getByLabelText('Secret')).toBeInTheDocument();
    fireEvent.change(screen.getByLabelText('Type'), { target: { value: 'Integer' } });
    expect(screen.queryByLabelText('Secret')).not.toBeInTheDocument();
    fireEvent.change(screen.getByLabelText('Type'), { target: { value: 'Credential' } });
    expect(screen.queryByLabelText('Secret')).not.toBeInTheDocument();
  });

  it('masks the value field (password type, no autofill) only while Secret is ticked', () => {
    renderPage([]);
    fillNew('n', 'Text', 'abc');
    const input = screen.getByLabelText('Value');
    expect(input).toHaveAttribute('type', 'text');
    fireEvent.click(screen.getByLabelText('Secret'));
    expect(input).toHaveAttribute('type', 'password');
    expect(input).toHaveAttribute('autocomplete', 'new-password');
    expect(screen.queryByRole('button', { name: /show|reveal/i })).not.toBeInTheDocument();
    fireEvent.click(screen.getByLabelText('Secret'));
    expect(input).toHaveAttribute('type', 'text');
  });

  it('explains that the value is write-only and points to Credential assets', () => {
    renderPage([]);
    fillNew('n', 'Text');
    expect(screen.getByText(/write-only/i)).toHaveTextContent(/use a Credential asset instead/i);
  });

  it('create sends isSecret true with the value', async () => {
    const client = renderPage([]);
    fillNew('hook', 'Text', 's3cret-value');
    fireEvent.click(screen.getByLabelText('Secret'));
    fireEvent.click(screen.getByRole('button', { name: 'Create asset' }));
    await waitFor(() => expect(client.upsertValue).toHaveBeenCalledWith('hook', null, 'Text', 's3cret-value', true, true));
  });

  it('refuses to create a secret without a value', async () => {
    const client = renderPage([]);
    fillNew('hook', 'Text', '');
    fireEvent.click(screen.getByLabelText('Secret'));
    fireEvent.click(screen.getByRole('button', { name: 'Create asset' }));
    expect(await screen.findByRole('alert')).toHaveTextContent(/needs a value/i);
    expect(client.upsertValue).not.toHaveBeenCalled();
  });

  it('edit of a secret does not prefill, shows the placeholder, and omits textValue when empty', async () => {
    const client = renderPage([secretRow]);
    await screen.findByText('hook');
    fireEvent.click(screen.getByRole('button', { name: 'Edit hook' }));
    const input = screen.getByLabelText('Value');
    expect(input).toHaveValue('');
    expect(input).toHaveAttribute('placeholder', 'Secret value hidden — enter a new value to replace it');
    expect(screen.getByLabelText('Secret')).toBeChecked();
    fireEvent.click(screen.getByRole('button', { name: 'Save changes' }));
    await waitFor(() => expect(client.upsertValue).toHaveBeenCalledWith('hook', null, 'Text', null, false, true));
  });

  it('edit of a secret with a new value replaces it', async () => {
    const client = renderPage([secretRow]);
    await screen.findByText('hook');
    fireEvent.click(screen.getByRole('button', { name: 'Edit hook' }));
    fireEvent.change(screen.getByLabelText('Value'), { target: { value: 'new-secret-value' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save changes' }));
    await waitFor(() => expect(client.upsertValue).toHaveBeenCalledWith('hook', null, 'Text', 'new-secret-value', false, true));
  });

  it('blocks a typed secret value under 8 characters with the server message', async () => {
    const client = renderPage([]);
    fillNew('hook', 'Text', 'short');
    fireEvent.click(screen.getByLabelText('Secret'));
    fireEvent.click(screen.getByRole('button', { name: 'Create asset' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('A secret value must be at least 8 characters.');
    expect(client.upsertValue).not.toHaveBeenCalled();
  });

  it('shows the server Problem title when turning Secret on without a value is refused', async () => {
    const plainRow = row({ name: 'motd', valuePreview: 'hi' });
    renderPage([plainRow], { upsertValue: vi.fn(async () => { throw new ApiError('A secret value must be at least 8 characters.', 400, 'validation'); }) });
    await screen.findByText('motd');
    fireEvent.click(screen.getByRole('button', { name: 'Edit motd' }));
    fireEvent.click(screen.getByLabelText('Secret'));
    fireEvent.click(screen.getByRole('button', { name: 'Save changes' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('A secret value must be at least 8 characters.');
  });

  it('editing a plain Text asset sends an explicit isSecret false', async () => {
    const client = renderPage([row({ name: 'motd', valuePreview: 'hi' })]);
    await screen.findByText('motd');
    fireEvent.click(screen.getByRole('button', { name: 'Edit motd' }));
    fireEvent.click(screen.getByRole('button', { name: 'Save changes' }));
    await waitFor(() => expect(client.upsertValue).toHaveBeenCalledWith('motd', null, 'Text', 'hi', false, false));
  });

  it('blocks unchecking Secret without a new value', async () => {
    const client = renderPage([secretRow]);
    await screen.findByText('hook');
    fireEvent.click(screen.getByRole('button', { name: 'Edit hook' }));
    fireEvent.click(screen.getByLabelText('Secret'));
    fireEvent.click(screen.getByRole('button', { name: 'Save changes' }));
    expect(await screen.findByRole('alert')).toHaveTextContent(/enter a new value to make this asset not secret/i);
    expect(client.upsertValue).not.toHaveBeenCalled();
  });

  it('allows unchecking Secret with a new value, sending isSecret false', async () => {
    const client = renderPage([secretRow]);
    await screen.findByText('hook');
    fireEvent.click(screen.getByRole('button', { name: 'Edit hook' }));
    fireEvent.click(screen.getByLabelText('Secret'));
    fireEvent.change(screen.getByLabelText('Value'), { target: { value: 'plain' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save changes' }));
    await waitFor(() => expect(client.upsertValue).toHaveBeenCalledWith('hook', null, 'Text', 'plain', false, false));
  });

  it('the list shows "Secret value hidden", never a value, and offers no reveal or copy control', async () => {
    renderPage([row({ name: 'hook', isSecret: true, valueWithheld: true, valuePreview: null }), row({ name: 'plain', valuePreview: 'visible-text' })]);
    await screen.findByText('hook');
    expect(screen.getByText('Secret value hidden')).toBeInTheDocument();
    expect(screen.getByText('visible-text')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /reveal|show|copy/i })).not.toBeInTheDocument();
  });
});
