/**
 * File: BrowserWizard.test.tsx
 * Added 2026-11-26 (build-browser-connection-wizard, part B). Component tests of the Browser type and the Sign-in step of the connection
 * wizard, with the wizard, scope, logins and connections clients faked: the Browser card and Details form (plain labels, no login
 * field), the steps (Sign-in present, Discover absent), the three Sign-in choices, the saved-login list with "used by N connections",
 * Add a login (success clears the password and selects the login; refusals are worded; the password is cleared on failure too),
 * Add a login greyed out when the platform cannot take logins, Replace login, the start-URL check, the Browser save body, the Browser
 * test result (loaded, other-site warning, a failure code), Review (no tools, the Web Navigator line), resuming a Browser Draft,
 * and the pure helpers (`stepsFor`, `signInProblem`, `browserAdapter`, `describeLoginFailure`).
 */
import { fireEvent, screen, waitFor, within } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import { ApiError } from '@/shared/api/errors';
import { PERMISSIONS } from '@/features/auth/permissions';
import { CONN_ID, CONNECTION, REV_2, connectionTest, fakeConnectionsClient, renderFramework, revision } from '@/shared/test/connectorFrameworkFixtures';
import { BROWSER_CARD, REST_CARD, SQL_CARD, fakeLoginsClient, fakeScopesClient, fakeWizardClient } from '@/shared/test/connectionWizardFixtures';
import { MAILBOX_CARD } from '@/shared/test/intakeFixtures';
import { browserAdapter, browserValuesFromRevision } from './browserAdapter';
import { ConnectionWizard } from './ConnectionWizard';
import { describeLoginFailure } from './loginMessages';
import { signInProblem, stepsFor } from './wizardModel';

const MANAGE = [PERMISSIONS.agentsView, PERMISSIONS.connectorsManage];

/** Mounts the wizard with the Browser card available. */
function mount(over: { wizard?: Parameters<typeof fakeWizardClient>[0]; logins?: Parameters<typeof fakeLoginsClient>[0]; connections?: Parameters<typeof fakeConnectionsClient>[0]; resumeId?: string } = {}) {
  const wizard = fakeWizardClient({ listTypes: vi.fn().mockResolvedValue([BROWSER_CARD, REST_CARD]), ...over.wizard });
  const logins = fakeLoginsClient(over.logins);
  const connections = fakeConnectionsClient(over.connections);
  renderFramework(<ConnectionWizard onClose={vi.fn()} onOpenConnection={vi.fn()} pollMs={5} resumeId={over.resumeId ?? null} />, {
    codes: MANAGE,
    clients: { connectionWizardClient: wizard, credentialScopesClient: fakeScopesClient(), credentialLoginsClient: logins, connectionsClient: connections },
  });
  return { wizard, logins, connections };
}

/** Chooses Browser and fills Details. */
async function toDetails(startUrl = 'https://portal.example.com/login') {
  fireEvent.click(await screen.findByTestId('type-card-browser'));
  fireEvent.click(screen.getByRole('button', { name: 'Next' }));
  fireEvent.change(await screen.findByLabelText('Name'), { target: { value: 'Demo Portal' } });
  fireEvent.change(screen.getByLabelText('Start URL'), { target: { value: startUrl } });
}

/** Goes from Details to the Sign-in step. */
async function toSignIn() {
  await toDetails();
  fireEvent.click(screen.getByRole('button', { name: 'Next' }));
  await screen.findByTestId('signin-step');
  await screen.findByRole('option', { name: /Demo Portal login/ });
}

/** Goes through Sign-in with No sign-in and lands on Test. */
async function toTestWithoutLogin() {
  await toSignIn();
  fireEvent.click(screen.getByRole('radio', { name: 'No sign-in' }));
  fireEvent.click(screen.getByRole('button', { name: 'Save and continue' }));
  await screen.findByTestId('browser-test');
}

