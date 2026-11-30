/**
 * File: ProjectLinksApprovalsTab.test.tsx
 * Added 2026-11-26 (build-project-connections A8). Tests of Approvals > Project links with the link client faked: the tab exists only for a person
 * who holds connectors.publish (and `?view=links` without it falls back to Inbox), it lists the pending requests with the requester and
 * marks the caller's own, Review opens the approval panel (own request: Approve off with the plain sentence), and a decision reloads the list.
 */
import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { describe, expect, it } from 'vitest';
import { ClientProvider } from '@/shared/api/ClientProvider';
import { PERMISSIONS } from '@/features/auth/permissions';
import { AuthContextTestHarness } from '@/features/auth/testHarness';
import { FakeApprovalClient, FakeProjectClient } from '@/shared/test/fakeClients';
import { LINK_REV_PENDING, fakeLinksClient, pendingLink, revisionView } from '@/shared/test/projectLinksFixtures';
import { ApprovalInboxPage } from './ApprovalInboxPage';

const SESSION = { userId: 'u-1', tenantId: 't-1', expiresAtUtc: new Date('2099-01-01T00:00:00Z') };

/** Renders the inbox at a URL with the given permissions and link client. */
function renderInbox(entry: string, permissions: readonly string[], links = fakeLinksClient()) {
  render(
    <AuthContextTestHarness session={SESSION} permissions={permissions}>
      <ClientProvider clients={{ approvalClient: new FakeApprovalClient([]), projectClient: new FakeProjectClient(), projectLinksClient: links }}>
        <MemoryRouter initialEntries={[entry]}>
          <ApprovalInboxPage />
        </MemoryRouter>
      </ClientProvider>
    </AuthContextTestHarness>,
  );
  return links;
}

describe('Approvals > Project links tab', () => {
  it('is offered only to connectors.publish holders', async () => {
    renderInbox('/approvals', [PERMISSIONS.approvalsResolve]);
    await screen.findByRole('tab', { name: 'Inbox' });
    expect(screen.queryByRole('tab', { name: 'Project links' })).toBeNull();
  });

  it('shows the tab to a publish holder and lists the pending requests', async () => {
    const links = renderInbox('/approvals?view=links', [PERMISSIONS.approvalsResolve, PERMISSIONS.connectorsPublish]);
    expect(await screen.findByRole('tab', { name: 'Project links', selected: true })).toBeInTheDocument();
    const row = await screen.findByTestId(`pending-link-${LINK_REV_PENDING}`);
    expect(row).toHaveTextContent('Month-end Close');
    expect(row).toHaveTextContent('ERP database');
    expect(row).toHaveTextContent('New link');
    expect(row).toHaveTextContent('Finance shared reader (shared asset)');
    expect(row).toHaveTextContent('Sam K.');
    expect(links.listPending).toHaveBeenCalled();
  });

  it('falls back to Inbox when ?view=links is opened without the permission, and never asks for the list', async () => {
    const links = renderInbox('/approvals?view=links', [PERMISSIONS.approvalsResolve]);
    await screen.findByRole('tab', { name: 'Inbox', selected: true });
    expect(screen.queryByTestId('links-tab')).toBeNull();
    expect(links.listPending).not.toHaveBeenCalled();
  });

  it('marks the caller\'s own request and opens the panel with Approve off', async () => {
    const links = fakeLinksClient({
      listPending: async () => [pendingLink({ isOwnRequest: true })],
      getRevision: async () => revisionView({ canApprove: false }),
    });
    renderInbox('/approvals?view=links', [PERMISSIONS.connectorsPublish], links);
    const row = await screen.findByTestId(`pending-link-${LINK_REV_PENDING}`);
    expect(row).toHaveTextContent('Your request');
    fireEvent.click(screen.getByRole('button', { name: /Review the request for Month-end Close and ERP database/ }));
    expect(await screen.findByTestId('cannot-approve')).toHaveTextContent('You cannot approve your own request.');
    expect(screen.getByRole('button', { name: 'Approve' })).toBeDisabled();
  });

  it('approves from the panel and reloads the list', async () => {
    const links = renderInbox('/approvals?view=links', [PERMISSIONS.connectorsPublish]);
    fireEvent.click(await screen.findByRole('button', { name: /Review the request/ }));
    fireEvent.click(await screen.findByRole('button', { name: 'Approve' }));
    await waitFor(() => expect(links.approve).toHaveBeenCalledWith(LINK_REV_PENDING, undefined));
    await waitFor(() => expect(links.listPending).toHaveBeenCalledTimes(2));
    expect(await screen.findByText('Approved. Runs can use it now.')).toBeInTheDocument();
  });

  it('says so when nothing is waiting', async () => {
    const links = fakeLinksClient({ listPending: async () => [] });
    renderInbox('/approvals?view=links', [PERMISSIONS.connectorsPublish], links);
    expect(await screen.findByText('No project link requests are waiting.')).toBeInTheDocument();
  });
});
