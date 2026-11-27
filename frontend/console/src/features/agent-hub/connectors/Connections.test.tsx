/**
 * File: Connections.test.tsx
 * Added 2026-11-18 (build-connector-framework). Component tests for the connections list, the create dialog, one
 * connection and the Test connection panel with the narrow clients faked: loading, empty, error and 403 states; the
 * Active revision marked as the one tools use; create sends the binding and the revision content with the credential as
 * NAMES only; the 1 to 1,000 cap; save draft, activate (maker-checker message), discard and archive (each confirmed); and
 * the test: request, poll until Completed or Expired, one plain-language message per result code, and the 409 and 429
 * refusals.
 */
import { fireEvent, screen, waitFor, within } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import { ApiError } from '@/shared/api/errors';
import { PERMISSIONS } from '@/features/auth/permissions';
import { CONNECTION, CONNECTION_DETAIL, CONN_ID, DEF_ID, DEF_V1, REV_1, REV_2, TEST_ID, connectionTest, fakeConnectionsClient, fakeDefinitionsClient, renderFramework } from '@/shared/test/connectorFrameworkFixtures';
import { ConnectionDetail } from './ConnectionDetail';
import { ConnectionTestPanel } from './ConnectionTestPanel';
import { ConnectionsSection } from './ConnectionsSection';

const VIEW = [PERMISSIONS.agentsView];
const MANAGE = [PERMISSIONS.agentsView, PERMISSIONS.connectorsManage];
const PUBLISH = [...MANAGE, PERMISSIONS.connectorsPublish];

