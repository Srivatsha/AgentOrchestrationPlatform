/**
 * File: ProjectLinksTab.test.tsx
 * Added 2026-11-26 (build-project-connections A8). Component tests of the connection's Projects tab with the link client faked: the rows with
 * their login and status words, the buttons each row shows (from the server's can* flags), Remove and Withdraw asking first, "+ Link a project"
 * offering only projects not yet linked (and "Workflows outside a project" to a tenant Admin), the How it works box, and the "Projects (N)" tab
 * on the connection page for people who manage or publish connectors (and no tab for anyone else).
 */
import { fireEvent, screen, waitFor, within } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import { PERMISSIONS } from '@/features/auth/permissions';
import type { IProjectClient } from '@/shared/api/IProjectClient';
import { CONNECTION, fakeConnectionsClient, renderFramework } from '@/shared/test/connectorFrameworkFixtures';
import { fakeWizardClient } from '@/shared/test/connectionWizardFixtures';
import { LINK_CONN, LINK_PROJECT_AP, LINK_PROJECT_ME, LINK_PROJECT_VO, fakeLinksClient, linkRow, mockupRows } from '@/shared/test/projectLinksFixtures';
import { ConnectionDetail } from '../ConnectionDetail';
import { ProjectLinksTab } from './ProjectLinksTab';

const projects = [LINK_PROJECT_AP, LINK_PROJECT_VO, LINK_PROJECT_ME, { id: 'a1111111-0000-0000-0000-000000000004', name: 'Customer Onboarding' }].map((p) => ({ projectId: p.id, name: p.name, statusCode: 'Active' }));
const projectClient = { listProjects: vi.fn(async () => projects) } as unknown as IProjectClient;

/** Mounts the tab with the given links. */
function mountTab(rows = mockupRows(), codes: readonly string[] = [PERMISSIONS.connectorsManage, PERMISSIONS.connectorsPublish], links = fakeLinksClient()) {
  const reload = vi.fn();
  renderFramework(<ProjectLinksTab connection={LINK_CONN} canLink links={{ status: 'ready', data: rows }} reload={reload} />, { codes, clients: { projectLinksClient: links, projectClient } });
  return { links, reload };
}

describe('ProjectLinksTab rows', () => {
  it('lists each project with its login, data and status words', async () => {
    mountTab();
    const ap = screen.getByTestId(`link-row-${LINK_PROJECT_AP.id}`);
    expect(within(ap).getByText('Accounts Payable')).toBeInTheDocument();
    expect(within(ap).getByText('AP service account (project asset)')).toBeInTheDocument();
    expect(within(ap).getByTestId('status-chip')).toHaveTextContent('Approved');
    const me = screen.getByTestId(`link-row-${LINK_PROJECT_ME.id}`);
    expect(within(me).getByText('Finance shared reader (shared asset)')).toBeInTheDocument();
    expect(within(me).getByTestId('status-chip')).toHaveTextContent('Waiting for approval');
    expect(screen.getByTestId('how-it-works')).toHaveTextContent('A project that is not listed here cannot use this connection.');
  });

  it('shows only the buttons the server allows', () => {
    mountTab();
    const ap = screen.getByTestId(`link-row-${LINK_PROJECT_AP.id}`);
    expect(within(ap).getByRole('button', { name: /Change login/ })).toBeInTheDocument();
    expect(within(ap).getByRole('button', { name: /Change data/ })).toBeInTheDocument();
    expect(within(ap).getByRole('button', { name: /Remove/ })).toBeInTheDocument();
    expect(within(ap).queryByRole('button', { name: /Withdraw/ })).toBeNull();
    const me = screen.getByTestId(`link-row-${LINK_PROJECT_ME.id}`);
    expect(within(me).getByRole('button', { name: /Withdraw/ })).toBeInTheDocument();
    expect(within(me).getByRole('button', { name: /Review/ })).toBeInTheDocument();
    expect(within(me).queryByRole('button', { name: /Change login/ })).toBeNull();
  });

  it('shows "Workflows outside a project", a carried over mark and a read-only manage row without buttons', () => {
    mountTab([
      linkRow({ project: null, origin: 'CarriedOver' }),
      linkRow({ linkId: 'z', project: LINK_PROJECT_VO, login: { assetId: null, name: 'Project login', scope: 'project', kindLabel: 'SQL login' }, canChange: false, canRemove: false, canWithdraw: false }),
    ]);
    const outside = screen.getByTestId('link-row-outside');
    expect(within(outside).getByText('Workflows outside a project')).toBeInTheDocument();
    expect(within(outside).getByText('carried over')).toBeInTheDocument();
    const hidden = screen.getByTestId(`link-row-${LINK_PROJECT_VO.id}`);
    expect(within(hidden).getByText('Project login (project asset)')).toBeInTheDocument();
    expect(within(hidden).queryAllByRole('button')).toHaveLength(0);
  });

  it('says no project can use the connection when there are no links', () => {
    mountTab([]);
    expect(screen.getByTestId('no-links')).toHaveTextContent('No project can use this connection yet.');
  });
});

