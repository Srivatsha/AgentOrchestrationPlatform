/**
 * File: SqlServerWizard.test.tsx
 * Added 2026-11-19 (build-connection-wizard part B). Component tests of the SQL Server plug-in of the connection wizard, with the
 * wizard client faked: the available SQL Server card draws the schema form (cost limit only for Custom, the trust flag tagged
 * Development only), the first save carries the details only and the save after Discover also carries the discovery, the Test
 * step words every outcome (including the binding-rule sentence for a refused login, the login's warnings and the rate limit), the
 * Discover panel's tick boxes become the keys, a submit without ticks says to choose a table, and Run test with a login submits the Draft early (one click) so the login can be tested. No secret field exists.
 */
import { fireEvent, screen, waitFor, within } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import { ApiError } from '@/shared/api/errors';
import { PERMISSIONS } from '@/features/auth/permissions';
import { CONN_ID, REV_2, renderFramework } from '@/shared/test/connectorFrameworkFixtures';
import { SQL_CARD, discoverJob, fakeScopesClient, fakeWizardClient, relationalJob, signInWithSavedLogin } from '@/shared/test/connectionWizardFixtures';
import { ConnectionWizard } from './ConnectionWizard';

const MANAGE = [PERMISSIONS.agentsView, PERMISSIONS.connectorsManage];

/** Mounts the wizard with the SQL Server card available. */
function mount(over: Parameters<typeof fakeWizardClient>[0] = {}, codes: readonly string[] = MANAGE) {
  const client = fakeWizardClient({ listTypes: vi.fn().mockResolvedValue([SQL_CARD]), ...over });
  renderFramework(<ConnectionWizard onClose={vi.fn()} onOpenConnection={vi.fn()} pollMs={5} />, { codes, clients: { connectionWizardClient: client, credentialScopesClient: fakeScopesClient() } });
  return client;
}

/** Chooses SQL Server and fills the minimum of Details. */
async function toDetails() {
  fireEvent.click(await screen.findByTestId('type-card-sql-server'));
  fireEvent.click(screen.getByRole('button', { name: 'Next' }));
  fireEvent.change(await screen.findByLabelText('Name'), { target: { value: 'Orders DB' } });
  fireEvent.change(screen.getByLabelText('Server'), { target: { value: 'db.example.com' } });
  fireEvent.change(screen.getByLabelText('Database'), { target: { value: 'orders' } });
}

/** Saves Details and lands on Test. */
async function toTest(client: ReturnType<typeof mount>) {
  await toDetails();
  await signInWithSavedLogin('orders-read');
  await screen.findByTestId('relational-test');
  return client;
}

/** Goes on to Discover. */
async function toDiscover(client: ReturnType<typeof mount>) {
  await toTest(client);
  fireEvent.click(screen.getByRole('button', { name: 'Next' }));
  await screen.findByTestId('tables-panel');
}

/** Runs Discover and waits for the list. */
async function discover() {
  fireEvent.click(screen.getByRole('button', { name: 'Discover tables and views' }));
  return screen.findByTestId('tables-list');
}