describe('ConnectionsSection', () => {
  /** Mounts the list. */
  function mount(client = fakeConnectionsClient(), codes: readonly string[] = VIEW, onOpen = vi.fn()) {
    renderFramework(<ConnectionsSection onOpen={onOpen} />, { codes, clients: { connectionsClient: client } });
    return { client, onOpen };
  }

  it('says it is loading', () => {
    mount(fakeConnectionsClient({ listConnections: vi.fn().mockReturnValue(new Promise(() => {})) }));
    expect(screen.getByRole('status')).toHaveTextContent('Loading connections');
  });

  it('shows an empty state', async () => {
    mount(fakeConnectionsClient({ listConnections: vi.fn().mockResolvedValue([]) }), MANAGE);
    expect(await screen.findByText('No connections yet')).toBeInTheDocument();
  });

  it('shows an error with Retry for a server error (500)', async () => {
    mount(fakeConnectionsClient({ listConnections: vi.fn().mockRejectedValue(new ApiError('Server error', 500, 'unknown')) }));
    expect(await screen.findByText('Could not load connections')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Retry' })).toBeInTheDocument();
  });

  it('shows a permission note for a 403', async () => {
    mount(fakeConnectionsClient({ listConnections: vi.fn().mockRejectedValue(new ApiError('Forbidden', 403, 'forbidden')) }));
    expect(await screen.findByText(/You do not have permission to view connections/)).toBeInTheDocument();
  });

  it('lists connections, saying which are not active yet, and opens one', async () => {
    const draftOnly = { ...CONNECTION, connectionId: 'c2', name: 'Orders staging', activeRevisionId: null };
    const { onOpen } = mount(fakeConnectionsClient({ listConnections: vi.fn().mockResolvedValue([CONNECTION, draftOnly]) }));
    const active = await screen.findByTestId(`connection-${CONN_ID}`);
    expect(within(active).getByText('Active')).toBeInTheDocument();
    expect(within(screen.getByTestId('connection-c2')).getByText(/Not active yet/)).toBeInTheDocument();
    fireEvent.click(within(active).getByRole('button', { name: 'Open connection Orders production' }));
    expect(onOpen).toHaveBeenCalledWith(CONN_ID);
  });

  it('hides New connection from a viewer', async () => {
    mount(fakeConnectionsClient(), VIEW);
    await screen.findByText('Orders production');
    expect(screen.queryByRole('button', { name: 'New connection from a definition' })).not.toBeInTheDocument();
  });

  it('states the vault note and the scope name rule, and refuses a bad scope name before sending', async () => {
    const { client } = mount(fakeConnectionsClient(), MANAGE);
    fireEvent.click(await screen.findByRole('button', { name: 'New connection from a definition' }));
    const dialog = await screen.findByRole('dialog');
    expect(within(dialog).getByText(/The secret lives in the vault, never here. This only names the credential scope. Scope names are bound to your tenant./)).toBeInTheDocument();
    expect(within(dialog).getByText('Letters, digits and inner hyphens, 1 to 40 characters.')).toBeInTheDocument();
    fireEvent.change(within(dialog).getByLabelText('Credential target type'), { target: { value: 'HttpApi' } });
    fireEvent.change(within(dialog).getByLabelText('Credential scope name'), { target: { value: 'orders_read' } });
    expect(within(dialog).getByRole('alert')).toHaveTextContent('letters, digits and inner hyphens only');
    fireEvent.click(within(dialog).getByRole('button', { name: 'Create connection' }));
    expect(client.createConnection).not.toHaveBeenCalled();
  });

  it('creates a connection from a published definition, sending names only and the cap', async () => {
    const { client, onOpen } = mount(fakeConnectionsClient(), MANAGE);
    fireEvent.click(await screen.findByRole('button', { name: 'New connection from a definition' }));
    const dialog = await screen.findByRole('dialog');
    expect(dialog.querySelector('input[type="password"]')).toBeNull();
    fireEvent.click(within(dialog).getByRole('button', { name: 'Create connection' }));
    expect(await within(dialog).findByText('Choose a definition.')).toBeInTheDocument();
    expect(client.createConnection).not.toHaveBeenCalled();

    await within(dialog).findByRole('option', { name: 'Orders API (orders_api)' });
    fireEvent.change(within(dialog).getByLabelText('Definition'), { target: { value: DEF_ID } });
    fireEvent.change(within(dialog).getByLabelText('Name'), { target: { value: 'Orders prod' } });
    fireEvent.change(within(dialog).getByLabelText('Base URL'), { target: { value: 'https://api.example.com/v1' } });
    fireEvent.change(await within(dialog).findByLabelText('region (required)'), { target: { value: 'eu' } });
    fireEvent.change(within(dialog).getByLabelText('pageSize'), { target: { value: '50' } });
    fireEvent.change(within(dialog).getByLabelText('Credential target type'), { target: { value: 'HttpApi' } });
    fireEvent.change(within(dialog).getByLabelText('Credential scope name'), { target: { value: 'orders-read' } });
    fireEvent.change(within(dialog).getByLabelText('Max records per call (1 to 1,000)'), { target: { value: '250' } });
    fireEvent.click(within(dialog).getByRole('button', { name: 'Create connection' }));
    await waitFor(() => expect(client.createConnection).toHaveBeenCalled());
    expect(client.createConnection.mock.calls[0][0]).toEqual({
      definitionId: DEF_ID,
      name: 'Orders prod',
      description: '',
      baseUrl: 'https://api.example.com/v1',
      parameters: { region: 'eu', pageSize: 50 },
      credentialTargetType: 'HttpApi',
      credentialScopeName: 'orders-read',
      maxRecordsPerCall: 250,
    });
    await waitFor(() => expect(onOpen).toHaveBeenCalledWith(CONN_ID));
  });

  it('refuses a cap above 1,000, a missing required parameter and a half-filled credential before sending', async () => {
    const { client } = mount(fakeConnectionsClient(), MANAGE);
    fireEvent.click(await screen.findByRole('button', { name: 'New connection from a definition' }));
    const dialog = await screen.findByRole('dialog');
    await within(dialog).findByRole('option', { name: 'Orders API (orders_api)' });
    fireEvent.change(within(dialog).getByLabelText('Definition'), { target: { value: DEF_ID } });
    fireEvent.change(within(dialog).getByLabelText('Name'), { target: { value: 'Orders prod' } });
    fireEvent.change(within(dialog).getByLabelText('Base URL'), { target: { value: 'https://api.example.com/v1' } });
    await within(dialog).findByLabelText('region (required)');
    fireEvent.change(within(dialog).getByLabelText('Credential scope name'), { target: { value: 'orders-read' } });
    fireEvent.change(within(dialog).getByLabelText('Max records per call (1 to 1,000)'), { target: { value: '1001' } });
    fireEvent.click(within(dialog).getByRole('button', { name: 'Create connection' }));
    expect(await within(dialog).findByText('Parameter "region" is required.')).toBeInTheDocument();
    expect(within(dialog).getByText(/must both be filled in, or both left empty/)).toBeInTheDocument();
    expect(within(dialog).getByText(/whole number from 1 to 1,000/)).toBeInTheDocument();
    expect(client.createConnection).not.toHaveBeenCalled();
  });
});

describe('ConnectionDetail', () => {
  /** Mounts the detail. */
  function mount(client = fakeConnectionsClient(), codes: readonly string[] = PUBLISH) {
    renderFramework(<ConnectionDetail connectionId={CONN_ID} onBack={() => {}} pollMs={5} />, {
      codes,
      clients: { connectionsClient: client, connectorDefinitionsClient: fakeDefinitionsClient() },
    });
    return client;
  }

  it('says it is loading, and shows error and 403 states', async () => {
    mount(fakeConnectionsClient({ getConnection: vi.fn().mockReturnValue(new Promise(() => {})) }));
    expect(screen.getByRole('status')).toHaveTextContent('Loading this connection');
  });

  it('shows an error with Retry', async () => {
    mount(fakeConnectionsClient({ getConnection: vi.fn().mockRejectedValue(new ApiError('Server error', 500, 'unknown')) }));
    expect(await screen.findByText('Could not load this connection')).toBeInTheDocument();
  });

  it('shows a permission note for a 403', async () => {
    mount(fakeConnectionsClient({ getConnection: vi.fn().mockRejectedValue(new ApiError('Forbidden', 403, 'forbidden')) }));
    expect(await screen.findByText(/You do not have permission to view this connection/)).toBeInTheDocument();
  });

  it('marks the Active revision as the one tools use', async () => {
    mount();
    fireEvent.click(await screen.findByRole('tab', { name: 'History' }));
    const active = await screen.findByTestId('revision-1');
    expect(active).toHaveAttribute('data-active', 'true');
    expect(within(active).getByText('In use by tools')).toBeInTheDocument();
    expect(screen.getByTestId('revision-2')).not.toHaveAttribute('data-active');
    expect(within(screen.getByTestId('revision-2')).getByText('Draft')).toBeInTheDocument();
  });

  it('warns when no revision is Active', async () => {
    const detail = { connection: { ...CONNECTION, activeRevisionId: null }, revisions: [CONNECTION_DETAIL.revisions[0]] };
    mount(fakeConnectionsClient({ getConnection: vi.fn().mockResolvedValue(detail) }));
    expect(await screen.findByTestId('connection-info-line')).toHaveTextContent(/Not active yet/);
  });

  it('saves a draft revision with the form values and names only', async () => {
    const client = mount();
    const cap = (await screen.findByLabelText('Max records per call (1 to 1,000)')) as HTMLInputElement;
    await waitFor(() => expect(cap.value).toBe('200'));
    fireEvent.change(cap, { target: { value: '300' } });
    await screen.findByLabelText('region (required)');
    fireEvent.click(screen.getByRole('button', { name: 'Save draft' }));
    await waitFor(() => expect(client.saveDraft).toHaveBeenCalled());
    expect(client.saveDraft).toHaveBeenCalledWith(CONN_ID, { baseUrl: 'https://api.example.com/v1', parameters: { region: 'eu' }, credentialTargetType: 'HttpApi', credentialScopeName: 'orders-read', maxRecordsPerCall: 300 });
    expect(await screen.findByText('Draft saved.')).toBeInTheDocument();
  });

  it('does not send a cap above 1,000', async () => {
    const client = mount();
    const cap = (await screen.findByLabelText('Max records per call (1 to 1,000)')) as HTMLInputElement;
    await waitFor(() => expect(cap.value).toBe('200'));
    fireEvent.change(cap, { target: { value: '5000' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save draft' }));
    expect(await screen.findByText(/whole number from 1 to 1,000/)).toBeInTheDocument();
    expect(client.saveDraft).not.toHaveBeenCalled();
  });

  it('activates the draft with its row version after a confirmation', async () => {
    const client = mount();
    const activate = await screen.findByRole('button', { name: 'Activate version 2' });
    await waitFor(() => expect(activate).toBeEnabled());
    fireEvent.click(activate);
    expect(client.activateRevision).not.toHaveBeenCalled();
    fireEvent.click(within(await screen.findByRole('dialog')).getByRole('button', { name: 'Activate' }));
    await waitFor(() => expect(client.activateRevision).toHaveBeenCalledWith(REV_2, '00000000000000D2'));
  });

  it('says another person must activate when the server refuses the author (MAKER_CHECKER)', async () => {
    const activateRevision = vi.fn().mockRejectedValue(new ApiError('Forbidden', 403, 'forbidden', 'MAKER_CHECKER'));
    mount(fakeConnectionsClient({ activateRevision }));
    const activate = await screen.findByRole('button', { name: 'Activate version 2' });
    await waitFor(() => expect(activate).toBeEnabled());
    fireEvent.click(activate);
    fireEvent.click(within(await screen.findByRole('dialog')).getByRole('button', { name: 'Activate' }));
    expect(await screen.findByText('Another person with publish rights must activate this revision.')).toBeInTheDocument();
  });

  it('discards the draft and archives the connection only after a confirmation', async () => {
    const client = mount();
    fireEvent.click(await screen.findByRole('button', { name: 'Discard draft' }));
    fireEvent.click(within(await screen.findByRole('dialog')).getByRole('button', { name: 'Cancel' }));
    expect(client.discardDraft).not.toHaveBeenCalled();
    fireEvent.click(screen.getByRole('button', { name: 'Discard draft' }));
    fireEvent.click(within(await screen.findByRole('dialog')).getByRole('button', { name: 'Discard draft' }));
    await waitFor(() => expect(client.discardDraft).toHaveBeenCalledWith(CONN_ID));

    fireEvent.click(await screen.findByRole('button', { name: 'Archive connection' }));
    const dialog = await screen.findByRole('dialog');
    expect(dialog).toHaveTextContent(/kill switch/);
    expect(client.archiveConnection).not.toHaveBeenCalled();
    fireEvent.click(within(dialog).getByRole('button', { name: 'Archive connection' }));
    await waitFor(() => expect(client.archiveConnection).toHaveBeenCalledWith(CONN_ID));
  });

  it('renames with the name and description only', async () => {
    const client = mount();
    fireEvent.change(await screen.findByLabelText('Name'), { target: { value: 'Orders prod 2' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save name' }));
    await waitFor(() => expect(client.updateConnection).toHaveBeenCalledWith(CONN_ID, { name: 'Orders prod 2', description: 'The live orders service' }));
  });

  it('shows a viewer the connection read-only', async () => {
    mount(fakeConnectionsClient(), VIEW);
    await screen.findByTestId('connection-info-line');
    expect(screen.getAllByText(/needs permission to manage connectors/).length).toBeGreaterThan(0);
    expect(screen.queryByRole('button', { name: /Save draft|Discard draft|Archive connection|Test connection|Activate/ })).not.toBeInTheDocument();
  });

  it('shows markup in a name as literal text', async () => {
    const hostile = { connection: { ...CONNECTION, name: '<img src=x onerror="alert(1)">', description: '**bold**' }, revisions: CONNECTION_DETAIL.revisions };
    mount(fakeConnectionsClient({ getConnection: vi.fn().mockResolvedValue(hostile) }), VIEW);
    expect(await screen.findByRole('heading', { level: 1 })).toHaveTextContent('<img src=x onerror="alert(1)">');
    expect(document.body.querySelector('img')).toBeNull();
    expect(screen.getByText(/\*\*bold\*\*/)).toBeInTheDocument();
  });
});

describe('ConnectionTestPanel', () => {
  /** Mounts the panel with the sample revisions. */
  function mount(client = fakeConnectionsClient(), codes: readonly string[] = MANAGE) {
    renderFramework(<ConnectionTestPanel connectionId={CONN_ID} revisions={CONNECTION_DETAIL.revisions} pollMs={5} />, { codes, clients: { connectionsClient: client } });
    return client;
  }

  it('requests a test of the Active revision, then polls through Pending and Running to OK and stops', async () => {
    const getTest = vi
      .fn()
      .mockResolvedValueOnce(connectionTest({ status: 'Running' }))
      .mockResolvedValue(connectionTest({ status: 'Completed', resultCode: 'OK', httpStatus: 200, elapsedMs: 120 }));
    const client = mount(fakeConnectionsClient({ getTest }));
    fireEvent.click(screen.getByRole('button', { name: 'Test connection' }));
    expect(await screen.findByText('Waiting for a test runner to pick this up…')).toBeInTheDocument();
    expect(client.requestTest).toHaveBeenCalledWith(CONN_ID, REV_1);
    expect(await screen.findByText('Testing the connection…')).toBeInTheDocument();
    const outcome = await screen.findByTestId('test-outcome');
    expect(outcome).toHaveAttribute('data-tone', 'success');
    expect(outcome).toHaveTextContent('Connection OK');
    expect(outcome).toHaveTextContent('HTTP 200');
    expect(outcome).toHaveTextContent('120 ms');
    expect(getTest).toHaveBeenCalledWith(CONN_ID, TEST_ID);
    const calls = getTest.mock.calls.length;
    await new Promise((r) => setTimeout(r, 60));
    expect(getTest.mock.calls.length).toBe(calls);
  });

  it('stops polling when it unmounts while the test is Running (getTest is not called again)', async () => {
    const getTest = vi.fn().mockResolvedValue(connectionTest({ status: 'Running' }));
    const client = fakeConnectionsClient({ getTest });
    const view = renderFramework(<ConnectionTestPanel connectionId={CONN_ID} revisions={CONNECTION_DETAIL.revisions} pollMs={5} />, { codes: MANAGE, clients: { connectionsClient: client } });
    fireEvent.click(screen.getByRole('button', { name: 'Test connection' }));
    expect(await screen.findByText('Testing the connection…')).toBeInTheDocument();
    await waitFor(() => expect(getTest).toHaveBeenCalled());
    view.unmount();
    const calls = getTest.mock.calls.length;
    await new Promise((r) => setTimeout(r, 80));
    expect(getTest.mock.calls.length).toBe(calls);
  });

  it.each([
    ['HOST_NOT_ALLOWED', /always refused/],
    ['PRIVATE_ADDRESS', /private or internal network address/],
    ['DNS_FAILED', /host name could not be found/],
    ['CONNECT_FAILED', /Could not connect to the server/],
    ['TLS_FAILED', /secure connection failed/],
    ['TIMEOUT', /did not answer in time/],
    ['HTTP_STATUS', /reachable but answered with an error status \(HTTP 503\)/],
    ['REDIRECT_NOT_FOLLOWED', /Redirects are not followed/],
  ] as const)('explains the result code %s in plain words', async (code, message) => {
    const getTest = vi.fn().mockResolvedValue(connectionTest({ status: 'Completed', resultCode: code, httpStatus: code === 'HTTP_STATUS' ? 503 : null, elapsedMs: 30 }));
    mount(fakeConnectionsClient({ getTest }));
    fireEvent.click(screen.getByRole('button', { name: 'Test connection' }));
    const outcome = await screen.findByTestId('test-outcome');
    expect(outcome).toHaveAttribute('data-tone', 'failure');
    expect(outcome).toHaveTextContent('Connection test failed');
    expect(outcome).toHaveTextContent(message);
    expect(outcome).not.toHaveTextContent(code);
  });

  it('shows Expired as its own outcome, not a failure', async () => {
    const getTest = vi.fn().mockResolvedValue(connectionTest({ status: 'Expired' }));
    mount(fakeConnectionsClient({ getTest }));
    fireEvent.click(screen.getByRole('button', { name: 'Test connection' }));
    const outcome = await screen.findByTestId('test-outcome');
    expect(outcome).toHaveAttribute('data-tone', 'expired');
    expect(outcome).toHaveTextContent('The test expired');
  });

  it('words a test already open (409) and the rate limit (429)', async () => {
    const requestTest = vi.fn().mockRejectedValueOnce(new ApiError('Open', 409, 'already-resolved')).mockRejectedValueOnce(new ApiError('Slow down', 429, 'unknown'));
    mount(fakeConnectionsClient({ requestTest }));
    fireEvent.click(screen.getByRole('button', { name: 'Test connection' }));
    expect(await screen.findByText('A test for this connection is already running. Wait for it to finish.')).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Test connection' }));
    expect(await screen.findByText(/Too many requests just now/)).toBeInTheDocument();
  });

  it('can test a draft revision chosen from the list', async () => {
    const client = mount();
    fireEvent.change(screen.getByLabelText('Revision to test'), { target: { value: REV_2 } });
    fireEvent.click(screen.getByRole('button', { name: 'Test connection' }));
    await waitFor(() => expect(client.requestTest).toHaveBeenCalledWith(CONN_ID, REV_2));
  });

  it('offers no button without connectors.manage', () => {
    mount(fakeConnectionsClient(), VIEW);
    expect(screen.queryByRole('button', { name: 'Test connection' })).not.toBeInTheDocument();
    expect(screen.getByText(/Testing needs permission to manage connectors/)).toBeInTheDocument();
  });
});

// Keep the imports that name fixtures used only for their ids referenced.
void DEF_V1;
