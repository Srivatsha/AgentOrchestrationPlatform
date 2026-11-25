/**
 * File: ApprovalPanel.test.tsx
 * Added 2026-11-19 (build-connection-wizard; design 5.5). Proves the approver sees what they decide on: the generated
 * definition as a diff (added, removed and unchanged operations with their methods, as words), the settings diff, the
 * credential host line with its status, the contributors and the hashes; that Approve sends the view's row version as
 * If-Match with both echoed hashes after a confirmation; that a maker-checker refusal shows the plain message; that a
 * changed-since-submitted view cannot be approved; that a viewer gets no Approve; and that Withdraw confirms first.
 */
import { fireEvent, screen, waitFor, within } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import { ApiError } from '@/shared/api/errors';
import { PERMISSIONS } from '@/features/auth/permissions';
import { CONN_ID, renderFramework } from '@/shared/test/connectorFrameworkFixtures';
import { SUBMISSION_ID, fakeWizardClient, submissionView } from '@/shared/test/connectionWizardFixtures';
import { ApprovalPanel, deprecatedNote } from './ApprovalPanel';

const VIEW = [PERMISSIONS.agentsView];
const PUBLISH = [PERMISSIONS.agentsView, PERMISSIONS.connectorsManage, PERMISSIONS.connectorsPublish];

/** Mounts the panel with a Pending submission. */
function mount(view = submissionView(), codes: readonly string[] = PUBLISH, over: Parameters<typeof fakeWizardClient>[0] = {}) {
  const client = fakeWizardClient({ getLatestSubmission: vi.fn().mockResolvedValue(view), ...over });
  renderFramework(<ApprovalPanel connectionId={CONN_ID} />, { codes, clients: { connectionWizardClient: client } });
  return client;
}