describe('SQL Server Details', () => {
  it('draws the schema form with the read-only note, no secret field, and hides the cost limit until Custom', async () => {
    mount();
    await toDetails();
    for (const label of ['Name', 'Description', 'Server', 'Port', 'Database', 'Encryption', 'Read intent', 'Query cost limit']) expect(screen.getByLabelText(label)).toBeInTheDocument();
    // The login is asked in the Sign-in step, not here.
    expect(screen.queryByLabelText('Database login')).toBeNull();
    expect(screen.getByLabelText('Port')).toHaveValue(1433);
    expect(screen.getByLabelText('Encryption')).toHaveValue('Mandatory');
    expect(screen.getByText(/It is read-only: tools can read, never write/)).toBeInTheDocument();
    expect(document.querySelector('input[type="password"]')).toBeNull();
    expect(screen.queryByLabelText('Custom cost limit')).toBeNull();
    fireEvent.change(screen.getByLabelText('Query cost limit'), { target: { value: 'Custom' } });
    expect(screen.getByLabelText('Custom cost limit')).toBeInTheDocument();
    fireEvent.change(screen.getByLabelText('Query cost limit'), { target: { value: 'Off' } });
    expect(screen.queryByLabelText('Custom cost limit')).toBeNull();
  });

  it('labels the trust flag Development only', async () => {
    mount();
    await toDetails();
    expect(screen.getByLabelText('Trust the server certificate (Development only)')).not.toBeChecked();
  });

  it('needs a custom limit before saving when the guard is Custom', async () => {
    const client = mount();
    await toDetails();
    fireEvent.change(screen.getByLabelText('Query cost limit'), { target: { value: 'Custom' } });
    fireEvent.click(screen.getByRole('button', { name: 'Next' }));
    expect(await screen.findByText(/custom cost limit must be a whole number from 1 to 10,000/i)).toBeInTheDocument();
    expect(client.create).not.toHaveBeenCalled();
  });

  it('saves the details only on the first save, then the discovery on the save after Discover', async () => {
    const client = mount({ requestRelationalJob: vi.fn().mockResolvedValue(discoverJob()) });
    await toDetails();
    await signInWithSavedLogin('orders-read');
    await screen.findByTestId('relational-test');
    expect(client.create).toHaveBeenCalledTimes(1);
    const first = client.create.mock.calls[0][0];
    expect(first).toMatchObject({ typeKey: 'sql-server', name: 'Orders DB', credentialTargetType: 'Relational', credentialScopeName: 'orders-read', relational: { server: 'db.example.com', port: 1433, database: 'orders', encryptMode: 'Mandatory', costGuardMode: 'Default', costGuardLimit: null } });
    expect(first).not.toHaveProperty('discovery');
    expect(first).not.toHaveProperty('baseUrl');
    fireEvent.click(screen.getByRole('button', { name: 'Next' }));
    await screen.findByTestId('tables-panel');
    await discover();
    fireEvent.click(screen.getByRole('checkbox', { name: 'Offer dbo.orders' }));
    fireEvent.click(screen.getByRole('checkbox', { name: 'Offer sales.v_open' }));
    fireEvent.click(screen.getByRole('button', { name: 'Next' }));
    const review = await screen.findByTestId('review-step');
    expect(within(review).getByText('db.example.com:1433')).toBeInTheDocument();
    expect(within(review).getByText('dbo.orders')).toBeInTheDocument();
    fireEvent.click(within(review).getByRole('button', { name: 'Save draft' }));
    await within(review).findByText('Draft saved.');
    expect(client.update).toHaveBeenCalledTimes(1);
    expect(client.update.mock.calls[0][1]).toMatchObject({ relational: { server: 'db.example.com' }, discovery: { jobId: 'rj-2', keys: ['read_orders', 'read_v_open'] } });
  });
});

