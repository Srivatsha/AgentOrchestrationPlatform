/**
 * File: ConnectionWizard.test.tsx
 * Added 2026-11-19 (build-connection-wizard). Component tests of the wizard, step by step, with the wizard client faked:
 * the Type step (cards grouped, coming-soon cards visible but not choosable, also from the keyboard), the Details form
 * drawn from the type's schema (REST and a SQL Server card that plugs in through the same contract), its checks, the
 * save on leaving Details (create, then update), the Test step (plain result, the binding-rule "credential not sent" sentence,
 * the rate-limit sentence), Discover (add manually, sample request proposal with tick boxes, import by link) and Review
 * (the tools-after-approval note, Save draft, Submit for approval).
 */
import { fireEvent, screen, waitFor, within } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import { ApiError } from '@/shared/api/errors';
import { PERMISSIONS } from '@/features/auth/permissions';
import { CONN_ID, REV_2, connectionTest, fakeDefinitionsClient, renderFramework } from '@/shared/test/connectorFrameworkFixtures';
import { REST_CARD, SQL_CARD, TYPE_CARDS, fakeScopesClient, fakeWizardClient } from '@/shared/test/connectionWizardFixtures';
import { ConnectionWizard } from './ConnectionWizard';

const MANAGE = [PERMISSIONS.agentsView, PERMISSIONS.connectorsManage];

/** Mounts the wizard. */
function mount(client = fakeWizardClient(), scopes = fakeScopesClient(), onOpenConnection = vi.fn()) {
  renderFramework(<ConnectionWizard onClose={vi.fn()} onOpenConnection={onOpenConnection} pollMs={5} />, { codes: MANAGE, clients: { connectionWizardClient: client, credentialScopesClient: scopes } });
  return { client, onOpenConnection };
}

/** Chooses REST and fills the minimum of Details. */
async function toDetails(opts: { baseUrl?: string } = {}) {
  fireEvent.click(await screen.findByTestId('type-card-rest-api'));
  fireEvent.click(screen.getByRole('button', { name: 'Next' }));
  fireEvent.change(await screen.findByLabelText('Name'), { target: { value: 'Orders prod' } });
  fireEvent.change(screen.getByLabelText('Base URL'), { target: { value: opts.baseUrl ?? 'https://api.example.com/v1' } });
}

/** Saves Details and lands on Test. */
async function toTest() {
  await toDetails();
  fireEvent.click(screen.getByRole('button', { name: 'Save and continue' }));
  await screen.findByTestId('test-step');
}

describe('Type step', () => {
  it('shows the five steps and the cards grouped, with the product name as text', async () => {
    mount();
    expect(await screen.findByTestId('type-step')).toBeInTheDocument();
    const steps = screen.getByRole('list', { name: 'Steps' });
    for (const label of ['1. Type', '2. Details', '3. Test', '4. Discover', '5. Review']) expect(within(steps).getByText(label)).toBeInTheDocument();
    expect(screen.getByText('Databases')).toBeInTheDocument();
    expect(screen.getByText('Files and storage')).toBeInTheDocument();
    expect(screen.getByText('Services')).toBeInTheDocument();
    expect(within(screen.getByTestId('type-card-rest-api')).getByText('REST API')).toBeInTheDocument();
  });

  it('shows a coming-soon card that cannot be chosen, by mouse or keyboard', async () => {
    mount();
    const soon = await screen.findByTestId('type-card-postgresql');
    expect(soon).toHaveAttribute('aria-disabled', 'true');
    expect(within(soon).getByText('Coming soon')).toBeInTheDocument();
    fireEvent.click(soon);
    fireEvent.keyDown(soon, { key: 'Enter' });
    expect(soon).toHaveAttribute('aria-pressed', 'false');
    expect(screen.getByRole('button', { name: 'Next' })).toBeDisabled();
  });

  it('chooses an available type and enables Next', async () => {
    mount();
    fireEvent.click(await screen.findByTestId('type-card-rest-api'));
    expect(screen.getByTestId('type-card-rest-api')).toHaveAttribute('aria-pressed', 'true');
    expect(screen.getByRole('button', { name: 'Next' })).toBeEnabled();
  });

  it('says so when the types cannot be read', async () => {
    mount(fakeWizardClient({ listTypes: vi.fn().mockRejectedValue(new ApiError('Server error', 500, 'unknown')) }));
    expect(await screen.findByText('Could not load the connection types')).toBeInTheDocument();
  });
});

