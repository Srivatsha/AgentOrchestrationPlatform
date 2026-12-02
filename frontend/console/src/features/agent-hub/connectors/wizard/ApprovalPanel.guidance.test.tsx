/**
 * File: ApprovalPanel.guidance.test.tsx
 * Added 2026-11-25 (starter agents 2). Proves Approve explains itself: when the server says the caller cannot approve, the
 * panel shows the server's reason beside the disabled Approve and "Who can approve: <names>" below it, or only the reason when
 * nobody can; an approver who holds only connectors.publish (no manage) gets an enabled Approve and no Withdraw; and a
 * 409 SUBMISSION_ALREADY_PENDING from a submit shows the server's own message.
 */
import { fireEvent, screen, waitFor } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import { ApiError } from '@/shared/api/errors';
import { PERMISSIONS } from '@/features/auth/permissions';
import { CONN_ID, renderFramework } from '@/shared/test/connectorFrameworkFixtures';
import { fakeWizardClient, submissionView } from '@/shared/test/connectionWizardFixtures';
import { describeFrameworkFailure } from '../connectorDisplay';
import { ApprovalPanel } from './ApprovalPanel';

const APPROVE_ONLY = [PERMISSIONS.agentsView, PERMISSIONS.connectorsPublish];
const MANAGE_AND_PUBLISH = [PERMISSIONS.agentsView, PERMISSIONS.connectorsManage, PERMISSIONS.connectorsPublish];

/** Mounts the panel with a view carrying the given approval guidance. */
function mount(approval: NonNullable<ReturnType<typeof submissionView>['approval']>, codes: readonly string[]) {
  const client = fakeWizardClient({ getLatestSubmission: vi.fn().mockResolvedValue(submissionView({ approval })) });
  renderFramework(<ApprovalPanel connectionId={CONN_ID} />, { codes, clients: { connectionWizardClient: client } });
  return client;
}

describe('ApprovalPanel approval guidance', () => {
  it('shows the reason beside a disabled Approve and who can approve below it', async () => {
    mount({ canApprove: false, reasonCode: 'MAKER', reason: 'You prepared or submitted this connection, so someone else must approve it.', eligibleApprovers: ['Priya Nair', 'Omar Haddad'], noEligibleApprover: false }, MANAGE_AND_PUBLISH);
    expect(await screen.findByTestId('approve-reason')).toHaveTextContent('You prepared or submitted this connection, so someone else must approve it.');
    expect(screen.getByRole('button', { name: 'Approve' })).toBeDisabled();
    expect(screen.getByTestId('eligible-approvers')).toHaveTextContent('Who can approve: Priya Nair, Omar Haddad');
  });

  it('shows only the reason when nobody can approve', async () => {
    mount({ canApprove: false, reasonCode: 'NO_ELIGIBLE_APPROVER', reason: 'Nobody in this tenant can approve it yet: ask an administrator to give someone the Approver persona.', eligibleApprovers: [], noEligibleApprover: true }, MANAGE_AND_PUBLISH);
    expect(await screen.findByTestId('approve-reason')).toHaveTextContent('Nobody in this tenant can approve it yet');
    expect(screen.queryByTestId('eligible-approvers')).not.toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Approve' })).toBeDisabled();
  });

  it('shows a disabled Approve with the reason to a user without publish rights', async () => {
    mount({ canApprove: false, reasonCode: 'NO_PUBLISH_PERMISSION', reason: 'You do not have permission to approve connections.', eligibleApprovers: ['Priya Nair'], noEligibleApprover: false }, [PERMISSIONS.agentsView]);
    expect(await screen.findByTestId('approve-reason')).toHaveTextContent('You do not have permission to approve connections.');
    expect(screen.getByRole('button', { name: 'Approve' })).toBeDisabled();
  });

  it('enables Approve for a publish-only approver, with no reason and no Withdraw, and approves', async () => {
    const client = mount({ canApprove: true, reasonCode: 'CAN_APPROVE', reason: '', eligibleApprovers: ['Priya Nair'], noEligibleApprover: false }, APPROVE_ONLY);
    const approve = await screen.findByRole('button', { name: 'Approve' });
    expect(approve).toBeEnabled();
    expect(screen.queryByTestId('approve-reason')).not.toBeInTheDocument();
    expect(screen.queryByTestId('eligible-approvers')).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Withdraw submission' })).not.toBeInTheDocument();
    fireEvent.click(approve);
    fireEvent.click(screen.getAllByRole('button', { name: 'Approve' }).at(-1)!);
    await waitFor(() => expect(client.approve).toHaveBeenCalled());
  });

  it('a manage user still sees Withdraw submission (unchanged)', async () => {
    mount({ canApprove: true, reasonCode: 'CAN_APPROVE', reason: '', eligibleApprovers: [], noEligibleApprover: true }, MANAGE_AND_PUBLISH);
    expect(await screen.findByRole('button', { name: 'Withdraw submission' })).toBeEnabled();
  });
});

describe('submit conflict wording', () => {
  it('shows the server message for a 409 SUBMISSION_ALREADY_PENDING', () => {
    const message = 'Asha Rao already has this connection waiting for approval. Ask them to withdraw it, or ask an administrator.';
    const failure = describeFrameworkFailure(new ApiError(message, 409, 'unknown', 'SUBMISSION_ALREADY_PENDING'), 'submit this connection');
    expect(failure.message).toBe(message);
    expect(failure.kind).toBe('conflict');
  });
});