describe('SQL Server Test step', () => {
  it('words a successful test with the time', async () => {
    await toTest(mount());
    fireEvent.click(screen.getByRole('button', { name: 'Run test' }));
    const outcome = await screen.findByTestId('relational-outcome');
    expect(outcome).toHaveAttribute('data-tone', 'success');
    expect(within(outcome).getByText(/reached the database in 42 ms/)).toBeInTheDocument();
    expect(screen.queryByTestId('relational-warnings')).toBeNull();
  });

  it('words each warning code plainly', async () => {
    const client = mount({ getRelationalJob: vi.fn().mockResolvedValue(relationalJob({ warningCodes: ['LOGIN_CAN_WRITE', 'LOGIN_IS_SYSADMIN', 'LOGIN_CAN_REACH_OTHER_DATABASES'] })) });
    await toTest(client);
    fireEvent.click(screen.getByRole('button', { name: 'Run test' }));
    const warnings = await screen.findByTestId('relational-warnings');
    expect(within(warnings).getByText('This login can write data. Use a read-only login.')).toBeInTheDocument();
    expect(within(warnings).getByText(/server administrator \(sysadmin\)/)).toBeInTheDocument();
    expect(within(warnings).getByText(/reach other databases/)).toBeInTheDocument();
    expect(client.requestRelationalJob).toHaveBeenCalledWith(CONN_ID, 'test');
  });

  it('explains a refused login with the binding rule and no allowed-hosts link', async () => {
    const client = mount({ getRelationalJob: vi.fn().mockResolvedValue(relationalJob({ status: 'Failed', outcomeCode: 'LOGIN_REFUSED', elapsedMs: null, hostDecision: 'NotListed' })) });
    await toTest(client);
    fireEvent.click(screen.getByRole('button', { name: 'Run test' }));
    const outcome = await screen.findByTestId('relational-outcome');
    expect(outcome).toHaveAttribute('data-code', 'LOGIN_REFUSED');
    expect(within(outcome).getByText(/login orders-read was not sent: this draft is not submitted yet/i)).toBeInTheDocument();
    expect(within(outcome).getByText(/or use a login approved for this server/)).toBeInTheDocument();
    expect(screen.queryByTestId('allowed-hosts-hint')).toBeNull();
    expect(screen.queryByRole('link', { name: /Allowed hosts/ })).toBeNull();
  });

  it.each([
    ['DB_LOGIN_FAILED', /server refused the login/],
    ['DNS_FAILED', /server name was not found/],
    ['SERVER_NOT_ALLOWED', /always refused/],
    ['DATABASE_MISMATCH', /database name does not match/],
  ])('words the %s outcome', async (code, text) => {
    const client = mount({ getRelationalJob: vi.fn().mockResolvedValue(relationalJob({ status: 'Failed', outcomeCode: code })) });
    await toTest(client);
    fireEvent.click(screen.getByRole('button', { name: 'Run test' }));
    expect(await within(await screen.findByTestId('relational-outcome')).findByText(text)).toBeInTheDocument();
    expect(screen.queryByTestId('allowed-hosts-hint')).toBeNull();
  });

  it('says so when the rate limit is hit', async () => {
    const client = mount({ requestRelationalJob: vi.fn().mockRejectedValue(new ApiError('Too many', 429, 'unknown', 'TEST_RATE_LIMITED')) });
    await toTest(client);
    fireEvent.click(screen.getByRole('button', { name: 'Run test' }));
    expect(await screen.findByText(/Too many tests or discoveries just now/)).toBeInTheDocument();
  });

  it('says a test is already running on a 409', async () => {
    const client = mount({ requestRelationalJob: vi.fn().mockRejectedValue(new ApiError('Open', 409, 'already-resolved')) });
    await toTest(client);
    fireEvent.click(screen.getByRole('button', { name: 'Run test' }));
    expect(await screen.findByText(/already running/)).toBeInTheDocument();
  });
});