describe('ProjectLinksTab actions', () => {
  it('asks before removing, then removes and reloads', async () => {
    const { links, reload } = mountTab();
    const ap = screen.getByTestId(`link-row-${LINK_PROJECT_AP.id}`);
    fireEvent.click(within(ap).getByRole('button', { name: /Remove/ }));
    expect(links.remove).not.toHaveBeenCalled();
    const dialog = await screen.findByRole('dialog', { name: 'Remove link' });
    expect(dialog).toHaveTextContent('runs that start after this fail at the step');
    fireEvent.click(within(dialog).getByRole('button', { name: 'Remove' }));
    await waitFor(() => expect(links.remove).toHaveBeenCalledWith(mockupRows()[0].linkId));
    await waitFor(() => expect(reload).toHaveBeenCalled());
  });

  it('asks before withdrawing the open change, then withdraws it by its revision', async () => {
    const { links } = mountTab();
    const me = screen.getByTestId(`link-row-${LINK_PROJECT_ME.id}`);
    fireEvent.click(within(me).getByRole('button', { name: /Withdraw/ }));
    const dialog = await screen.findByRole('dialog', { name: 'Withdraw request' });
    fireEvent.click(within(dialog).getByRole('button', { name: 'Withdraw' }));
    await waitFor(() => expect(links.withdraw).toHaveBeenCalledWith('e1111111-0000-0000-0000-000000000001'));
  });

  it('opens Review for a waiting change', async () => {
    mountTab();
    const me = screen.getByTestId(`link-row-${LINK_PROJECT_ME.id}`);
    fireEvent.click(within(me).getByRole('button', { name: /Review/ }));
    expect(await screen.findByRole('dialog', { name: 'Approve a project link' })).toBeInTheDocument();
  });

  it('opens Link a project with only the projects not yet linked, and offers "outside a project" to an Admin', async () => {
    mountTab(mockupRows(), [PERMISSIONS.connectorsManage, PERMISSIONS.personasManage]);
    fireEvent.click(screen.getByRole('button', { name: '+ Link a project' }));
    const select = await screen.findByLabelText('Project');
    const names = Array.from(select.querySelectorAll('option')).map((o) => o.textContent);
    expect(names).toEqual(['Choose a project', 'Customer Onboarding', 'Workflows outside a project']);
  });

  it('does not offer "outside a project" to someone who is not an Admin', async () => {
    mountTab(mockupRows(), [PERMISSIONS.connectorsManage]);
    fireEvent.click(screen.getByRole('button', { name: '+ Link a project' }));
    const select = await screen.findByLabelText('Project');
    expect(Array.from(select.querySelectorAll('option')).map((o) => o.textContent)).toEqual(['Choose a project', 'Customer Onboarding']);
  });
});

describe('Projects tab on the connection page', () => {
  /** Mounts the connection page. */
  function mountPage(codes: readonly string[], links = fakeLinksClient()) {
    renderFramework(<ConnectionDetail connectionId={CONNECTION.connectionId} />, {
      codes,
      url: '/connections?ctab=projects',
      clients: { connectionsClient: fakeConnectionsClient(), connectionWizardClient: fakeWizardClient(), projectLinksClient: links, projectClient },
    });
    return links;
  }

  it('shows "Projects (3)" and its rows to a connector manager', async () => {
    const links = mountPage([PERMISSIONS.agentsView, PERMISSIONS.connectorsManage]);
    await screen.findByRole('tab', { name: 'Projects (3)' });
    expect(await screen.findByTestId('projects-tab')).toBeInTheDocument();
    expect(links.listForConnection).toHaveBeenCalledWith(CONNECTION.connectionId);
  });

  it('has no Projects tab and asks the server for nothing for someone who neither manages nor publishes connectors', async () => {
    const links = mountPage([PERMISSIONS.agentsView]);
    await screen.findByRole('heading', { level: 1, name: 'Orders production' });
    expect(screen.queryByRole('tab', { name: /Projects/ })).toBeNull();
    expect(links.listForConnection).not.toHaveBeenCalled();
  });
});
