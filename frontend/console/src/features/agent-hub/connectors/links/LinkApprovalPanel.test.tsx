/**
 * File: LinkApprovalPanel.test.tsx
 * Added 2026-11-26 (build-project-connections A8). Component tests of the project link approval panel with the link client faked: the summary
 * rows (project, connection, destination, login with its origin, "That login also reaches" lines, what runs may do), a change showing what it
 * replaces, Approve and Reject (Reject confirmed first) with the optional comment, the requester's own request leaving both buttons off with
 * "You cannot approve your own request.", and a refusal shown in the server's words.
 */
import { fireEvent, screen, waitFor, within } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import { ApiError } from '@/shared/api/errors';
import { renderHub } from '@/shared/test/agentHubFixtures';
import { LINK_REV_PENDING, fakeLinksClient, revisionView } from '@/shared/test/projectLinksFixtures';
import { LinkApprovalDialog } from './LinkApprovalPanel';

/** Mounts the panel over a fake client. */
function mount(links = fakeLinksClient()) {
  const onDecided = vi.fn();
  renderHub(<LinkApprovalDialog revisionId={LINK_REV_PENDING} onClose={vi.fn()} onDecided={onDecided} />, { clients: { projectLinksClient: links } });
  return { links, onDecided };
}

describe('LinkApprovalDialog', () => {
  it('shows the summary rows, the login origin and the also-reaches lines', async () => {
    mount();
    const panel = await screen.findByTestId('link-approval');
    await within(panel).findByText(/New link: Month-end Close uses ERP database/);
    expect(within(panel).getByText(/Requested by Sam K\./)).toBeInTheDocument();
    expect(within(panel).getByText('erp-sql.corp.local, database ErpMain (approved destination)')).toBeInTheDocument();
    expect(screen.getByTestId('row-login')).toHaveTextContent('Finance shared reader (shared asset)');
    expect(screen.getByTestId('login-origin')).toHaveTextContent('Shared login');
    expect(screen.getByTestId('also-reaches')).toHaveTextContent('Finance reporting database (approved for Month-end Close)');
    expect(screen.getByTestId('row-scope')).toHaveTextContent('Everything this connection offers (6)');
    expect(screen.queryByTestId('cannot-approve')).toBeNull();
    expect(screen.getByRole('button', { name: 'Approve' })).toBeEnabled();
  });

  it('shows what a change replaces and a connection-own also-reaches line', async () => {
    const links = fakeLinksClient({
      getRevision: vi.fn(async () =>
        revisionView({
          changeKind: 'ChangeLoginAndData',
          previousLogin: { assetId: 'x', name: 'Old reader', scope: 'project', kindLabel: 'SQL login' },
          dataScope: { mode: 'selected', operations: [{ key: 'a', displayName: 'Read invoices', kind: 'Table' }], totalOperations: 6 },
          previousDataScope: { mode: 'all', operations: [], totalOperations: 6 },
          alsoReaches: [{ connectionName: 'ERP database', projectName: null, via: 'connection' }],
        }),
      ),
    });
    mount(links);
    await screen.findByText(/Change of login and data: Month-end Close uses ERP database/);
    expect(screen.getByText('Old reader (project asset)')).toBeInTheDocument();
    expect(screen.getByTestId('row-scope')).toHaveTextContent('Only 1 of 6: Read invoices');
    expect(screen.getByText('Everything this connection offers (6)')).toBeInTheDocument();
    expect(screen.getByTestId('also-reaches')).toHaveTextContent("ERP database (this connection's own login)");
  });

  it('approves with the comment', async () => {
    const { links, onDecided } = mount();
    await screen.findByTestId('link-approval');
    fireEvent.change(await screen.findByLabelText('Comment (optional)'), { target: { value: 'Checked with finance' } });
    fireEvent.click(screen.getByRole('button', { name: 'Approve' }));
    await waitFor(() => expect(links.approve).toHaveBeenCalledWith(LINK_REV_PENDING, 'Checked with finance'));
    expect(onDecided).toHaveBeenCalledWith('Approved. Runs can use it now.');
  });

  it('asks before rejecting and then rejects', async () => {
    const { links, onDecided } = mount();
    fireEvent.click(await screen.findByRole('button', { name: 'Reject' }));
    expect(links.reject).not.toHaveBeenCalled();
    const confirm = await screen.findByRole('dialog', { name: 'Reject this request' });
    fireEvent.click(within(confirm).getByRole('button', { name: 'Reject' }));
    await waitFor(() => expect(links.reject).toHaveBeenCalledWith(LINK_REV_PENDING, undefined));
    expect(onDecided).toHaveBeenCalledWith(expect.stringContaining('Rejected'));
  });

  it('turns both buttons off and says why for the requester', async () => {
    const links = fakeLinksClient({ getRevision: vi.fn(async () => revisionView({ canApprove: false, cannotApproveReason: null })) });
    mount(links);
    expect(await screen.findByTestId('cannot-approve')).toHaveTextContent('You cannot approve your own request.');
    expect(screen.getByRole('button', { name: 'Approve' })).toBeDisabled();
    expect(screen.getByRole('button', { name: 'Reject' })).toBeDisabled();
  });

  it('shows the server sentence when the decision is refused', async () => {
    const err = Object.assign(new ApiError('Conflict', 409, 'already-resolved', 'ALREADY_DECIDED'), { detail: 'Someone else already decided this request.' });
    const links = fakeLinksClient({ approve: vi.fn().mockRejectedValue(err) });
    const { onDecided } = mount(links);
    fireEvent.click(await screen.findByRole('button', { name: 'Approve' }));
    expect(await screen.findByTestId('decision-failure')).toHaveTextContent('Someone else already decided this request.');
    expect(onDecided).not.toHaveBeenCalled();
  });

  it('words a failed load', async () => {
    const links = fakeLinksClient({ getRevision: vi.fn().mockRejectedValue(new ApiError('Not found', 404, 'not-found')) });
    mount(links);
    expect(await screen.findByText(/That item was not found/)).toBeInTheDocument();
  });
});