describe('SQL Server Discover step', () => {
  it('lists tables and views with columns and offers select all and none', async () => {
    const client = mount({ requestRelationalJob: vi.fn().mockResolvedValue(discoverJob()) });
    await toDiscover(client);
    const list = await discover();
    expect(client.requestRelationalJob).toHaveBeenCalledWith(CONN_ID, 'discover');
    expect(within(list).getByText('dbo.customers')).toBeInTheDocument();
    expect(within(list).getByText('0 of 3 ticked')).toBeInTheDocument();
    fireEvent.click(within(list).getByRole('button', { name: 'Select all' }));
    expect(within(list).getByText('3 of 3 ticked')).toBeInTheDocument();
    for (const box of within(list).getAllByRole('checkbox')) expect(box).toBeChecked();
    fireEvent.click(within(list).getByRole('button', { name: 'Select none' }));
    expect(within(list).getByText('0 of 3 ticked')).toBeInTheDocument();
  });

  it('notes that a large database was cut', async () => {
    const client = mount({ requestRelationalJob: vi.fn().mockResolvedValue(discoverJob({ truncated: true })) });
    await toDiscover(client);
    await discover();
    expect(screen.getByText('The list was cut')).toBeInTheDocument();
  });

  it('words a failed discovery', async () => {
    const client = mount({ requestRelationalJob: vi.fn().mockResolvedValue(discoverJob({ status: 'Failed', outcomeCode: 'DB_UNREACHABLE', items: null })) });
    await toDiscover(client);
    fireEvent.click(screen.getByRole('button', { name: 'Discover tables and views' }));
    expect(await screen.findByText('Discovery failed')).toBeInTheDocument();
    expect(screen.getByText(/Could not connect to the server/)).toBeInTheDocument();
    expect(screen.queryByTestId('tables-list')).toBeNull();
  });

  it('clears an earlier discovery when the Details are edited', async () => {
    const client = mount({ requestRelationalJob: vi.fn().mockResolvedValue(discoverJob()) });
    await toDiscover(client);
    await discover();
    fireEvent.click(screen.getByRole('checkbox', { name: 'Offer dbo.orders' }));
    fireEvent.click(screen.getByRole('button', { name: '2. Details' }));
    fireEvent.change(await screen.findByLabelText('Database'), { target: { value: 'other' } });
    fireEvent.click(screen.getByRole('button', { name: '5. Discover' }));
    await screen.findByTestId('tables-panel');
    expect(screen.queryByTestId('tables-list')).toBeNull();
  });
});

describe('SQL Server one-click test with the login', () => {
  /** Picks a login on Details and saves, landing on the Test step. */
  async function toTestWithLogin() {
    await toDetails();
    await signInWithSavedLogin('orders-read');
    await screen.findByTestId('relational-test');
  }

  it('has no separate submit button, and one short line names the login', async () => {
    mount();
    await toTestWithLogin();
    expect(screen.queryByRole('button', { name: /Submit for approval to test/ })).toBeNull();
    expect(screen.getByTestId('early-submit-note')).toHaveTextContent("Testing with login orders-read submits this draft as 'still setting up'; approvers can't approve it until you submit from Review.");
  });

  it('one Run test click calls early-submit and then the test', async () => {
    const order: string[] = [];
    const submit = vi.fn().mockImplementation(async () => {
      order.push('submit');
      return {};
    });
    const requestRelationalJob = vi.fn().mockImplementation(async () => {
      order.push('test');
      return relationalJob({ status: 'Pending', outcomeCode: null });
    });
    mount({ submit, requestRelationalJob });
    await toTestWithLogin();
    fireEvent.click(screen.getByRole('button', { name: 'Run test' }));
    await waitFor(() => expect(requestRelationalJob).toHaveBeenCalledWith(CONN_ID, 'test'));
    expect(submit).toHaveBeenCalledWith(CONN_ID);
    expect(order).toEqual(['submit', 'test']);
  });

  it('an already-submitted draft calls the test only', async () => {
    const submit = vi.fn().mockResolvedValue({});
    const requestRelationalJob = vi.fn().mockResolvedValue(relationalJob());
    mount({ submit, requestRelationalJob });
    await toTestWithLogin();
    fireEvent.click(screen.getByRole('button', { name: 'Run test' }));
    await waitFor(() => expect(requestRelationalJob).toHaveBeenCalledTimes(1));
    await screen.findByTestId('relational-outcome');
    fireEvent.click(await screen.findByRole('button', { name: 'Run test' }));
    await waitFor(() => expect(requestRelationalJob).toHaveBeenCalledTimes(2));
    expect(submit).toHaveBeenCalledTimes(1);
  });

  it('a failed early-submit shows its error and does not run the test', async () => {
    const submit = vi.fn().mockRejectedValue(new ApiError('Nope', 403, 'forbidden'));
    const requestRelationalJob = vi.fn().mockResolvedValue(relationalJob());
    mount({ submit, requestRelationalJob });
    await toTestWithLogin();
    fireEvent.click(screen.getByRole('button', { name: 'Run test' }));
    expect(await screen.findByRole('alert')).toBeInTheDocument();
    expect(submit).toHaveBeenCalledTimes(1);
    expect(requestRelationalJob).not.toHaveBeenCalled();
  });

  it('does not submit again when the draft is already approved for this destination', async () => {
    const submit = vi.fn().mockResolvedValue({});
    const client = mount({ submit, create: vi.fn().mockResolvedValue({ connectionId: CONN_ID, revisionId: REV_2, definitionId: 'd', definitionVersionId: null, revisionRowVersion: 'r', created: true, credentialApprovedForDestination: true }) });
    await toTest(client);
    expect(screen.queryByTestId('early-submit-note')).toBeNull();
    fireEvent.click(screen.getByRole('button', { name: 'Run test' }));
    await waitFor(() => expect(client.requestRelationalJob).toHaveBeenCalledWith(CONN_ID, 'test'));
    expect(submit).not.toHaveBeenCalled();
  });
});

