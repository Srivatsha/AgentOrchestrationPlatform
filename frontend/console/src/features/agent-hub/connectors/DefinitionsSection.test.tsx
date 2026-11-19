/**
 * File: DefinitionsSection.test.tsx
 * Added 2026-11-18 (build-connector-framework). Component tests for the connector definitions list, the create dialog and
 * the import dialog with the narrow definitions client faked: loading, empty, error and 403 states; the table and its
 * filters; permission-gated actions; create sends identity fields only; the import result (hint, skipped operations,
 * warnings) is shown before the user continues; manifest problems and the 2 MiB limit are worded; and C16: display text
 * is rendered as text (an `<img onerror>` or Markdown string shows literally) and an icon key outside the fixed list
 * draws the default icon.
 */
import { fireEvent, screen, waitFor, within } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import { ApiError } from '@/shared/api/errors';
import { PERMISSIONS } from '@/features/auth/permissions';
import { DEFINITION, DEF_ID, fakeDefinitionsClient, renderFramework } from '@/shared/test/connectorFrameworkFixtures';
import { DefinitionsSection } from './DefinitionsSection';

const VIEW = [PERMISSIONS.agentsView];
const MANAGE = [PERMISSIONS.agentsView, PERMISSIONS.connectorsManage];

/** Mounts the list with a client and permission set. */
function mount(client = fakeDefinitionsClient(), codes: readonly string[] = VIEW, onOpen = vi.fn()) {
  const view = renderFramework(<DefinitionsSection onOpen={onOpen} />, { codes, clients: { connectorDefinitionsClient: client } });
  return { client, onOpen, ...view };
}