describe('Browser card and Details', () => {
  it('shows the Browser card under Services with its icon and name as text', async () => {
    mount();
    const card = await screen.findByTestId('type-card-browser');
    expect(card).toHaveTextContent('Browser (website)');
    expect(card.querySelector('[data-type-icon="browser"]')).not.toBeNull();
  });

  it('draws plain labels, groups the evidence switches, and has no login or auth field in Details', async () => {
    mount();
    await toDetails();
    for (const label of ['Name', 'Description', 'Start URL', 'Browser per', 'Screenshot when a step fails', 'Screenshot after every step', 'Record a trace', 'Accept downloads']) expect(screen.getByLabelText(label)).toBeInTheDocument();
    expect(screen.getByRole('group', { name: 'Evidence' })).toBeInTheDocument();
    expect(screen.queryByLabelText('Login')).toBeNull();
    expect(screen.queryByLabelText(/Sign-in style/)).toBeNull();
    const options = Array.from(screen.getByLabelText('Browser per').querySelectorAll('option')).map((o) => o.textContent);
    expect(options).toEqual(['One per run', 'One per step']);
    expect(screen.getByLabelText('Screenshot when a step fails')).toBeChecked();
    expect(screen.getByLabelText('Record a trace')).not.toBeChecked();
  });

  it('refuses a start URL with a query string before anything is saved', async () => {
    const { wizard } = mount();
    await toDetails('https://portal.example.com/login?next=/home');
    fireEvent.click(screen.getByRole('button', { name: 'Next' }));
    expect(await screen.findByText(/cannot have a query string/)).toBeInTheDocument();
    expect(wizard.create).not.toHaveBeenCalled();
  });
});

describe('Browser steps', () => {
  it('lists Type, Details, Sign-in, Test and Review, with no Discover; REST keeps its five', async () => {
    mount();
    fireEvent.click(await screen.findByTestId('type-card-browser'));
    const steps = within(screen.getByRole('list', { name: 'Steps' })).getAllByRole('listitem').map((li) => li.textContent);
    expect(steps).toEqual(['1. Type', '2. Details', '3. Sign-in', '4. Test', '5. Review']);
    fireEvent.click(screen.getByTestId('type-card-rest-api'));
    expect(within(screen.getByRole('list', { name: 'Steps' })).getAllByRole('listitem').map((li) => li.textContent)).toEqual(['1. Type', '2. Details', '3. Test', '4. Discover', '5. Review']);
  });

  it('goes from Test straight to Review, with no tools and the Web Navigator line', async () => {
    mount();
    await toTestWithoutLogin();
    fireEvent.click(screen.getByRole('button', { name: 'Next' }));
    const review = await screen.findByTestId('review-step');
    expect(screen.queryByTestId('tables-panel')).toBeNull();
    expect(review).toHaveTextContent('Agents use this connection through the Web Navigator template and the browser actions.');
    expect(review).toHaveTextContent('a second person with publish rights approves it');
    expect(review).toHaveTextContent('https://portal.example.com/login');
    expect(review).toHaveTextContent('One per run');
    expect(review).toHaveTextContent('No sign-in (the start page is public)');
    expect(review).not.toHaveTextContent('Will read');
    expect(review).not.toHaveTextContent('Tools come after approval');
  });
});