describe('SQL Server submit', () => {
  it('refuses to submit before a table or view is chosen and links back to Discover', async () => {
    const submit = vi.fn();
    const client = mount({ submit });
    await toDiscover(client);
    fireEvent.click(screen.getByRole('button', { name: 'Next' }));
    const review = await screen.findByTestId('review-step');
    expect(within(review).getByText(/tick at least one table or view/)).toBeInTheDocument();
    expect(within(review).getByRole('button', { name: 'Submit for approval' })).toBeDisabled();
    expect(within(review).getByTestId('choose-item-message')).toHaveTextContent('Choose at least one table or view in Discover');
    expect(submit).not.toHaveBeenCalled();
    fireEvent.click(within(review).getByRole('button', { name: 'Go to Discover' }));
    expect(await screen.findByTestId('tables-panel')).toBeInTheDocument();
  });

  it('words a submit the server still refuses because no table or view was chosen', async () => {
    // The first submit is the early one before Discover (it works); the final one from Review is refused.
    const submit = vi.fn().mockResolvedValueOnce({}).mockRejectedValue(Object.assign(new ApiError('Invalid', 400, 'unknown', 'CONNECTION_INVALID'), { errors: [{ code: 'DISCOVERY_REQUIRED', path: '$.operations', message: 'server text' }] }));
    const client = mount({ submit, requestRelationalJob: vi.fn().mockResolvedValue(discoverJob()) });
    await toDiscover(client);
    await discover();
    fireEvent.click(screen.getByRole('checkbox', { name: 'Offer dbo.orders' }));
    fireEvent.click(screen.getByRole('button', { name: 'Next' }));
    const review = await screen.findByTestId('review-step');
    fireEvent.click(within(review).getByRole('button', { name: 'Submit for approval' }));
    await waitFor(() => expect(submit).toHaveBeenCalledTimes(2));
    expect(await screen.findByText(/waiting for Discover. Choose at least one table or view in Discover, then submit for approval again/)).toBeInTheDocument();
  });

  it('words a server that is not allowed when saving the details', async () => {
    const create = vi.fn().mockRejectedValue(Object.assign(new ApiError('Invalid', 400, 'unknown', 'CONNECTION_INVALID'), { errors: [{ code: 'SERVER_NOT_ALLOWED', path: '$.relational.server', message: 'x' }] }));
    mount({ create });
    await toDetails();
    await signInWithSavedLogin('orders-read');
    expect(await screen.findByText(/This server isn't allowed: cloud metadata, link-local/)).toBeInTheDocument();
  });
});
