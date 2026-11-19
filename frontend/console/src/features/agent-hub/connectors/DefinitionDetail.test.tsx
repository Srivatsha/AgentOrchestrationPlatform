/**
 * File: DefinitionDetail.test.tsx
 * Added 2026-11-18 (build-connector-framework). Component tests for one connector definition with the narrow client
 * faked: loading, error, 403 and not-found states; the version table; publish sends the row version and shows the
 * maker-checker message when the server refuses the author; the version diff; deprecate, archive version and archive
 * definition each wait for a confirmation; export downloads a JSON file named from ids; the draft editor (form and JSON
 * views of one text, no side effect control, invalid JSON blocks Save); read-only users; and C16 plain-text rendering.
 */
import { fireEvent, screen, waitFor, within } from '@testing-library/react';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { ApiError } from '@/shared/api/errors';
import { PERMISSIONS } from '@/features/auth/permissions';
import { DEFINITION, DEFINITION_DETAIL, DEF_ID, DEF_V1, DEF_V2, fakeDefinitionsClient, renderFramework } from '@/shared/test/connectorFrameworkFixtures';
import { DefinitionDetail } from './DefinitionDetail';
import { saveJsonText } from './saveFile';

vi.mock('./saveFile', () => ({ saveJsonText: vi.fn(), saveBlob: vi.fn() }));

const VIEW = [PERMISSIONS.agentsView];
const MANAGE = [PERMISSIONS.agentsView, PERMISSIONS.connectorsManage];
const PUBLISH = [...MANAGE, PERMISSIONS.connectorsPublish];

/** Mounts the detail. */
function mount(client = fakeDefinitionsClient(), codes: readonly string[] = PUBLISH) {
  renderFramework(<DefinitionDetail definitionId={DEF_ID} onBack={() => {}} />, { codes, clients: { connectorDefinitionsClient: client } });
  return client;
}

beforeEach(() => {
  vi.mocked(saveJsonText).mockClear();
});

describe('DefinitionDetail: states', () => {
  it('says it is loading', () => {
    mount(fakeDefinitionsClient({ getDefinition: vi.fn().mockReturnValue(new Promise(() => {})) }));
    expect(screen.getByRole('status')).toHaveTextContent('Loading this definition');
  });

  it('shows an error with Retry', async () => {
    mount(fakeDefinitionsClient({ getDefinition: vi.fn().mockRejectedValue(new ApiError('Server error', 500, 'unknown')) }));
    expect(await screen.findByText('Could not load this definition')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Retry' })).toBeInTheDocument();
  });

  it('shows a permission note for a 403', async () => {
    mount(fakeDefinitionsClient({ getDefinition: vi.fn().mockRejectedValue(new ApiError('Forbidden', 403, 'forbidden')) }));
    expect(await screen.findByText(/You do not have permission to view this definition/)).toBeInTheDocument();
  });

  it('treats a missing or unreachable definition as an error, not an empty page', async () => {
    mount(fakeDefinitionsClient({ getDefinition: vi.fn().mockRejectedValue(new ApiError('Not found', 404, 'not-found')) }));
    expect(await screen.findByText('Could not load this definition')).toBeInTheDocument();
  });
});

describe('DefinitionDetail: versions and publish', () => {
  it('lists versions with their status', async () => {
    mount();
    expect(await screen.findByTestId('version-2')).toHaveTextContent('Draft');
    expect(screen.getByTestId('version-1')).toHaveTextContent('Published');
  });

  it('publishes the draft with the row version the page shows, after a confirmation', async () => {
    const client = mount();
    fireEvent.click(await screen.findByRole('button', { name: 'Publish version 2' }));
    expect(client.publishVersion).not.toHaveBeenCalled();
    const dialog = await screen.findByRole('dialog');
    fireEvent.click(within(dialog).getByRole('button', { name: 'Publish' }));
    await waitFor(() => expect(client.publishVersion).toHaveBeenCalledWith(DEF_V2, '00000000000000A2'));
    expect(await screen.findByText(/Version 2 is published/)).toBeInTheDocument();
  });

  it('says another person must publish when the server refuses the author (MAKER_CHECKER)', async () => {
    const publishVersion = vi.fn().mockRejectedValue(new ApiError('Forbidden', 403, 'forbidden', 'MAKER_CHECKER'));
    mount(fakeDefinitionsClient({ publishVersion }));
    fireEvent.click(await screen.findByRole('button', { name: 'Publish version 2' }));
    fireEvent.click(within(await screen.findByRole('dialog')).getByRole('button', { name: 'Publish' }));
    expect(await screen.findByText('Another person with publish rights must publish this version.')).toBeInTheDocument();
    expect(screen.queryByText(/You do not have permission to publish/)).not.toBeInTheDocument();
  });

  it('words a stale version as a reason to reload', async () => {
    const publishVersion = vi.fn().mockRejectedValue(new ApiError('The version changed, reload it', 409, 'already-resolved'));
    mount(fakeDefinitionsClient({ publishVersion }));
    fireEvent.click(await screen.findByRole('button', { name: 'Publish version 2' }));
    fireEvent.click(within(await screen.findByRole('dialog')).getByRole('button', { name: 'Publish' }));
    expect(await screen.findByText(/changed since you looked at it/)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Reload' })).toBeInTheDocument();
  });

  it('offers no Publish button without connectors.publish', async () => {
    mount(fakeDefinitionsClient(), MANAGE);
    await screen.findByTestId('version-2');
    expect(screen.queryByRole('button', { name: 'Publish version 2' })).not.toBeInTheDocument();
  });

  it('offers no change controls to a viewer', async () => {
    mount(fakeDefinitionsClient(), VIEW);
    await screen.findByTestId('version-2');
    expect(screen.getByText(/needs permission to manage connectors/)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Deprecate version|Archive version|Archive definition|Save draft|Import into this definition/ })).not.toBeInTheDocument();
  });
});

