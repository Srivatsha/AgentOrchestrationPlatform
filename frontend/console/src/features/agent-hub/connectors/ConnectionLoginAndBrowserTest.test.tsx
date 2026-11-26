/**
 * File: ConnectionLoginAndBrowserTest.test.tsx
 * Added 2026-11-26 (build-browser-connection-wizard, revision cycle 1). Proves the three review fixes of the Console part: the saved
 * Browser connection's Test tab runs "Open start page" (a browserOpen test) and shows the same-site warning while other types keep
 * the generic test; Replace login warns with the approved-connection count and words PUBLISH_REQUIRED; and "Login replaced <time> by
 * <name>" shows on the connection and in the approval panel, and is absent when the server sends null.
 */
import { fireEvent, screen, waitFor, within } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import { ApiError } from '@/shared/api/errors';
import { PERMISSIONS } from '@/features/auth/permissions';
import { CONN_ID, CONNECTION, CONNECTION_DETAIL, REV_1, connectionTest, fakeConnectionsClient, renderFramework, revision } from '@/shared/test/connectorFrameworkFixtures';
import { fakeLoginsClient, fakeWizardClient, savedLogins, submissionView } from '@/shared/test/connectionWizardFixtures';
import type { ICredentialLoginsClient } from '@/shared/api/ICredentialLoginsClient';
import { ConnectionDetail } from './ConnectionDetail';
import { ApprovalPanel } from './wizard/ApprovalPanel';
import { SignInStep } from './wizard/SignInStep';
import { describeLoginFailure, loginReplacedText } from './wizard/loginMessages';

const MANAGE = [PERMISSIONS.agentsView, PERMISSIONS.connectorsManage];
const BROWSER_CONNECTION = { ...CONNECTION, typeKey: 'browser', target: 'https://portal.example.com/login' };
const BROWSER_REV = revision({ baseUrl: 'https://portal.example.com/login', credentialScopeName: null });

/** Mounts the connection page on its Test tab. */
function mountTest(typeKey: string, wizard = fakeWizardClient(), connections = fakeConnectionsClient()) {
  const connection = typeKey === 'browser' ? BROWSER_CONNECTION : { ...CONNECTION, typeKey };
  const revisions = typeKey === 'browser' ? [BROWSER_REV] : CONNECTION_DETAIL.revisions;
  connections.getConnection.mockResolvedValue({ connection, revisions });
  renderFramework(<ConnectionDetail connectionId={CONN_ID} onBack={vi.fn()} pollMs={5} />, {
    codes: MANAGE,
    url: '/agent-hub?ctab=test',
    clients: { connectionWizardClient: wizard, connectionsClient: connections },
  });
  return { wizard, connections };
}

describe('Browser connection Test tab', () => {
  it('runs a browserOpen test and shows the other-site warning', async () => {
    const wizard = fakeWizardClient({
      requestTest: vi.fn().mockResolvedValue(connectionTest()),
      getTest: vi.fn().mockResolvedValue(connectionTest({ status: 'Completed', resultCode: 'OK', httpStatus: 200, elapsedMs: 700, sameOrigin: false })),
    });
    const { connections } = mountTest('browser', wizard);
    fireEvent.click(await screen.findByRole('button', { name: 'Open start page' }));
    await waitFor(() => expect(wizard.requestTest).toHaveBeenCalledWith(CONN_ID, { revisionId: REV_1, kind: 'browserOpen' }));
    expect(await screen.findByTestId('browser-test-result')).toHaveTextContent('The start page loaded in 700 ms (status 200).');
    expect(screen.getByTestId('browser-other-site')).toHaveTextContent('portal.example.com');
    expect(connections.requestTest).not.toHaveBeenCalled();
    expect(screen.queryByText(/skip this step/)).toBeNull();
  });

  it('keeps the generic test for other connection types', async () => {
    const { connections } = mountTest('rest-api');
    fireEvent.click(await screen.findByRole('button', { name: 'Test connection' }));
    await waitFor(() => expect(connections.requestTest).toHaveBeenCalled());
    expect(screen.queryByRole('button', { name: 'Open start page' })).toBeNull();
  });
});

