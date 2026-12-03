/**
 * File: ApprovalPanel.selfApproval.test.tsx
 * Added 2026-12-02 (build-simple-approvals). Proves the approval panel for one-person approvals: the maker sees an enabled Approve and the line saying
 * a second person is not required when the server says CAN_APPROVE_OWN; a maker the rule still blocks (MAKER) sees the new wording; an approved
 * submission the caller decided on their own shows "Approved by you (a second person is not required in this tenant)" and one decided by someone else
 * does not; and a submitted project link is shown with its project, login and data, with one Approve covering both.
 */
import { fireEvent, screen, waitFor, within } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import { PERMISSIONS } from '@/features/auth/permissions';
import { CONN_ID, renderFramework } from '@/shared/test/connectorFrameworkFixtures';
import { fakeWizardClient, submissionView } from '@/shared/test/connectionWizardFixtures';
import { ApprovalPanel } from './ApprovalPanel';

const MAKER_ID = 'u1000000-0000-0000-0000-000000000001';
const OTHER_ID = 'u3000000-0000-0000-0000-000000000003';
const CODES = [PERMISSIONS.agentsView, PERMISSIONS.connectorsManage, PERMISSIONS.connectorsPublish];
const LINK = { linkId: 'l1', revisionId: 'r1', projectId: 'p1', projectName: 'Accounts Payable', status: 'Pending', assetId: 'a1', targetType: 'Relational', scopeName: 'ap-reader', dataScope: 'Selected', operations: ['read.invoices', 'read.vendors'] };

/** Mounts the panel as the given user with the given view. */
function mount(view: ReturnType<typeof submissionView>, userId = MAKER_ID) {
  const client = fakeWizardClient({ getLatestSubmission: vi.fn().mockResolvedValue(view) });
  renderFramework(<ApprovalPanel connectionId={CONN_ID} />, { codes: CODES, userId, clients: { connectionWizardClient: client } });
  return client;
}

describe('ApprovalPanel: one-person approval', () => {
  it('lets the maker approve and says a second person is not required', async () => {
    const client = mount(submissionView({ approval: { canApprove: true, reasonCode: 'CAN_APPROVE_OWN', selfApproval: true, reason: '', eligibleApprovers: [], noEligibleApprover: false } }));
    expect(await screen.findByTestId('self-approval-allowed')).toHaveTextContent('A second person is not required in this tenant');
    const approve = screen.getByRole('button', { name: 'Approve' });
    expect(approve).toBeEnabled();
    fireEvent.click(approve);
    fireEvent.click(within(await screen.findByRole('dialog')).getByRole('button', { name: 'Approve' }));
    await waitFor(() => expect(client.approve).toHaveBeenCalled());
  });

  it('shows the MAKER wording and a disabled Approve while the rule blocks the maker', async () => {
    mount(submissionView({ approval: { canApprove: false, reasonCode: 'MAKER', reason: 'You prepared or submitted this connection, so someone else must approve it.', eligibleApprovers: ['Priya Nair'], noEligibleApprover: false } }));
    expect(await screen.findByTestId('approve-reason')).toHaveTextContent('You prepared or submitted this connection, so someone else must approve it.');
    expect(screen.getByRole('button', { name: 'Approve' })).toBeDisabled();
    expect(screen.queryByTestId('self-approval-allowed')).toBeNull();
  });

  it('shows "Approved by you" when the caller approved their own submission', async () => {
    const base = submissionView();
    mount(submissionView({ submission: { ...base.submission, status: 'Approved', decidedBy: MAKER_ID, decidedAt: '2026-12-02T10:00:00Z' } }));
    expect(await screen.findByTestId('approved-by-you')).toHaveTextContent('Approved by you (a second person is not required in this tenant)');
  });

  it('shows no "Approved by you" when someone else approved it', async () => {
    const base = submissionView();
    mount(submissionView({ submission: { ...base.submission, status: 'Approved', decidedBy: OTHER_ID, decidedAt: '2026-12-02T10:00:00Z' } }));
    await screen.findByTestId('approval-panel');
    expect(screen.queryByTestId('approved-by-you')).toBeNull();
  });

  it('shows the pending project link and that one Approve covers both', async () => {
    const client = mount(submissionView({ link: LINK, approval: { canApprove: true, reasonCode: 'CAN_APPROVE', reason: '', eligibleApprovers: [], noEligibleApprover: false } }), OTHER_ID);
    const block = await screen.findByTestId('submission-link');
    expect(block).toHaveTextContent('Accounts Payable');
    expect(block).toHaveTextContent('ap-reader');
    expect(block).toHaveTextContent('Only 2 picked items: read.invoices, read.vendors');
    expect(screen.getByTestId('submission-link-status')).toHaveTextContent('Waiting for approval');
    expect(block).toHaveTextContent('Approving the connection also approves this link');
    fireEvent.click(screen.getByRole('button', { name: 'Approve' }));
    expect(within(await screen.findByRole('dialog')).getByText(/and approves its project link/)).toBeInTheDocument();
    fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Approve' }));
    await waitFor(() => expect(client.approve).toHaveBeenCalled());
  });

  it('shows no link block when no link was submitted', async () => {
    mount(submissionView());
    await screen.findByTestId('approval-panel');
    expect(screen.queryByTestId('submission-link')).toBeNull();
  });
});