describe('Sign-in step', () => {
  it('offers Use a saved login, Add a login and No sign-in for Browser, and shows what each saved login is used by', async () => {
    mount();
    await toSignIn();
    expect(screen.getByRole('radio', { name: 'Use a saved login' })).toBeChecked();
    expect(screen.getByRole('radio', { name: 'Add a login' })).toBeEnabled();
    expect(screen.getByRole('radio', { name: 'No sign-in' })).toBeInTheDocument();
    const options = Array.from(screen.getByLabelText('Saved login').querySelectorAll('option')).map((o) => o.textContent);
    expect(options).toContain('Demo Portal login (used by 2 connections)');
    expect(options).toContain('Orders login (used by 1 connection)');
  });

  it('asks a login for SQL Server and Mailbox: no No sign-in choice, and Next without one says so', async () => {
    const wizard = fakeWizardClient({ listTypes: vi.fn().mockResolvedValue([SQL_CARD, MAILBOX_CARD]) });
    renderFramework(<ConnectionWizard onClose={vi.fn()} onOpenConnection={vi.fn()} pollMs={5} />, { codes: MANAGE, clients: { connectionWizardClient: wizard, credentialLoginsClient: fakeLoginsClient(), credentialScopesClient: fakeScopesClient() } });
    fireEvent.click(await screen.findByTestId('type-card-sql-server'));
    fireEvent.click(screen.getByRole('button', { name: 'Next' }));
    fireEvent.change(await screen.findByLabelText('Name'), { target: { value: 'Orders DB' } });
    fireEvent.change(screen.getByLabelText('Server'), { target: { value: 'db.example.com' } });
    fireEvent.change(screen.getByLabelText('Database'), { target: { value: 'orders' } });
    fireEvent.click(screen.getByRole('button', { name: 'Next' }));
    await screen.findByTestId('signin-step');
    expect(screen.queryByRole('radio', { name: 'No sign-in' })).toBeNull();
    fireEvent.click(screen.getByRole('button', { name: 'Save and continue' }));
    expect(await screen.findByTestId('signin-problem')).toHaveTextContent('Choose a saved login, or add one.');
    expect(wizard.create).not.toHaveBeenCalled();
  });

  it('shows the derived target type and scope read only under Advanced, never an input to type them', async () => {
    mount();
    await toSignIn();
    fireEvent.change(screen.getByLabelText('Saved login'), { target: { value: 'demo-portal' } });
    expect(screen.getByTestId('advanced-target')).toHaveTextContent('Browser');
    expect(screen.getByTestId('advanced-scope')).toHaveTextContent('demo-portal');
    const step = screen.getByTestId('signin-step');
    expect(within(step).queryByLabelText(/scope/i)).toBeNull();
  });

  it('adds a login: sends it once, clears the user name and password, says it is saved, and selects it', async () => {
    const { logins, wizard } = mount();
    await toSignIn();
    fireEvent.click(screen.getByRole('radio', { name: 'Add a login' }));
    expect(screen.getByLabelText('Login name')).toHaveValue('Demo Portal login');
    const password = screen.getByLabelText('Password') as HTMLInputElement;
    expect(password).toHaveAttribute('type', 'password');
    expect(password).toHaveAttribute('autocomplete', 'new-password');
    fireEvent.change(screen.getByLabelText('Login name'), { target: { value: 'Portal bot' } });
    fireEvent.change(screen.getByLabelText('Username'), { target: { value: 'robot' } });
    fireEvent.change(password, { target: { value: 'hunter2' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save login' }));
    expect(await screen.findByTestId('login-saved')).toHaveTextContent('Login Portal bot saved to the vault. It is never shown again.');
    expect(logins.add).toHaveBeenCalledWith({ connectionType: 'browser', connectionName: 'Demo Portal', loginName: 'Portal bot', username: 'robot', password: 'hunter2' });
    // Back on the saved-login choice with the new login selected; the typed values are gone from the page.
    expect(screen.getByRole('radio', { name: 'Use a saved login' })).toBeChecked();
    expect(screen.getByLabelText('Saved login')).toHaveValue('demo-portal');
    expect(document.body.innerHTML).not.toContain('hunter2');
    fireEvent.click(screen.getByRole('radio', { name: 'Add a login' }));
    expect((screen.getByLabelText('Password') as HTMLInputElement).value).toBe('');
    expect((screen.getByLabelText('Username') as HTMLInputElement).value).toBe('');
    // The save body carries the scope NAME only.
    fireEvent.click(screen.getByRole('button', { name: 'Save and continue' }));
    await waitFor(() => expect(wizard.create).toHaveBeenCalled());
    const body = wizard.create.mock.calls[0][0];
    expect(body).toMatchObject({ typeKey: 'browser', credentialScopeName: 'demo-portal' });
    expect(JSON.stringify(body)).not.toMatch(/hunter2|robot|password/i);
  });

  it('clears the password when the login is refused, and words the refusal', async () => {
    const add = vi.fn().mockRejectedValue(new ApiError('Conflict', 409, 'unknown', 'LOGIN_NAME_TAKEN'));
    mount({ logins: { add } });
    await toSignIn();
    fireEvent.click(screen.getByRole('radio', { name: 'Add a login' }));
    fireEvent.change(screen.getByLabelText('Username'), { target: { value: 'robot' } });
    fireEvent.change(screen.getByLabelText('Password'), { target: { value: 'hunter2' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save login' }));
    expect(await screen.findByTestId('login-failure')).toHaveTextContent('A login with this name already exists');
    expect((screen.getByLabelText('Password') as HTMLInputElement).value).toBe('');
    expect(screen.queryByTestId('login-saved')).toBeNull();
  });

  it('greys out Add a login with the platform message when the vault takes no logins from the Console', async () => {
    mount({ logins: { getCapabilities: vi.fn().mockResolvedValue({ canAdd: false, reason: 'LOGIN_STORE_NOT_CONFIGURED' }) } });
    await toSignIn();
    expect(await screen.findByRole('radio', { name: 'Add a login' })).toBeDisabled();
    expect(screen.getByTestId('add-login-note')).toHaveTextContent("This platform's vault does not take logins from the Console yet. Ask your platform team to store the login");
    // Saved logins still work.
    fireEvent.change(screen.getByLabelText('Saved login'), { target: { value: 'orders-read' } });
    expect(screen.getByLabelText('Saved login')).toHaveValue('orders-read');
    expect(screen.queryByRole('button', { name: 'Replace login' })).toBeNull();
  });

  it('replaces a saved login and clears the fields', async () => {
    const { logins } = mount();
    await toSignIn();
    fireEvent.change(screen.getByLabelText('Saved login'), { target: { value: 'demo-portal' } });
    fireEvent.click(await screen.findByRole('button', { name: 'Replace login' }));
    const panel = screen.getByTestId('replace-login');
    expect(panel).toHaveTextContent('used by 2 connections');
    fireEvent.change(within(panel).getByLabelText('Username'), { target: { value: 'robot2' } });
    fireEvent.change(within(panel).getByLabelText('Password'), { target: { value: 'secret-two' } });
    fireEvent.click(within(panel).getByRole('button', { name: 'Replace login' }));
    await waitFor(() => expect(logins.replace).toHaveBeenCalledWith('asset-1', { username: 'robot2', password: 'secret-two' }));
    expect(await screen.findByTestId('login-saved')).toHaveTextContent('Login Demo Portal login replaced in the vault');
    expect(screen.queryByTestId('replace-login')).toBeNull();
    expect(document.body.innerHTML).not.toContain('secret-two');
  });
});

describe('Browser save and Test', () => {
  it('saves the browser block with no base URL, operations or auth, and no login for No sign-in', async () => {
    const { wizard } = mount();
    await toDetails();
    fireEvent.change(screen.getByLabelText('Browser per'), { target: { value: 'perNode' } });
    fireEvent.click(screen.getByLabelText('Record a trace'));
    fireEvent.click(screen.getByRole('button', { name: 'Next' }));
    await screen.findByTestId('signin-step');
    fireEvent.click(screen.getByRole('radio', { name: 'No sign-in' }));
    fireEvent.click(screen.getByRole('button', { name: 'Save and continue' }));
    await screen.findByTestId('browser-test');
    const body = wizard.create.mock.calls[0][0];
    expect(body).toMatchObject({ typeKey: 'browser', name: 'Demo Portal', credentialScopeName: null, browser: { startUrl: 'https://portal.example.com/login', sessionMode: 'perNode', screenshotOnFailure: true, screenshotPerStep: false, trace: true, acceptDownloads: false } });
    for (const key of ['baseUrl', 'operations', 'auth', 'manifest', 'parameters']) expect(body).not.toHaveProperty(key);
  });

  it('opens the start page without submitting early, and words a loaded page', async () => {
    const getTest = vi.fn().mockResolvedValue(connectionTest({ revisionId: REV_2, status: 'Completed', resultCode: 'OK', httpStatus: 200, elapsedMs: 840, sameOrigin: true }));
    const { wizard } = mount({ wizard: { getTest } });
    await toTestWithoutLogin();
    fireEvent.click(screen.getByRole('button', { name: 'Open start page' }));
    expect(await screen.findByTestId('browser-test-result')).toHaveTextContent('The start page loaded in 840 ms (status 200).');
    expect(wizard.requestTest).toHaveBeenCalledWith(CONN_ID, { revisionId: REV_2, kind: 'browserOpen' });
    expect(wizard.submit).not.toHaveBeenCalled();
    expect(screen.queryByTestId('browser-other-site')).toBeNull();
  });

  it('does not submit early even when a login is chosen (the test uses no login)', async () => {
    const { wizard } = mount();
    await toSignIn();
    fireEvent.change(screen.getByLabelText('Saved login'), { target: { value: 'demo-portal' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save and continue' }));
    await screen.findByTestId('browser-test');
    expect(screen.queryByTestId('early-submit-note')).toBeNull();
    fireEvent.click(screen.getByRole('button', { name: 'Open start page' }));
    await waitFor(() => expect(wizard.requestTest).toHaveBeenCalled());
    expect(wizard.submit).not.toHaveBeenCalled();
  });

  it('warns when the start page sent the browser to another site', async () => {
    const getTest = vi.fn().mockResolvedValue(connectionTest({ revisionId: REV_2, status: 'Completed', resultCode: 'OK', httpStatus: 200, elapsedMs: 500, sameOrigin: false }));
    mount({ wizard: { getTest } });
    await toTestWithoutLogin();
    fireEvent.click(screen.getByRole('button', { name: 'Open start page' }));
    expect(await screen.findByTestId('browser-other-site')).toHaveTextContent('The start page sent the browser to another site. A login is typed only on the start site portal.example.com.');
  });

  it.each([
    ['HTTP_STATUS', 503, /answered with an error \(status 503\)/],
    ['BROWSER_NAVIGATION_FAILED', null, /could not open the start page/],
    ['BROWSER_BLOCKED', null, /does not let a browser open this address/],
    ['BROWSER_BUSY', null, /browsers are busy/],
    ['BROWSER_UNAVAILABLE', null, /not turned on, or are not installed/],
    ['BROWSER_LOW_MEMORY', null, /low on memory/],
  ])('words the %s result with the fix', async (code, httpStatus, text) => {
    const getTest = vi.fn().mockResolvedValue(connectionTest({ revisionId: REV_2, status: 'Completed', resultCode: code as 'OK', httpStatus: httpStatus as number | null, elapsedMs: 10, sameOrigin: null }));
    mount({ wizard: { getTest } });
    await toTestWithoutLogin();
    fireEvent.click(screen.getByRole('button', { name: 'Open start page' }));
    expect(await screen.findByTestId('browser-test-result')).toHaveTextContent(text);
  });
});

describe('Browser resume', () => {
  it('reopens a Draft at Review with the start URL and the five settings rebuilt from the revision', async () => {
    const draft = revision({ revisionId: REV_2, status: 'Draft', baseUrl: 'https://portal.example.com/login', parametersJson: '{"sessionMode":"perNode","acceptDownloads":true,"screenshotOnFailure":false,"screenshotPerStep":true,"trace":true}', credentialTargetType: 'Browser', credentialScopeName: 'demo-portal', activatedBy: null, activatedAt: null });
    mount({ resumeId: CONN_ID, connections: { getConnection: vi.fn().mockResolvedValue({ connection: { ...CONNECTION, typeKey: 'browser', name: 'Demo Portal' }, revisions: [draft] }) } });
    const review = await screen.findByTestId('review-step');
    expect(review).toHaveTextContent('Demo Portal');
    expect(review).toHaveTextContent('https://portal.example.com/login');
    expect(review).toHaveTextContent('One per step');
    expect(review).toHaveTextContent('screenshot after every step, record a trace');
    expect(review).toHaveTextContent('Accepted');
    expect(review).toHaveTextContent('demo-portal (login). The secret stays in the vault.');
  });
});

describe('helpers', () => {
  it('stepsFor gives Sign-in to Browser, SQL Server and Mailbox only, and no Discover to Browser', () => {
    expect(stepsFor(BROWSER_CARD).map((s) => s.id)).toEqual(['type', 'details', 'signin', 'test', 'review']);
    expect(stepsFor(SQL_CARD).map((s) => s.id)).toEqual(['type', 'details', 'signin', 'test', 'discover', 'review']);
    expect(stepsFor(MAILBOX_CARD).map((s) => s.id)).toEqual(['type', 'details', 'signin', 'test', 'discover', 'review']);
    expect(stepsFor(REST_CARD).map((s) => s.id)).toEqual(['type', 'details', 'test', 'discover', 'review']);
  });

  it('signInProblem lets only Browser go on without a login', () => {
    expect(signInProblem(BROWSER_CARD, 'none', '')).toBeNull();
    expect(signInProblem(SQL_CARD, 'none', '')).not.toBeNull();
    expect(signInProblem(SQL_CARD, 'saved', '')).toBe('Choose a saved login, or add one.');
    expect(signInProblem(SQL_CARD, 'add', '')).toBe('Save the login first, or choose a saved login.');
    expect(signInProblem(SQL_CARD, 'saved', 'orders-read')).toBeNull();
  });

  it('browserAdapter maps to the save block and back, and browserValuesFromRevision tolerates bad parameters', () => {
    const values = { startUrl: ' https://a.example.com/x ', sessionMode: 'perNode', screenshotOnFailure: 'true', screenshotPerStep: 'false', trace: 'true', acceptDownloads: 'false' };
    expect(browserAdapter.toDetails(values)).toEqual({ startUrl: 'https://a.example.com/x', sessionMode: 'perNode', screenshotOnFailure: true, screenshotPerStep: false, trace: true, acceptDownloads: false });
    expect(browserValuesFromRevision('https://a.example.com/x', 'not json')).toMatchObject({ sessionMode: 'perRun', screenshotOnFailure: 'true', trace: 'false' });
  });

  it('describeLoginFailure words each code and never repeats input', () => {
    const e = (status: number, code: string | null, field: string | null = null) => Object.assign(new ApiError('title text', status, 'unknown', code), { field });
    expect(describeLoginFailure(e(403, null))).toBe('You need permission to manage connections and assets to add a login.');
    expect(describeLoginFailure(e(400, 'LOGIN_INVALID', 'password'))).toMatch(/password/);
    expect(describeLoginFailure(e(429, 'LOGIN_RATE_LIMITED'))).toMatch(/Wait a few minutes/);
    expect(describeLoginFailure(e(409, 'LOGIN_SCOPE_CONFLICT'))).toMatch(/again/);
    expect(describeLoginFailure(e(503, 'LOGIN_STORE_UNAVAILABLE'))).toMatch(/Nothing was saved/);
    expect(describeLoginFailure(e(501, 'LOGIN_STORE_NOT_CONFIGURED'))).toBe('title text');
  });
});