describe('Replace login with approved connections', () => {
  /** Mounts the Sign-in step with the first saved login chosen and opens Replace login. */
  async function openReplace(active: number | undefined, replace?: ICredentialLoginsClient['replace']) {
    const logins = fakeLoginsClient({
      list: vi.fn().mockResolvedValue(savedLogins().map((l) => ({ ...l, activeConnectionCount: l.assetId === 'asset-1' ? active : 0 }))),
      ...(replace ? { replace } : {}),
    });
    renderFramework(<SignInStep connectionType="browser" connectionName="Demo" scope="demo-portal" choice="saved" problem={null} onChoice={vi.fn()} onScope={vi.fn()} />, {
      codes: MANAGE,
      clients: { credentialLoginsClient: logins },
    });
    fireEvent.click(await screen.findByRole('button', { name: 'Replace login' }));
    return logins;
  }

  it('warns with the count before the fields', async () => {
    await openReplace(3);
    expect(screen.getByTestId('replace-warning')).toHaveTextContent(
      'This login is used by 3 approved connections. Replacing it changes the account they sign in with. You need permission to publish connections.',
    );
  });

  it('shows no warning when no approved connection uses the login', async () => {
    await openReplace(0);
    expect(screen.queryByTestId('replace-warning')).toBeNull();
  });

  it('words a PUBLISH_REQUIRED refusal and keeps the rate-limit message', async () => {
    const replace = vi.fn().mockRejectedValue(new ApiError('forbidden', 403, 'unknown', 'PUBLISH_REQUIRED'));
    await openReplace(1, replace);
    const panel = screen.getByTestId('replace-login');
    fireEvent.change(within(panel).getByLabelText('Username'), { target: { value: 'u' } });
    fireEvent.change(within(panel).getByLabelText('Password'), { target: { value: 'p' } });
    fireEvent.click(within(panel).getByRole('button', { name: 'Replace login' }));
    expect(await screen.findByTestId('login-failure')).toHaveTextContent('Only someone who can publish connections may replace a login that approved connections use.');
    expect(describeLoginFailure(new ApiError('slow', 429, 'unknown', 'LOGIN_RATE_LIMITED'))).toBe('Too many logins were added just now. Wait a few minutes and try again.');
  });
});

describe('Login replaced marker', () => {
  it('words the marker and returns null without a time', () => {
    expect(loginReplacedText('2026-11-26T08:00:00Z', 'Asha')).toMatch(/^Login replaced .+ by Asha$/);
    expect(loginReplacedText(null, 'Asha')).toBeNull();
  });

  it('shows on the connection detail, and not when null', async () => {
    const stamped = revision({ loginReplacedAt: '2026-11-26T08:00:00Z', loginReplacedByName: 'Asha Rao' });
    const connections = fakeConnectionsClient({ getConnection: vi.fn().mockResolvedValue({ connection: CONNECTION, revisions: [stamped] }) });
    const first = renderFramework(<ConnectionDetail connectionId={CONN_ID} onBack={vi.fn()} />, { codes: MANAGE, clients: { connectionsClient: connections } });
    expect(await screen.findByTestId('login-replaced-detail')).toHaveTextContent(/Login replaced .+ by Asha Rao/);
    first.unmount();
    mountTest('rest-api');
    await screen.findByRole('button', { name: 'Test connection' });
    expect(screen.queryByTestId('login-replaced-detail')).toBeNull();
  });

  it('shows in the approval panel as a warning line, and not when null', async () => {
    const credential = { scope: 'demo-portal', host: 'portal.example.com:443', hostStatus: 'listed', text: 'Login demo-portal will be sent only to portal.example.com:443.', loginReplacedAt: '2026-11-26T08:00:00Z', loginReplacedByName: 'Asha Rao' };
    const client = fakeWizardClient({ getLatestSubmission: vi.fn().mockResolvedValue(submissionView({ credential })) });
    const first = renderFramework(<ApprovalPanel connectionId={CONN_ID} />, { codes: [...MANAGE, PERMISSIONS.connectorsPublish], clients: { connectionWizardClient: client } });
    expect(await screen.findByTestId('login-replaced-approval')).toHaveTextContent(/Login replaced .+ by Asha Rao/);
    first.unmount();
    const none = fakeWizardClient({ getLatestSubmission: vi.fn().mockResolvedValue(submissionView({ credential: { ...credential, loginReplacedAt: null, loginReplacedByName: null } })) });
    renderFramework(<ApprovalPanel connectionId={CONN_ID} />, { codes: [...MANAGE, PERMISSIONS.connectorsPublish], clients: { connectionWizardClient: none } });
    await screen.findByTestId('credential-line');
    expect(screen.queryByTestId('login-replaced-approval')).toBeNull();
  });
});