describe('Details step', () => {
  it('draws the form from the schema and says the connection only reads data', async () => {
    mount();
    await toDetails();
    for (const label of ['Name', 'Description', 'Base URL', 'Credential', 'Test request path', 'Records per call']) expect(screen.getByLabelText(label)).toBeInTheDocument();
    expect(screen.getByLabelText('Records per call')).toHaveValue(1000);
    expect(screen.getByText(/only reads data/)).toBeInTheDocument();
    expect(document.querySelector('input[type="password"]')).toBeNull();
  });

  it('draws another engine form from its own schema with no wizard change', async () => {
    mount(fakeWizardClient({ listTypes: vi.fn().mockResolvedValue([SQL_CARD, REST_CARD]) }));
    fireEvent.click(await screen.findByTestId('type-card-sql-server'));
    fireEvent.click(screen.getByRole('button', { name: 'Next' }));
    expect(await screen.findByLabelText('Database')).toBeInTheDocument();
    expect(screen.getByLabelText('Encryption')).toHaveValue('Mandatory');
    expect(screen.getByLabelText('Server')).toBeInTheDocument();
    expect(screen.getByLabelText('Port')).toHaveValue(1433);
  });

  it('refuses a missing name and a bad address before saving', async () => {
    const { client } = mount();
    fireEvent.click(await screen.findByTestId('type-card-rest-api'));
    fireEvent.click(screen.getByRole('button', { name: 'Next' }));
    fireEvent.change(await screen.findByLabelText('Base URL'), { target: { value: 'not a url' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save and continue' }));
    expect(await screen.findByText('Name is required.')).toBeInTheDocument();
    expect(screen.getByText(/Base URL must be a full address/)).toBeInTheDocument();
    expect(client.create).not.toHaveBeenCalled();
  });

  it('refuses an address that carries a password', async () => {
    mount();
    await toDetails({ baseUrl: 'https://user:secret@api.example.com' });
    fireEvent.click(screen.getByRole('button', { name: 'Save and continue' }));
    expect(await screen.findByText(/must not contain a user name or password/)).toBeInTheDocument();
  });

  it('offers credentials by name, says where the credential goes, and asks how it is sent', async () => {
    mount();
    await toDetails();
    const picker = await screen.findByLabelText('Credential');
    await within(picker).findByRole('option', { name: 'legacy-key' });
    fireEvent.change(picker, { target: { value: 'legacy-key' } });
    expect(await screen.findByText(/legacy-key is sent only to the destination of this connection, and only after a second person approves it/)).toBeInTheDocument();
    expect(screen.queryByText(/allowed hosts/i)).toBeNull();
    fireEvent.change(screen.getByLabelText('Sign-in style'), { target: { value: 'apiKey' } });
    expect(screen.getByLabelText('Header name')).toHaveValue('X-Api-Key');
  });

  it('creates the Draft on Save and continue, sending the credential as a NAME only, then updates on the next save', async () => {
    const { client } = mount();
    await toDetails();
    const picker = await screen.findByLabelText('Credential');
    await within(picker).findByRole('option', { name: 'orders-read' });
    fireEvent.change(picker, { target: { value: 'orders-read' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save and continue' }));
    await screen.findByTestId('test-step');
    expect(client.create).toHaveBeenCalledTimes(1);
    expect(client.create.mock.calls[0][0]).toMatchObject({
      typeKey: 'rest-api',
      name: 'Orders prod',
      baseUrl: 'https://api.example.com/v1',
      credentialTargetType: 'HttpApi',
      credentialScopeName: 'orders-read',
      maxRecordsPerCall: 1000,
      auth: { type: 'bearer' },
      operations: [],
    });
    // Back to Details and save again: an update of the same connection.
    fireEvent.click(screen.getByRole('button', { name: 'Back' }));
    fireEvent.click(await screen.findByRole('button', { name: 'Save and continue' }));
    await screen.findByTestId('test-step');
    expect(client.update).toHaveBeenCalledWith(CONN_ID, expect.objectContaining({ name: 'Orders prod' }));
    expect(client.create).toHaveBeenCalledTimes(1);
  });

  it('words a refusal of the save and stays on Details', async () => {
    mount(fakeWizardClient({ create: vi.fn().mockRejectedValue(new ApiError('Conflict', 409, 'unknown', 'CONNECTION_NAME_TAKEN')) }));
    await toDetails();
    fireEvent.click(screen.getByRole('button', { name: 'Save and continue' }));
    expect(await screen.findByText('Not done')).toBeInTheDocument();
    expect(screen.getByTestId('details-step')).toBeInTheDocument();
  });

  it('locks the type once a draft is saved', async () => {
    mount();
    await toTest();
    fireEvent.click(screen.getByRole('button', { name: '1. Type' }));
    expect(await screen.findByText(/The type cannot change once a draft is saved/)).toBeInTheDocument();
  });
});

describe('Test step', () => {
  it('runs a test and words the result in plain language, with a redacted preview', async () => {
    const getTest = vi.fn().mockResolvedValue(connectionTest({ revisionId: REV_2, status: 'Completed', resultCode: 'OK', httpStatus: 200, elapsedMs: 80, credentialMode: 'Used', previewJson: '{"items":["<string>"]}' }));
    const { client } = mount(fakeWizardClient({ getTest }));
    await toTest();
    fireEvent.click(screen.getByRole('button', { name: 'Run test' }));
    expect(await screen.findByText('Connection OK')).toBeInTheDocument();
    expect(client.requestTest).toHaveBeenCalledWith(CONN_ID, { revisionId: REV_2, kind: 'reachability' });
    expect(screen.getByText(/server answered \(HTTP 200\) in 80 ms/)).toBeInTheDocument();
    expect(screen.getByTestId('test-preview')).toBeInTheDocument();
  });

  it('tests the test request path when the form has one', async () => {
    const { client } = mount();
    await toDetails();
    fireEvent.change(screen.getByLabelText('Test request path'), { target: { value: '/health' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save and continue' }));
    await screen.findByTestId('test-step');
    fireEvent.click(screen.getByRole('button', { name: 'Run test' }));
    await waitFor(() => expect(client.requestTest).toHaveBeenCalled());
    expect(client.requestTest.mock.calls[0][1]).toEqual({ revisionId: REV_2, kind: 'testRequest', method: 'GET', path: '/health' });
  });

  it('shows the binding sentence when the credential was not sent', async () => {
    const getTest = vi.fn().mockResolvedValue(connectionTest({ revisionId: REV_2, status: 'Completed', resultCode: 'HTTP_STATUS', httpStatus: 401, elapsedMs: 50, credentialMode: 'HostNotAllowed', credentialMessage: 'The credential orders-read was not sent: it goes only to the server of a connection a second person approved.' }));
    mount(fakeWizardClient({ getTest }));
    await toTest();
    fireEvent.click(screen.getByRole('button', { name: 'Run test' }));
    expect(await screen.findByText('The credential orders-read was not sent: it goes only to the server of a connection a second person approved.')).toBeInTheDocument();
  });

  it('Test step: a retired NoAllowedHosts row shows the binding sentence', async () => {
    const getTest = vi.fn().mockResolvedValue(connectionTest({ revisionId: REV_2, status: 'Completed', resultCode: 'HTTP_STATUS', httpStatus: 401, elapsedMs: 50, credentialMode: 'NoAllowedHosts' }));
    mount(fakeWizardClient({ getTest }));
    await toTest();
    fireEvent.click(screen.getByRole('button', { name: 'Run test' }));
    expect(await screen.findByTestId('credential-message')).toHaveTextContent('Submit this revision for approval to test with the login');
  });

  it('says what is happening while the test is open', async () => {
    const getTest = vi.fn().mockResolvedValue(connectionTest({ revisionId: REV_2, status: 'Running' }));
    mount(fakeWizardClient({ getTest }));
    await toTest();
    fireEvent.click(screen.getByRole('button', { name: 'Run test' }));
    expect(await screen.findByTestId('test-progress')).toHaveTextContent('Waiting for a test runner');
  });

  it('has its own sentence for the rate limit', async () => {
    mount(fakeWizardClient({ requestTest: vi.fn().mockRejectedValue(new ApiError('Too many', 429, 'unknown', 'TEST_RATE_LIMITED')) }));
    await toTest();
    fireEvent.click(screen.getByRole('button', { name: 'Run test' }));
    expect(await screen.findByText(/Too many tests just now\. The limits are 10 per 10 minutes/)).toBeInTheDocument();
  });

  it('lets the user go on without testing', async () => {
    mount();
    await toTest();
    fireEvent.click(screen.getByRole('button', { name: 'Next' }));
    expect(await screen.findByTestId('discover-step')).toBeInTheDocument();
  });
});

describe('Discover and Review steps', () => {
  /** Goes to Discover. */
  async function toDiscover(client = fakeWizardClient()) {
    mount(client);
    await toTest();
    fireEvent.click(screen.getByRole('button', { name: 'Next' }));
    await screen.findByTestId('discover-step');
    return client;
  }

  it('offers the options of the type', async () => {
    await toDiscover();
    for (const label of ['From a sample request', 'Import a spec', 'Add manually']) expect(screen.getByRole('button', { name: new RegExp(label) })).toBeInTheDocument();
  });

  it('adds an operation by hand, checks the rules, and lists it with a tick box', async () => {
    await toDiscover();
    fireEvent.click(screen.getByRole('button', { name: /Add manually/ }));
    fireEvent.change(screen.getByLabelText('Key'), { target: { value: 'Bad Key' } });
    fireEvent.change(screen.getByLabelText('Name'), { target: { value: 'List orders' } });
    fireEvent.click(screen.getByRole('button', { name: 'Add operation' }));
    expect(await screen.findByText(/is not a valid key/)).toBeInTheDocument();
    fireEvent.change(screen.getByLabelText('Key'), { target: { value: 'list_orders' } });
    fireEvent.change(screen.getByLabelText('Path'), { target: { value: '/orders' } });
    fireEvent.click(screen.getByRole('button', { name: 'Add operation' }));
    const list = await screen.findByTestId('chosen-list');
    expect(within(list).getByText('List orders')).toBeInTheDocument();
    fireEvent.click(within(list).getByRole('checkbox', { name: 'List orders is chosen' }));
    expect(screen.queryByTestId('chosen-list')).not.toBeInTheDocument();
  });

  it('proposes an operation from a sample request and adds it when ticked', async () => {
    const proposal = JSON.stringify({ method: 'GET', path: '/orders/{p1}', pathParameters: [{ name: 'p1', type: 'integer' }], queryParameters: [{ name: 'page', type: 'integer' }], responseSchema: { type: 'object' } });
    const getTest = vi.fn().mockResolvedValue(connectionTest({ revisionId: REV_2, kind: 'SampleRequest', status: 'Completed', resultCode: 'OK', httpStatus: 200, elapsedMs: 60, credentialMode: 'NotNeeded', proposalJson: proposal }));
    const client = await toDiscover(fakeWizardClient({ getTest }));
    fireEvent.click(screen.getByRole('button', { name: /From a sample request/ }));
    fireEvent.change(screen.getByLabelText('Sample URL'), { target: { value: 'https://elsewhere.example.com/orders' } });
    fireEvent.click(screen.getByRole('button', { name: 'Fetch sample' }));
    expect(await screen.findByText(/must start with the base URL/)).toBeInTheDocument();
    expect(client.requestTest).not.toHaveBeenCalled();
    fireEvent.change(screen.getByLabelText('Sample URL'), { target: { value: 'https://api.example.com/v1/orders/42?page=1' } });
    fireEvent.click(screen.getByRole('button', { name: 'Fetch sample' }));
    const box = await screen.findByTestId('sample-proposal');
    expect(client.requestTest.mock.calls[0][1]).toEqual({ revisionId: REV_2, kind: 'sampleRequest', method: 'GET', url: 'https://api.example.com/v1/orders/42?page=1' });
    expect(within(box).getByText('GET /orders/{p1}')).toBeInTheDocument();
    expect(within(box).getByText(/p1 \(integer, in the path\), page \(integer, in the query\)/)).toBeInTheDocument();
    fireEvent.click(within(box).getByRole('button', { name: 'Add selected operation' }));
    expect(await screen.findByTestId('chosen-list')).toHaveTextContent('GET /orders/{p1}');
  });

  it('imports a spec by link, lists its operations ticked, and sends the manifest on save', async () => {
    const client = await toDiscover();
    fireEvent.click(screen.getByRole('button', { name: /Import a spec/ }));
    fireEvent.change(screen.getByLabelText('Or a link to a spec'), { target: { value: 'https://api.example.com/openapi.json' } });
    fireEvent.click(screen.getByRole('button', { name: 'Fetch spec' }));
    const list = await screen.findByTestId('imported-list');
    expect(client.importByUrl).toHaveBeenCalledWith({ format: 'openapi', url: 'https://api.example.com/openapi.json', connectionId: CONN_ID });
    expect(within(list).getByText('Example values were dropped.')).toBeInTheDocument();
    fireEvent.click(within(list).getByRole('checkbox', { name: /Get order/ }));
    fireEvent.click(screen.getByRole('button', { name: 'Next' }));
    await screen.findByTestId('review-step');
    fireEvent.click(screen.getByRole('button', { name: 'Save draft' }));
    await waitFor(() => expect(client.update).toHaveBeenCalled());
    const body = client.update.mock.calls.at(-1)?.[1] as { manifest: { operations: { key: string }[] }; operations?: unknown };
    expect(body.manifest.operations.map((o) => o.key)).toEqual(['list_orders']);
    expect(body.operations).toBeUndefined();
  });

  it('importFilePreviewOnly: a file goes to the preview route and never to the persisting import routes', async () => {
    const definitions = fakeDefinitionsClient();
    const client = fakeWizardClient();
    renderFramework(<ConnectionWizard onClose={vi.fn()} onOpenConnection={vi.fn()} pollMs={5} />, { codes: MANAGE, clients: { connectionWizardClient: client, credentialScopesClient: fakeScopesClient(), connectorDefinitionsClient: definitions } });
    await toTest();
    fireEvent.click(screen.getByRole('button', { name: 'Next' }));
    await screen.findByTestId('discover-step');
    fireEvent.click(screen.getByRole('button', { name: /Import a spec/ }));
    const file = new File(['{"openapi":"3.0.0"}'], 'spec.json', { type: 'application/json' });
    fireEvent.change(screen.getByLabelText('Upload a file'), { target: { files: [file] } });
    const list = await screen.findByTestId('imported-list');
    expect(client.previewImport).toHaveBeenCalledWith('openapi', '{"openapi":"3.0.0"}');
    expect(within(list).getByText(/List orders/)).toBeInTheDocument();
    expect(definitions.importFile).not.toHaveBeenCalled();
    expect(definitions.createDefinition).not.toHaveBeenCalled();
    expect(definitions.saveDraft).not.toHaveBeenCalled();
    expect(definitions.getVersion).not.toHaveBeenCalled();
  });

  it('words a refused file preview and keeps nothing', async () => {
    const err = new ApiError('The file is not valid.', 400, 'validation', 'IMPORT_FORMAT_INVALID');
    const client = await toDiscover(fakeWizardClient({ previewImport: vi.fn().mockRejectedValue(err) }));
    fireEvent.click(screen.getByRole('button', { name: /Import a spec/ }));
    fireEvent.change(screen.getByLabelText('Upload a file'), { target: { files: [new File(['x'], 'bad.json')] } });
    await waitFor(() => expect(client.previewImport).toHaveBeenCalled());
    expect(await screen.findByText('Not done')).toBeInTheDocument();
    expect(screen.queryByTestId('imported-list')).not.toBeInTheDocument();
  });

  it('words a refused link import', async () => {
    const getImportJob = vi.fn().mockResolvedValue({ jobId: 'job-1', status: 'Failed', requestedAt: '', completedAt: '', outcomeCode: 'REDIRECT_NOT_FOLLOWED', manifestJson: null, title: null, serverUrl: null, authType: null, warnings: [], skipped: [] });
    await toDiscover(fakeWizardClient({ getImportJob }));
    fireEvent.click(screen.getByRole('button', { name: /Import a spec/ }));
    fireEvent.change(screen.getByLabelText('Or a link to a spec'), { target: { value: 'https://api.example.com/openapi.json' } });
    fireEvent.click(screen.getByRole('button', { name: 'Fetch spec' }));
    expect(await screen.findByText(/redirected somewhere else/)).toBeInTheDocument();
  });

  it('says a type whose discovery has no panel yet shows it when its engine is enabled', async () => {
    const unknown = { ...REST_CARD, typeKey: 'future', discover: [{ key: 'folders', label: 'Folders', description: 'List folders.' }] };
    mount(fakeWizardClient({ listTypes: vi.fn().mockResolvedValue([unknown]) }));
    fireEvent.click(await screen.findByTestId('type-card-future'));
    fireEvent.click(screen.getByRole('button', { name: 'Next' }));
    fireEvent.change(await screen.findByLabelText('Name'), { target: { value: 'Lab' } });
    fireEvent.change(screen.getByLabelText('Base URL'), { target: { value: 'https://a.example.com' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save and continue' }));
    await screen.findByTestId('test-step');
    fireEvent.click(screen.getByRole('button', { name: 'Next' }));
    expect(await screen.findByText(/is shown here once its engine is enabled/)).toBeInTheDocument();
  });

  it('reviews the summary, explains tools come after approval, and saves a draft', async () => {
    const client = await toDiscover();
    fireEvent.click(screen.getByRole('button', { name: 'Next' }));
    const review = await screen.findByTestId('review-step');
    expect(within(review).getByText('Orders prod')).toBeInTheDocument();
    expect(within(review).getByText('https://api.example.com/v1')).toBeInTheDocument();
    expect(within(review).getByText(/Just the base URL/)).toBeInTheDocument();
    expect(within(review).getByText('Tools come after approval')).toBeInTheDocument();
    // The summary is one short list of label and value rows, with a one-sentence lead above it.
    const rows = Array.from(review.querySelectorAll('dt')).map((d) => d.textContent);
    expect(rows).toEqual(['Name', 'Address', 'Credential', 'Will read']);
    expect(within(review).getByText(/Check this over. Submit it when it looks right/)).toBeInTheDocument();
    fireEvent.click(within(review).getByRole('button', { name: 'Save draft' }));
    expect(await within(review).findByText('Draft saved.')).toBeInTheDocument();
    expect(client.submit).not.toHaveBeenCalled();
    expect(client.generateDraftTools).not.toHaveBeenCalled();
  });

  it('submits for approval and opens the connection', async () => {
    const { client, onOpenConnection } = (() => {
      const c = fakeWizardClient();
      const open = vi.fn();
      renderFramework(<ConnectionWizard onClose={vi.fn()} onOpenConnection={open} pollMs={5} />, { codes: MANAGE, clients: { connectionWizardClient: c, credentialScopesClient: fakeScopesClient() } });
      return { client: c, onOpenConnection: open };
    })();
    await toTest();
    fireEvent.click(screen.getByRole('button', { name: 'Next' }));
    await screen.findByTestId('discover-step');
    fireEvent.click(screen.getByRole('button', { name: 'Next' }));
    fireEvent.click(await screen.findByRole('button', { name: 'Submit for approval' }));
    expect(await screen.findByText('Submitted for approval')).toBeInTheDocument();
    expect(client.submit).toHaveBeenCalledWith(CONN_ID);
    expect(screen.getByText(/Another person with publish rights must approve this connection/)).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Open connection' }));
    expect(onOpenConnection).toHaveBeenCalledWith(CONN_ID);
  });

  it('has the same cards the type list returned', () => {
    expect(TYPE_CARDS.filter((c) => c.status === 'available').map((c) => c.typeKey)).toEqual(['rest-api']);
  });
});