describe('DefinitionsSection: states', () => {
  it('says it is loading', () => {
    mount(fakeDefinitionsClient({ listDefinitions: vi.fn().mockReturnValue(new Promise(() => {})) }));
    expect(screen.getByRole('status')).toHaveTextContent('Loading connector definitions');
  });

  it('shows an empty state, with a hint to create or import for those who can manage', async () => {
    mount(fakeDefinitionsClient({ listDefinitions: vi.fn().mockResolvedValue([]) }), MANAGE);
    expect(await screen.findByText('No connector definitions yet')).toBeInTheDocument();
    expect(screen.getByText(/Create one, or import an OpenAPI file/)).toBeInTheDocument();
  });

  it('shows an error with Retry that reloads', async () => {
    const listDefinitions = vi.fn().mockRejectedValueOnce(new ApiError('Server error', 500, 'unknown')).mockResolvedValue([DEFINITION]);
    mount(fakeDefinitionsClient({ listDefinitions }));
    expect(await screen.findByText('Could not load connector definitions')).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Retry' }));
    expect(await screen.findByText('Orders API')).toBeInTheDocument();
    expect(listDefinitions).toHaveBeenCalledTimes(2);
  });

  it('shows a permission note for a 403 and no Retry', async () => {
    mount(fakeDefinitionsClient({ listDefinitions: vi.fn().mockRejectedValue(new ApiError('Forbidden', 403, 'forbidden')) }));
    expect(await screen.findByText(/You do not have permission to view connector definitions/)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Retry' })).not.toBeInTheDocument();
  });
});

describe('DefinitionsSection: list and filters', () => {
  it('lists a definition with its status and latest version, and opens it', async () => {
    const { onOpen } = mount();
    const row = await screen.findByTestId('definition-orders_api');
    expect(within(row).getByText('Published')).toBeInTheDocument();
    expect(within(row).getByText(/v1/)).toBeInTheDocument();
    expect(within(row).getByText('(v2 draft)')).toBeInTheDocument();
    fireEvent.click(within(row).getByRole('button', { name: 'Open definition Orders API' }));
    expect(onOpen).toHaveBeenCalledWith(DEF_ID);
  });

  it('offers New definition and Import only with connectors.manage, and asks for archived items only then', async () => {
    const view = mount(fakeDefinitionsClient(), VIEW);
    await screen.findByText('Orders API');
    expect(screen.queryByRole('button', { name: 'New definition' })).not.toBeInTheDocument();
    expect(view.client.listDefinitions).toHaveBeenCalledWith({});
    view.unmount();
    const managed = mount(fakeDefinitionsClient(), MANAGE);
    expect(await screen.findByRole('button', { name: 'New definition' })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Import' })).toBeInTheDocument();
    expect(managed.client.listDefinitions).toHaveBeenCalledWith({ includeArchived: true });
  });

  it('filters by search text and by status, and says when nothing matches', async () => {
    mount(fakeDefinitionsClient({ listDefinitions: vi.fn().mockResolvedValue([DEFINITION, { ...DEFINITION, definitionId: 'x2', key: 'draft_only', displayName: 'Draft only', latestPublishedVersionId: null, latestPublishedVersionNumber: null }]) }));
    await screen.findByText('Orders API');
    fireEvent.change(screen.getByLabelText('Status'), { target: { value: 'draft' } });
    expect(screen.queryByText('Orders API')).not.toBeInTheDocument();
    expect(screen.getByText('Draft only')).toBeInTheDocument();
    fireEvent.change(screen.getByLabelText('Status'), { target: { value: 'all' } });
    fireEvent.change(screen.getByLabelText('Search definitions'), { target: { value: 'zzz' } });
    expect(screen.getByText('No definition matches these filters.')).toBeInTheDocument();
  });
});

describe('DefinitionsSection: C16 safe display', () => {
  it('shows markup and Markdown in a name as literal text and draws no image', async () => {
    const hostile = { ...DEFINITION, displayName: '<img src=x onerror="alert(1)">', description: '**bold** [link](http://evil.example)' };
    const { container } = mount(fakeDefinitionsClient({ listDefinitions: vi.fn().mockResolvedValue([hostile]) }));
    expect(await screen.findByRole('button', { name: /Open definition <img src=x onerror="alert\(1\)">/ })).toHaveTextContent('<img src=x onerror="alert(1)">');
    expect(container.querySelector('img')).toBeNull();
    expect(container.querySelector('a[href="http://evil.example"]')).toBeNull();
  });

  it('draws the default icon for a key outside the fixed list and the mapped icon for a listed key', async () => {
    const odd = { ...DEFINITION, definitionId: 'x3', key: 'odd_icon', displayName: 'Odd icon', iconKey: 'javascript:alert(1)' };
    const { container } = mount(fakeDefinitionsClient({ listDefinitions: vi.fn().mockResolvedValue([DEFINITION, odd]) }));
    await screen.findByText('Odd icon');
    expect(within(screen.getByTestId('definition-odd_icon')).getByText((_, el) => el?.getAttribute('data-icon') === 'generic')).toBeInTheDocument();
    expect(container.querySelector('[data-icon="cloud"]')).not.toBeNull();
    expect(container.querySelector('[data-icon="javascript:alert(1)"]')).toBeNull();
  });
});

describe('DefinitionsSection: create', () => {
  it('needs a valid key and a name, sends identity fields only and opens the new definition', async () => {
    const { client, onOpen } = mount(fakeDefinitionsClient(), MANAGE);
    fireEvent.click(await screen.findByRole('button', { name: 'New definition' }));
    const dialog = await screen.findByRole('dialog');
    const create = within(dialog).getByRole('button', { name: 'Create' });
    expect(create).toBeDisabled();
    fireEvent.change(within(dialog).getByLabelText('Key'), { target: { value: 'Bad Key' } });
    expect(within(dialog).getByText(/Start with a lowercase letter/)).toBeInTheDocument();
    fireEvent.change(within(dialog).getByLabelText('Key'), { target: { value: 'billing_api' } });
    fireEvent.change(within(dialog).getByLabelText('Display name'), { target: { value: 'Billing API' } });
    fireEvent.change(within(dialog).getByLabelText('Icon'), { target: { value: 'database' } });
    expect(create).toBeEnabled();
    fireEvent.click(create);
    await waitFor(() => expect(client.createDefinition).toHaveBeenCalled());
    const body = client.createDefinition.mock.calls[0][0] as Record<string, unknown>;
    expect(body).toEqual({ key: 'billing_api', engine: 'HttpApi', provider: 'generic', displayName: 'Billing API', description: '', iconKey: 'database' });
    expect(Object.keys(body)).not.toContain('tenantId');
    await waitFor(() => expect(onOpen).toHaveBeenCalledWith(DEF_ID));
  });

  it('shows a failure in the dialog and keeps it open', async () => {
    const createDefinition = vi.fn().mockRejectedValue(new ApiError('Key already used', 409, 'already-resolved'));
    mount(fakeDefinitionsClient({ createDefinition }), MANAGE);
    fireEvent.click(await screen.findByRole('button', { name: 'New definition' }));
    const dialog = await screen.findByRole('dialog');
    fireEvent.change(within(dialog).getByLabelText('Key'), { target: { value: 'billing_api' } });
    fireEvent.change(within(dialog).getByLabelText('Display name'), { target: { value: 'Billing API' } });
    fireEvent.click(within(dialog).getByRole('button', { name: 'Create' }));
    expect(await within(dialog).findByText('Key already used')).toBeInTheDocument();
    expect(screen.getByRole('dialog')).toBeInTheDocument();
  });
});

describe('DefinitionsSection: import', () => {
  /** Opens the import dialog and pastes a document for a new definition. */
  async function openAndPaste(client = fakeDefinitionsClient(), onOpen = vi.fn()) {
    mount(client, MANAGE, onOpen);
    fireEvent.click(await screen.findByRole('button', { name: 'Import' }));
    const dialog = await screen.findByRole('dialog');
    fireEvent.change(within(dialog).getByLabelText('Key'), { target: { value: 'orders_import' } });
    fireEvent.change(within(dialog).getByLabelText('Display name'), { target: { value: 'Orders import' } });
    fireEvent.change(within(dialog).getByLabelText('Or paste the text'), { target: { value: '{"openapi":"3.0.0"}' } });
    return { dialog, client, onOpen };
  }

  it('shows the hint, the skipped operations and the warnings before the user continues', async () => {
    const { dialog, client, onOpen } = await openAndPaste();
    fireEvent.click(within(dialog).getByRole('button', { name: 'Import as draft' }));
    const result = await within(dialog).findByTestId('import-result');
    expect(client.importFile).toHaveBeenCalledWith('openapi', '{"openapi":"3.0.0"}', { key: 'orders_import', displayName: 'Orders import', iconKey: 'generic' });
    expect(within(result).getByTestId('import-hint')).toHaveTextContent('https://api.example.com/v1');
    expect(within(result).getByTestId('import-hint')).toHaveTextContent('bearer');
    expect(within(result).getByTestId('import-skipped')).toHaveTextContent('POST /orders');
    expect(within(result).getByTestId('import-skipped')).toHaveTextContent('Only GET and HEAD operations are imported.');
    expect(within(result).getByTestId('import-warnings')).toHaveTextContent('Example values were dropped.');
    expect(within(result).getByText(/Nothing is published yet/)).toBeInTheDocument();
    fireEvent.click(within(result).getByRole('button', { name: 'Open the draft to review it' }));
    expect(onOpen).toHaveBeenCalledWith(DEF_ID);
  });

  it('sends the chosen kind', async () => {
    const { dialog, client } = await openAndPaste();
    fireEvent.change(within(dialog).getByLabelText('File type'), { target: { value: 'postman' } });
    fireEvent.click(within(dialog).getByRole('button', { name: 'Import as draft' }));
    await waitFor(() => expect(client.importFile).toHaveBeenCalled());
    expect(client.importFile.mock.calls[0][0]).toBe('postman');
  });

  it('lists each invalid path of a refused file as text', async () => {
    const err = new ApiError('The request is invalid.', 400, 'validation', 'DEFINITION_INVALID');
    err.errors = [{ code: 'SECRET', path: '$.operations[0].headers', message: 'Contains a secret-like value <b>x</b>' }];
    const { dialog } = await openAndPaste(fakeDefinitionsClient({ importFile: vi.fn().mockRejectedValue(err) }));
    fireEvent.click(within(dialog).getByRole('button', { name: 'Import as draft' }));
    expect(await within(dialog).findByText(/1 problem found/)).toBeInTheDocument();
    expect(within(dialog).getByText('$.operations[0].headers')).toBeInTheDocument();
    expect(within(dialog).getByText(/Contains a secret-like value <b>x<\/b>/)).toBeInTheDocument();
    expect(dialog.querySelector('b')).toBeNull();
  });

  it('words a 413 and blocks a text above 2 MiB before sending', async () => {
    const { dialog, client } = await openAndPaste(fakeDefinitionsClient({ importFile: vi.fn().mockRejectedValue(new ApiError('Too large', 413, 'unknown')) }));
    fireEvent.click(within(dialog).getByRole('button', { name: 'Import as draft' }));
    expect(await within(dialog).findByText(/larger than 2 MiB, so nothing was imported/)).toBeInTheDocument();
    fireEvent.change(within(dialog).getByLabelText('Or paste the text'), { target: { value: 'a'.repeat(2 * 1024 * 1024 + 1) } });
    fireEvent.click(within(dialog).getByRole('button', { name: 'Import as draft' }));
    expect(await within(dialog).findByText(/larger than 2 MiB, so it cannot be imported/)).toBeInTheDocument();
    expect(client.importFile).toHaveBeenCalledTimes(1);
  });

  it('words a 409 USE_CONNECTION_WIZARD from an import into a wizard-owned definition', async () => {
    const { dialog } = await openAndPaste(fakeDefinitionsClient({ importFile: vi.fn().mockRejectedValue(new ApiError('Owned.', 409, 'unknown', 'USE_CONNECTION_WIZARD')) }));
    fireEvent.click(within(dialog).getByRole('button', { name: 'Import as draft' }));
    expect(await within(dialog).findByText(/belongs to a connection, so it cannot be changed here/)).toBeInTheDocument();
  });

  it('words IMPORT_TOO_COMPLEX in plain language without showing the code', async () => {
    const { dialog } = await openAndPaste(fakeDefinitionsClient({ importFile: vi.fn().mockRejectedValue(new ApiError('The collection has too many items.', 400, 'validation', 'IMPORT_TOO_COMPLEX')) }));
    fireEvent.click(within(dialog).getByRole('button', { name: 'Import as draft' }));
    expect(await within(dialog).findByText(/too complex to import/)).toBeInTheDocument();
    expect(within(dialog).queryByText(/IMPORT_TOO_COMPLEX/)).not.toBeInTheDocument();
  });
});