describe('ApprovalPanel', () => {
  it('shows nothing when the connection never had a submission', async () => {
    const client = fakeWizardClient();
    const { container } = (() => {
      renderFramework(<ApprovalPanel connectionId={CONN_ID} />, { codes: PUBLISH, clients: { connectionWizardClient: client } });
      return { container: document.body };
    })();
    await waitFor(() => expect(client.getLatestSubmission).toHaveBeenCalled());
    expect(within(container).queryByTestId('approval-panel')).not.toBeInTheDocument();
  });

  it('shows the generated definition diff with each change as a word and each method', async () => {
    mount();
    const diff = await screen.findByTestId('definition-diff');
    expect(within(diff).getByText(/Sign-in type: none to bearer/)).toBeInTheDocument();
    const rows = within(diff).getAllByRole('row').slice(1);
    expect(rows).toHaveLength(3);
    expect(rows[1]).toHaveAttribute('data-change', 'added');
    expect(rows[1]).toHaveTextContent('+ added');
    expect(rows[1]).toHaveTextContent('/orders/{id}');
    expect(rows[2]).toHaveTextContent('HEAD');
    expect(rows[2]).toHaveTextContent('- removed');
    expect(within(diff).getByText('Show the whole generated definition')).toBeInTheDocument();
  });

  it('shows the settings diff, the credential host line and the contributors', async () => {
    mount();
    const settings = await screen.findByTestId('revision-diff');
    expect(within(settings).getByText('Base URL')).toBeInTheDocument();
    expect(within(settings).getByText('https://api2.example.com/v1')).toBeInTheDocument();
    expect(screen.getByTestId('credential-line')).toHaveTextContent('Credential orders-read will be sent only to api2.example.com:443, the destination of this connection.');
    const who = screen.getByTestId('contributors');
    expect(within(who).getAllByRole('listitem')).toHaveLength(2);
    const items = within(who).getAllByRole('listitem');
    expect(items[0]).toHaveTextContent('Asha Rao (submitted)');
    expect(items[0]).not.toHaveTextContent('u1000000');
    expect(items[1]).toHaveTextContent('Unknown user');
    expect(items[1]).toHaveTextContent('u2000000');
    expect(screen.getByTestId('approval-hashes')).toHaveTextContent('aaaaaaaaaaaaaaaa');
  });

  it('warns when the credential is not approved for this server', async () => {
    mount(submissionView({ credential: { scope: 'orders-read', host: 'evil.example.net:443', hostStatus: 'notListed', text: 'Credential orders-read will be sent to evil.example.net:443: not approved for that server.' } }));
    const line = await screen.findByTestId('credential-line');
    expect(line).toHaveAttribute('data-host-status', 'notListed');
    expect(within(line).getByText('Credential is not approved for this server')).toBeInTheDocument();
  });

  it('says "Server already approved for <scope>" only when the server flags it, and Approve stays available', async () => {
    mount(submissionView({ credential: { scope: 'orders-read', host: 'api2.example.com:443', hostStatus: 'listed', text: 'Credential orders-read will be sent to api2.example.com:443.', serverApproved: true }, awaitingDiscovery: false, readyForApproval: true }));
    expect(await screen.findByTestId('credential-server-approved')).toHaveTextContent('Server already approved for orders-read');
    expect(screen.getByRole('button', { name: 'Approve' })).toBeEnabled();
  });

  it('shows no server-approved line when the flag is absent', async () => {
    mount(submissionView());
    await screen.findByTestId('credential-line');
    expect(screen.queryByTestId('credential-server-approved')).toBeNull();
  });

  it('shows Waiting for Discover and disables Approve until the tables are chosen', async () => {
    mount(submissionView({ awaitingDiscovery: true, readyForApproval: false }));
    expect(await screen.findByTestId('awaiting-discovery-chip')).toHaveTextContent('Waiting for Discover');
    expect(screen.getByRole('button', { name: 'Approve' })).toBeDisabled();
    expect(screen.getByTestId('approve-blocked')).toBeInTheDocument();
  });

  it('enables Approve when the server says the submission is ready', async () => {
    mount(submissionView({ awaitingDiscovery: false, readyForApproval: true }));
    await screen.findByTestId('approval-panel');
    expect(screen.queryByTestId('awaiting-discovery-chip')).toBeNull();
    expect(screen.getByRole('button', { name: 'Approve' })).toBeEnabled();
  });

  it('approves after a confirmation, sending the row version and both hashes', async () => {
    const client = mount();
    fireEvent.click(await screen.findByRole('button', { name: 'Approve' }));
    const dialog = await screen.findByRole('dialog');
    expect(client.approve).not.toHaveBeenCalled();
    fireEvent.click(within(dialog).getByRole('button', { name: 'Approve' }));
    await waitFor(() => expect(client.approve).toHaveBeenCalledWith(SUBMISSION_ID, { rowVersion: '00000000000000D2', manifestSha256: 'a'.repeat(64), revisionSha256: 'b'.repeat(64) }));
    expect(await screen.findByText(/Approved\. The connection is active/)).toBeInTheDocument();
  });

  it('shows the plain maker-checker message to the submitter or a contributor', async () => {
    mount(submissionView(), PUBLISH, { approve: vi.fn().mockRejectedValue(new ApiError('Forbidden', 403, 'forbidden', 'MAKER_CHECKER')) });
    fireEvent.click(await screen.findByRole('button', { name: 'Approve' }));
    fireEvent.click(within(await screen.findByRole('dialog')).getByRole('button', { name: 'Approve' }));
    expect(await screen.findByText('You cannot approve this connection because you submitted it or helped author it. Another person with publish rights must approve it.')).toBeInTheDocument();
    expect(screen.getByText('A second person is needed')).toBeInTheDocument();
  });

  it('asks to reload when what was shown is no longer what is stored (409)', async () => {
    mount(submissionView(), PUBLISH, { approve: vi.fn().mockRejectedValue(new ApiError('Stale', 409, 'unknown', 'SUBMISSION_STALE')) });
    fireEvent.click(await screen.findByRole('button', { name: 'Approve' }));
    fireEvent.click(within(await screen.findByRole('dialog')).getByRole('button', { name: 'Approve' }));
    expect(await screen.findByText('Not done')).toBeInTheDocument();
  });

  it('cannot approve a submission that changed since it was submitted', async () => {
    mount(submissionView({ changedSinceSubmitted: true }));
    expect(await screen.findByText('Changed since it was submitted')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Approve' })).toBeDisabled();
  });

  it('gives a viewer no Approve button', async () => {
    mount(submissionView(), VIEW);
    await screen.findByTestId('approval-panel');
    expect(screen.queryByRole('button', { name: 'Approve' })).not.toBeInTheDocument();
    expect(screen.getByText(/Approving needs permission to publish connectors/)).toBeInTheDocument();
  });

  it('withdraws only after a confirmation', async () => {
    const client = mount();
    fireEvent.click(await screen.findByRole('button', { name: 'Withdraw submission' }));
    const dialog = await screen.findByRole('dialog');
    expect(within(dialog).getByText(/The draft stays and you can submit it again/)).toBeInTheDocument();
    expect(client.withdraw).not.toHaveBeenCalled();
    fireEvent.click(within(dialog).getByRole('button', { name: 'Withdraw submission' }));
    await waitFor(() => expect(client.withdraw).toHaveBeenCalledWith(SUBMISSION_ID));
    expect(await screen.findByText(/connection is a draft again/)).toBeInTheDocument();
  });

  it('offers no actions on a decided submission', async () => {
    const view = submissionView();
    mount({ ...view, submission: { ...view.submission, status: 'Approved' } });
    await screen.findByTestId('approval-panel');
    expect(screen.queryByRole('button', { name: 'Approve' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Withdraw submission' })).not.toBeInTheDocument();
  });
});

describe('ApprovalPanel: deprecated parameters (SE-D03)', () => {
  it('says outboundHosts has no effect when a Parameters change mentions it, and nothing otherwise', () => {
    expect(deprecatedNote({ field: 'parameters', before: null, after: '{"outboundHosts":["cdn.example.com"]}' })).toMatch(/no effect/);
    expect(deprecatedNote({ field: 'parameters', before: '{"sessionMode":"perRun"}', after: '{"sessionMode":"perNode"}' })).toBeNull();
    expect(deprecatedNote({ field: 'baseUrl', before: 'outboundHosts', after: null })).toBeNull();
  });
});