describe('DefinitionDetail: compare versions', () => {
  it('diffs the two manifests line by line, marking the added operation', async () => {
    const client = mount();
    const diff = await screen.findByTestId('manifest-diff');
    expect(client.getVersion).toHaveBeenCalledWith(DEF_V1);
    expect(client.getVersion).toHaveBeenCalledWith(DEF_V2);
    const added = Array.from(diff.querySelectorAll('[data-diff="add"]')).map((n) => n.textContent ?? '');
    expect(added.some((t) => t.includes('get_order'))).toBe(true);
    expect(diff.querySelectorAll('[data-diff="del"]').length).toBe(0);
  });

  it('says so when two versions have the same manifest', async () => {
    const client = fakeDefinitionsClient();
    client.getVersion.mockImplementation(async (id: string) => {
      const { versionRecord } = await import('@/shared/test/connectorFrameworkFixtures');
      return versionRecord({ definitionVersionId: id });
    });
    mount(client);
    expect(await screen.findByText('These two versions have the same manifest.')).toBeInTheDocument();
  });
});

describe('DefinitionDetail: destructive actions ask first', () => {
  it('deprecates only after a confirmation', async () => {
    const client = mount();
    fireEvent.click(await screen.findByRole('button', { name: 'Deprecate version 1' }));
    const dialog = await screen.findByRole('dialog');
    fireEvent.click(within(dialog).getByRole('button', { name: 'Cancel' }));
    expect(client.deprecateVersion).not.toHaveBeenCalled();
    fireEvent.click(screen.getByRole('button', { name: 'Deprecate version 1' }));
    fireEvent.click(within(await screen.findByRole('dialog')).getByRole('button', { name: 'Deprecate' }));
    await waitFor(() => expect(client.deprecateVersion).toHaveBeenCalledWith(DEF_V1));
  });

  it('archives a version only after a confirmation that names the consequence', async () => {
    const client = mount();
    fireEvent.click(await screen.findByRole('button', { name: 'Archive version 1' }));
    const dialog = await screen.findByRole('dialog');
    expect(dialog).toHaveTextContent(/stop running/);
    expect(client.archiveVersion).not.toHaveBeenCalled();
    fireEvent.click(within(dialog).getByRole('button', { name: 'Archive version' }));
    await waitFor(() => expect(client.archiveVersion).toHaveBeenCalledWith(DEF_V1));
  });

  it('archives the whole definition only after a confirmation', async () => {
    const client = mount();
    fireEvent.click(await screen.findByRole('button', { name: 'Archive definition' }));
    const dialog = await screen.findByRole('dialog');
    expect(client.archiveDefinition).not.toHaveBeenCalled();
    fireEvent.click(within(dialog).getByRole('button', { name: 'Archive definition' }));
    await waitFor(() => expect(client.archiveDefinition).toHaveBeenCalledWith(DEF_ID));
  });
});

describe('DefinitionDetail: export', () => {
  it('downloads the manifest as a JSON file named from the key and the number', async () => {
    const client = mount();
    fireEvent.click(await screen.findByRole('button', { name: 'Export version 1' }));
    await waitFor(() => expect(saveJsonText).toHaveBeenCalledWith('orders_api-v1.json', '{\n  "manifestVersion": 1\n}'));
    expect(client.exportVersion).toHaveBeenCalledWith(DEF_V1);
  });
});

