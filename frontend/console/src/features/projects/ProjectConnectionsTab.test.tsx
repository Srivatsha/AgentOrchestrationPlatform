/**
 * File: ProjectConnectionsTab.test.tsx
 * Added 2026-11-26 (build-project-connections A8). Tests of a project's Connections tab with the link client faked: the table (Connection, Type,
 * Signs in with, Status, Used by), its footer line, "+ Use a connection" opening the Link flow with the project fixed and the linkable connections
 * to pick from (a plain message when the caller is not a project admin), and the "Connections (N)" tab on the Projects page.
 */
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import { ClientProvider } from '@/shared/api/ClientProvider';
import { ApiError } from '@/shared/api/errors';
import { PERMISSIONS } from '@/features/auth/permissions';
import { ALL_CODES, AuthContextTestHarness } from '@/features/auth/testHarness';
import { FakeProjectClient } from '@/shared/test/fakeClients';
import type { IDashboardClient } from '@/shared/api/IDashboardClient';
import { LINK_CONN, LINK_PROJECT_AP, fakeLinksClient, projectSideRow } from '@/shared/test/projectLinksFixtures';
import { ProjectConnectionsTab, usedByWords } from './ProjectConnectionsTab';
import { ProjectsPage } from './ProjectsPage';

vi.mock('@/features/studio/components/ProjectWorkflowsTab/ProjectWorkflowsTab', () => ({ ProjectWorkflowsTab: () => null }));

const rows = [
  projectSideRow(),
  projectSideRow({
    linkId: 'f2',
    connection: { id: 'c2', name: 'AP inbox', typeKey: 'mailbox' },
    usedBy: { workflows: 0, intakes: 1 },
    login: { assetId: 'x', name: 'AP service account', scope: 'project', kindLabel: 'Mailbox login' },
  }),
  projectSideRow({ linkId: 'f3', connection: { id: 'c3', name: 'Supplier Portal', typeKey: 'browser' }, status: 'WaitingForApproval', usedBy: { workflows: 0, intakes: 0 }, canChange: false, canWithdraw: true, pendingRevisionId: 'rev-3' }),
];

/** Mounts the tab. */
function mountTab(links = fakeLinksClient({ listForProject: vi.fn(async () => rows) })) {
  const reload = vi.fn();
  render(
    <MemoryRouter>
      <AuthContextTestHarness session={null} permissions={[PERMISSIONS.connectorsPublish]}>
        <ClientProvider clients={{ projectLinksClient: links }}>
          <ProjectConnectionsTab project={LINK_PROJECT_AP} links={{ status: 'ready', data: rows }} reload={reload} />
        </ClientProvider>
      </AuthContextTestHarness>
    </MemoryRouter>,
  );
  return { links, reload };
}

describe('usedByWords', () => {
  it('words workflows and intakes, and "Not used yet"', () => {
    expect(usedByWords({ workflows: 2, intakes: 0 })).toBe('2 workflows');
    expect(usedByWords({ workflows: 1, intakes: 1 })).toBe('1 workflow, 1 email intake');
    expect(usedByWords({ workflows: 0, intakes: 0 })).toBe('Not used yet');
  });
});

describe('ProjectConnectionsTab', () => {
  it('lists each connection with its type, login, status and what uses it', () => {
    mountTab();
    const erp = screen.getByTestId('project-link-c1111111-0000-0000-0000-000000000001');
    expect(within(erp).getByText('ERP database')).toBeInTheDocument();
    expect(within(erp).getByText('SQL Server')).toBeInTheDocument();
    expect(within(erp).getByText('AP service account (project asset)')).toBeInTheDocument();
    expect(within(erp).getByTestId('status-chip')).toHaveTextContent('Approved');
    expect(within(erp).getByText('2 workflows')).toBeInTheDocument();
    expect(within(screen.getByTestId('project-link-c2')).getByText('1 email intake')).toBeInTheDocument();
    expect(within(screen.getByTestId('project-link-c3')).getByTestId('status-chip')).toHaveTextContent('Waiting for approval');
    expect(screen.getByTestId('connections-footer')).toHaveTextContent('Connections are created once for the whole tenant (Configure > Connections).');
  });

  it('opens Use a connection with the project fixed and the linkable connections to pick from', async () => {
    const links = fakeLinksClient({ listLinkable: vi.fn(async () => [{ connectionId: LINK_CONN.id, name: LINK_CONN.name, typeKey: LINK_CONN.typeKey, target: 'erp-sql.corp.local' }]) });
    mountTab(links);
    fireEvent.click(screen.getByRole('button', { name: '+ Use a connection' }));
    const select = await screen.findByLabelText('Connection');
    expect(links.listLinkable).toHaveBeenCalledWith(LINK_PROJECT_AP.id);
    expect(Array.from(select.querySelectorAll('option')).map((o) => o.textContent)).toEqual(['Choose a connection', 'ERP database (SQL Server)']);
    fireEvent.change(select, { target: { value: LINK_CONN.id } });
    await screen.findByTestId('kind-line');
    expect(links.getChoices).toHaveBeenCalledWith(LINK_CONN.id, LINK_PROJECT_AP.id);
  });

  it('says plainly when the caller is not a project admin', async () => {
    const links = fakeLinksClient({ listLinkable: vi.fn().mockRejectedValue(new ApiError('Forbidden', 403, 'forbidden')) });
    mountTab(links);
    fireEvent.click(screen.getByRole('button', { name: '+ Use a connection' }));
    expect(await screen.findByText('Only a project admin can link a connection to this project.')).toBeInTheDocument();
  });

  it('shows an empty note when the project has no connection yet', () => {
    render(
      <MemoryRouter>
        <AuthContextTestHarness session={null} permissions={[]}>
          <ClientProvider clients={{ projectLinksClient: fakeLinksClient() }}>
            <ProjectConnectionsTab project={LINK_PROJECT_AP} links={{ status: 'ready', data: [] }} reload={vi.fn()} />
          </ClientProvider>
        </AuthContextTestHarness>
      </MemoryRouter>,
    );
    expect(screen.getByTestId('no-connections')).toHaveTextContent('This project cannot use any connection yet.');
  });
});

describe('Connections tab on the Projects page', () => {
  it('shows "Connections (3)" and opens its table from ?tab=connections', async () => {
    const projectClient = new FakeProjectClient([
      { projectId: LINK_PROJECT_AP.id, tenantId: 't', name: LINK_PROJECT_AP.name, description: null, statusCode: 'Active', createdBy: 'u', createdAt: '2026-11-01T00:00:00Z' },
    ]);
    const links = fakeLinksClient({ listForProject: vi.fn(async () => rows) });
    render(
      <MemoryRouter initialEntries={[`/projects/${LINK_PROJECT_AP.id}?tab=connections`]}>
        <AuthContextTestHarness session={null} permissions={ALL_CODES}>
          <ClientProvider clients={{ projectClient, projectLinksClient: links, dashboardClient: { getProjectMetrics: vi.fn(() => new Promise(() => undefined)) } as unknown as IDashboardClient }}>
            <Routes>
              <Route path="/projects/:projectId?" element={<ProjectsPage />} />
            </Routes>
          </ClientProvider>
        </AuthContextTestHarness>
      </MemoryRouter>,
    );
    expect(await screen.findByRole('tab', { name: 'Connections (3)' })).toBeInTheDocument();
    expect(await screen.findByTestId('project-connections-tab')).toBeInTheDocument();
    await waitFor(() => expect(links.listForProject).toHaveBeenCalledWith(LINK_PROJECT_AP.id));
  });
});
