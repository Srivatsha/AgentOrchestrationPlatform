/**
 * File: ConnectionsPage.approver.test.tsx
 * Added 2026-11-25 (starter agents 2). A user holding connectors.publish but not connectors.manage (the Approver persona) can open
 * Configure > Connections read-only: the list, a connection's page and the approval panel with an enabled Approve, with no
 * Add connection, Advanced tab, edit, Test, Discover, archive or withdraw controls, and the wizard route shows a plain notice.
 * A manage user keeps the full page. Also covers the nav link and route guard accepting either permission.
 */
import { render, screen, within } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { describe, expect, it, vi } from 'vitest';
import { PERMISSIONS } from '@/features/auth/permissions';
import { RouteGuard } from '@/features/auth/RouteGuard';
import { NAV_GROUPS } from '@/app/navConfig';
import { visibleNavGroups } from '@/app/navVisibility';
import { CONNECTION, CONNECTION_DETAIL, fakeConnectionsClient } from '@/shared/test/connectorFrameworkFixtures';
import { fakeWizardClient, submissionView } from '@/shared/test/connectionWizardFixtures';
import { renderHub } from '@/shared/test/agentHubFixtures';
import { AuthContextTestHarness } from '@/features/auth/testHarness';
import { ConnectionsPage } from './ConnectionsPage';

const APPROVER = [PERMISSIONS.agentsView, PERMISSIONS.connectorsPublish];
const ADMIN = [PERMISSIONS.agentsView, PERMISSIONS.connectorsManage, PERMISSIONS.connectorsPublish];
const OWNED = { ...CONNECTION, definitionOwned: true };

/** A connections client whose one connection is owned (wizard-made) and has a draft. */
const client = () =>
  fakeConnectionsClient({
    listConnections: vi.fn().mockResolvedValue([OWNED]),
    getConnection: vi.fn().mockResolvedValue({ connection: OWNED, revisions: CONNECTION_DETAIL.revisions }),
  });

/** A wizard client whose submission the caller may approve. */
const wizard = () =>
  fakeWizardClient({
    getLatestSubmission: vi.fn().mockResolvedValue(submissionView({ approval: { canApprove: true, reasonCode: 'CAN_APPROVE', reason: '', eligibleApprovers: ['Priya Nair'], noEligibleApprover: false } })),
  });

describe('Connections for an approve-only user', () => {
  it('shows the Connections nav link for connectors.publish alone, and hides it with neither', () => {
    const labels = (codes: string[]) => visibleNavGroups(NAV_GROUPS, codes).flatMap((g) => g.items.map((i) => i.label));
    expect(labels([PERMISSIONS.connectorsPublish])).toContain('Connections');
    expect(labels([PERMISSIONS.connectorsManage])).toContain('Connections');
    expect(labels([PERMISSIONS.agentsView])).not.toContain('Connections');
  });

  it('the route guard admits either permission and turns others away', () => {
    const open = (codes: string[]) =>
      render(
        <MemoryRouter initialEntries={['/connections']}>
          <AuthContextTestHarness session={{ userId: 'u1' } as never} permissions={codes}>
            <RouteGuard anyOf={[PERMISSIONS.connectorsManage, PERMISSIONS.connectorsPublish]}>
              <p>page body</p>
            </RouteGuard>
          </AuthContextTestHarness>
        </MemoryRouter>,
      );
    const a = open([PERMISSIONS.connectorsPublish]);
    expect(screen.getByText('page body')).toBeInTheDocument();
    a.unmount();
    open([PERMISSIONS.agentsView]);
    expect(screen.queryByText('page body')).toBeNull();
  });

  it('lists connections with no Add connection, no Advanced tab and no new-connection button', async () => {
    renderHub(<ConnectionsPage />, { codes: APPROVER, url: '/connections', clients: { connectionsClient: client(), connectionWizardClient: wizard() } });
    expect(await screen.findByRole('region', { name: 'Connections' })).toBeInTheDocument();
    expect(screen.queryByRole('tab', { name: 'Advanced' })).toBeNull();
    expect(screen.queryByRole('button', { name: 'Add connection' })).toBeNull();
    expect(screen.queryByRole('button', { name: 'New connection from a definition' })).toBeNull();
  });

  it('ignores ?tab=advanced and shows the plain notice on the wizard route', async () => {
    renderHub(<ConnectionsPage />, { codes: APPROVER, url: '/connections?add=1', clients: { connectionsClient: client(), connectionWizardClient: wizard() } });
    expect(await screen.findByText('You can view and approve connections, not change them.')).toBeInTheDocument();
  });

  it('a connection opens read-only with an enabled Approve and no change controls', async () => {
    renderHub(<ConnectionsPage />, { codes: APPROVER, url: `/connections?connection=${CONNECTION.connectionId}&ctab=approval`, clients: { connectionsClient: client(), connectionWizardClient: wizard() } });
    const panel = await screen.findByTestId('approval-panel');
    expect(within(panel).getByRole('button', { name: 'Approve' })).toBeEnabled();
    expect(within(panel).queryByRole('button', { name: 'Withdraw submission' })).toBeNull();
    for (const name of ['Archive connection', 'Discard draft', 'Save draft', 'Submit for approval', 'Continue setup', 'Edit (new draft)']) {
      expect(screen.queryByRole('button', { name })).toBeNull();
    }
    expect(screen.queryByRole('textbox', { name: /^Name/ })).toBeNull();
  });

  it('a manage user keeps Add connection, the Advanced tab and Withdraw', async () => {
    const first = renderHub(<ConnectionsPage />, { codes: ADMIN, url: '/connections', clients: { connectionsClient: client(), connectionWizardClient: wizard() } });
    expect(await screen.findByRole('button', { name: 'Add connection' })).toBeInTheDocument();
    expect(screen.getByRole('tab', { name: 'Advanced' })).toBeInTheDocument();
    first.unmount();
    renderHub(<ConnectionsPage />, { codes: ADMIN, url: `/connections?connection=${CONNECTION.connectionId}&ctab=approval`, clients: { connectionsClient: client(), connectionWizardClient: wizard() } });
    expect(await screen.findByRole('button', { name: 'Withdraw submission' })).toBeInTheDocument();
  });
});