describe('DefinitionDetail: draft editor', () => {
  it('edits the draft in the form and sends the manifest, with no side effect field anywhere', async () => {
    const client = mount();
    const name = (await screen.findByLabelText('Display name')) as HTMLInputElement;
    await waitFor(() => expect(name.value).toBe('Orders API'));
    expect(screen.queryByText(/side effect/i)).not.toBeInTheDocument();
    fireEvent.change(name, { target: { value: 'Orders API v2' } });
    fireEvent.change(screen.getByLabelText('Operation 2 path'), { target: { value: '/orders/{id}/detail' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save draft' }));
    await waitFor(() => expect(client.saveDraft).toHaveBeenCalled());
    const [id, manifest] = client.saveDraft.mock.calls[0] as [string, { display: { name: string }; operations: { http: { path: string } }[] }];
    expect(id).toBe(DEF_ID);
    expect(manifest.display.name).toBe('Orders API v2');
    expect(manifest.operations[1].http.path).toBe('/orders/{id}/detail');
    expect(JSON.stringify(manifest)).not.toContain('sideEffect');
    expect(await screen.findByText('Draft saved.')).toBeInTheDocument();
  });

  it('offers the databaseLogin auth type, sets its placement and notes the HTTP engine refuses it', async () => {
    const client = mount();
    const auth = (await screen.findByLabelText('Authentication type')) as HTMLSelectElement;
    expect(Array.from(auth.options).map((o) => o.value)).toContain('databaseLogin');
    expect(screen.queryByTestId('auth-database-login-note')).not.toBeInTheDocument();
    fireEvent.change(auth, { target: { value: 'databaseLogin' } });
    expect(screen.getByTestId('auth-database-login-note')).toHaveTextContent('The HTTP engine refuses this; it is for the relational engine.');
    fireEvent.click(screen.getByRole('button', { name: 'Save draft' }));
    await waitFor(() => expect(client.saveDraft).toHaveBeenCalled());
    const manifest = client.saveDraft.mock.calls[0][1] as { auth: { type: string; placement: { in: string } } };
    expect(manifest.auth).toMatchObject({ type: 'databaseLogin', placement: { in: 'database-login' } });
  });

  it('shows the same manifest in the JSON view and blocks Save when the text is not a JSON object', async () => {
    mount();
    await screen.findByLabelText('Display name');
    fireEvent.click(screen.getByRole('button', { name: 'JSON' }));
    const area = (await screen.findByLabelText('Manifest (JSON)')) as HTMLTextAreaElement;
    expect(area.value).toContain('"get_order"');
    fireEvent.change(area, { target: { value: '{ not json' } });
    expect(screen.getByText('This is not valid JSON for an object.')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Save draft' })).toBeDisabled();
  });

  it('lists each invalid path when the server refuses a draft', async () => {
    const err = new ApiError('Invalid', 400, 'validation', 'DEFINITION_INVALID');
    err.errors = [{ code: 'METHOD', path: '$.operations[1].http.method', message: 'Only GET and HEAD are allowed' }];
    mount(fakeDefinitionsClient({ saveDraft: vi.fn().mockRejectedValue(err) }));
    const name = (await screen.findByLabelText('Display name')) as HTMLInputElement;
    await waitFor(() => expect(name.value).toBe('Orders API'));
    fireEvent.change(name, { target: { value: 'Changed' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save draft' }));
    expect(await screen.findByText('$.operations[1].http.method')).toBeInTheDocument();
    expect(screen.getByText(/Only GET and HEAD are allowed/)).toBeInTheDocument();
  });
});

describe('DefinitionDetail: C16 plain text', () => {
  it('shows a Markdown or markup description literally', async () => {
    const hostile = { ...DEFINITION, displayName: '<b>Bold</b> name', description: '# Heading\n**bold** <script>alert(1)</script>' };
    const { container } = (() => {
      const client = fakeDefinitionsClient({ getDefinition: vi.fn().mockResolvedValue({ ...DEFINITION_DETAIL, definition: hostile }) });
      renderFramework(<DefinitionDetail definitionId={DEF_ID} onBack={() => {}} />, { codes: VIEW, clients: { connectorDefinitionsClient: client } });
      return { container: document.body };
    })();
    expect(await screen.findByRole('heading', { level: 2 })).toHaveTextContent('<b>Bold</b> name');
    expect(container.querySelector('h2 b')).toBeNull();
    expect(container.querySelector('script')).toBeNull();
    expect(screen.getByText(/# Heading/)).toBeInTheDocument();
  });

describe('DefinitionDetail: wizard-owned definitions', () => {
  const OWNED_DETAIL = { ...DEFINITION_DETAIL, definition: { ...DEFINITION, ownerConnectionId: 'c0000000-0000-0000-0000-000000000001' } };

  it('hides Import and makes the editor read-only, pointing to the connection', async () => {
    mount(fakeDefinitionsClient({ getDefinition: vi.fn().mockResolvedValue(OWNED_DETAIL) }));
    expect(await screen.findByText(/This definition belongs to a connection, so it cannot be changed here/)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Import into this definition' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Save draft' })).not.toBeInTheDocument();
  });

  it('keeps Import for a legacy definition', async () => {
    mount();
    expect(await screen.findByRole('button', { name: 'Import into this definition' })).toBeInTheDocument();
  });

  it('words a 409 USE_CONNECTION_WIZARD on save in plain words, never the code', async () => {
    mount(fakeDefinitionsClient({ saveDraft: vi.fn().mockRejectedValue(new ApiError('This definition belongs to a connection.', 409, 'unknown', 'USE_CONNECTION_WIZARD')) }));
    const name = (await screen.findByLabelText('Display name')) as HTMLInputElement;
    await waitFor(() => expect(name.value).toBe('Orders API'));
    fireEvent.change(name, { target: { value: 'Changed' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save draft' }));
    expect(await screen.findByText(/belongs to a connection, so it cannot be changed here/)).toBeInTheDocument();
    expect(screen.queryByText(/USE_CONNECTION_WIZARD/)).not.toBeInTheDocument();
  });
});

});
