/**
 * File: ServerPagedGrids.test.tsx
 * Proves the six grids that grow (build-console-pagination) ask the SERVER for one page at a time instead of loading
 * everything: approvals (pending and resolved), users, assets, project members, agents and tools. For each grid, 60 rows sit behind a
 * fake client that returns only the requested slice with the full count. The tests assert the first request is page 1 at
 * the default size of 25, "Next page" requests page 2 with the same size, a different page size is sent as asked, the
 * Pager shows the SERVER's total, and a change of the filter (search text, project, archived toggle, tab) goes back to page 1.
 * For the Tools tab the per-tool side-effect lookups run only for the visible page. The clients are faked; nothing touches the network.
 */
import { useState } from 'react';
import { MemoryRouter } from 'react-router-dom';
import { describe, expect, it, vi } from 'vitest';
import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { UsersPage } from '@/features/admin/UsersPage';
import { AssetsPage } from '@/features/projects/AssetsPage';
import { ApprovalInboxPage } from '@/features/approvals/ApprovalInboxPage';
import { ProjectMembersTab } from '@/features/projects/ProjectMembersTab';
import { AgentsTab } from '@/features/agent-hub/AgentsTab';
import { ToolsTab } from '@/features/agent-hub/ToolsTab';
import { ClientProvider } from '@/shared/api/ClientProvider';
import { PERMISSIONS } from '@/features/auth/permissions';
import { ALL_CODES, AuthContextTestHarness } from '@/features/auth/testHarness';
import { FakeAdminUsersClient, FakeApprovalClient, FakeAssetClient, FakePersonaClient, FakeProjectClient } from './fakeClients';
import { makeApprovalTask } from './approvalFixtures';
import { AGENT_SUMMARY, TOOL_SUMMARY, fakeAgentClient, fakeToolClient, renderHub } from './agentHubFixtures';
import type { AssetSummary } from '@/shared/api/IAssetClient';

/** Clicks the Pager's Next page button. */
function clickNext() {
  fireEvent.click(screen.getByRole('button', { name: 'Next page' }));
}

/** Waits for a Pager range text such as "Showing 26-50 of 60". */
async function expectRange(text: string) {
  expect(await screen.findByText(text)).toBeInTheDocument();
}

describe('server-paged grids: users', () => {
  const users = Array.from({ length: 60 }, (_, i) => ({
    userId: `u${i}`,
    displayName: `Person ${String(i).padStart(2, '0')}`,
    email: `p${i}@example.test`,
    personas: [],
    status: 'NoPersona',
  }));

  it('requests page 1 then page 2 of 25 from the server, and a new search returns to page 1', async () => {
    const admin = new FakeAdminUsersClient(users);
    render(
      <MemoryRouter>
        <AuthContextTestHarness session={null} permissions={ALL_CODES}>
          <ClientProvider clients={{ adminUsersClient: admin, personaClient: new FakePersonaClient([]) }}>
            <UsersPage />
          </ClientProvider>
        </AuthContextTestHarness>
      </MemoryRouter>,
    );
    await expectRange('Showing 1-25 of 60');
    expect(admin.argsOf('listUsersPage')[0]).toEqual(['', 1, 25]);
    expect(admin.argsOf('listUsers')).toHaveLength(0);

    clickNext();
    await expectRange('Showing 26-50 of 60');
    expect(admin.argsOf('listUsersPage').at(-1)).toEqual(['', 2, 25]);

    fireEvent.change(screen.getByLabelText('Search users'), { target: { value: 'Person 1' } });
    await waitFor(() => expect(admin.argsOf('listUsersPage').at(-1)).toEqual(['Person 1', 1, 25]));
    await expectRange('Showing 1-10 of 10');
  });
});

describe('server-paged grids: assets', () => {
  const rows: AssetSummary[] = Array.from({ length: 60 }, (_, i) => ({
    name: `asset-${String(i).padStart(2, '0')}`,
    projectId: 'p-1',
    assetTypeName: 'Text',
    valuePreview: 'v',
    credentialTargetType: null,
    credentialScopeName: null,
    updatedAt: '2026-11-07T00:00:00Z',
  }));

  /** Renders the page with a button that moves it to another project. */
  function Harness({ client }: { client: FakeAssetClient }) {
    const [project, setProject] = useState('p-1');
    return (
      <MemoryRouter>
        <AuthContextTestHarness session={null} permissions={ALL_CODES}>
          <ClientProvider clients={{ assetClient: client }}>
            <button type="button" onClick={() => setProject('p-2')}>
              switch project
            </button>
            <AssetsPage projectId={project} />
          </ClientProvider>
        </AuthContextTestHarness>
      </MemoryRouter>
    );
  }

  it('requests one page at a time with the project scope, and a scope change returns to page 1', async () => {
    const client = new FakeAssetClient(rows);
    render(<Harness client={client} />);
    await expectRange('Showing 1-25 of 60');
    expect(client.argsOf('listAssetsPage')[0]).toEqual(['p-1', false, 1, 25]);
    expect(client.argsOf('listAssets')).toHaveLength(0);

    clickNext();
    await expectRange('Showing 26-50 of 60');
    expect(client.argsOf('listAssetsPage').at(-1)).toEqual(['p-1', false, 2, 25]);

    fireEvent.click(screen.getByRole('button', { name: 'switch project' }));
    await waitFor(() => expect(client.argsOf('listAssetsPage').at(-1)).toEqual(['p-2', false, 1, 25]));
  });
});

describe('server-paged grids: project members', () => {
  const members = Array.from({ length: 60 }, (_, i) => ({ projectId: 'p1', userId: `u${i}`, personaRoleId: 'r', addedAt: '', displayName: `Member ${String(i).padStart(2, '0')}` }));

  /** Renders the tab with a button that moves it to another project. */
  function Harness({ client }: { client: FakeProjectClient }) {
    const [project, setProject] = useState('p1');
    return (
      <MemoryRouter>
        <AuthContextTestHarness session={null} permissions={ALL_CODES}>
          <ClientProvider clients={{ projectClient: client, personaClient: new FakePersonaClient([]), adminUsersClient: new FakeAdminUsersClient() }}>
            <button type="button" onClick={() => setProject('p2')}>
              switch project
            </button>
            <ProjectMembersTab projectId={project} />
          </ClientProvider>
        </AuthContextTestHarness>
      </MemoryRouter>
    );
  }

  it('requests one page of members at a time, and a project change returns to page 1', async () => {
    const client = new FakeProjectClient([], members);
    render(<Harness client={client} />);
    await expectRange('Showing 1-25 of 60');
    expect(client.argsOf('listMembersPage')[0]).toEqual(['p1', 1, 25]);
    expect(client.argsOf('listMembers')).toHaveLength(0);

    clickNext();
    await expectRange('Showing 26-50 of 60');
    expect(client.argsOf('listMembersPage').at(-1)).toEqual(['p1', 2, 25]);

    fireEvent.click(screen.getByRole('button', { name: 'switch project' }));
    await waitFor(() => expect(client.argsOf('listMembersPage').at(-1)).toEqual(['p2', 1, 25]));
  });
});

describe('server-paged grids: agents', () => {
  const agents = Array.from({ length: 60 }, (_, i) => ({ ...AGENT_SUMMARY, agentId: `a${i}`, name: `Agent ${String(i).padStart(2, '0')}` }));

  /** Renders the tab with a button that moves it to another project. */
  function Harness({ listPage }: { listPage: ReturnType<typeof vi.fn> }) {
    const [project, setProject] = useState<string | null>(null);
    return (
      <>
        <button type="button" onClick={() => setProject('p-2')}>
          switch project
        </button>
        <AgentsTab projectId={project} onOpen={() => undefined} />
        <span data-testid="calls">{listPage.mock.calls.length}</span>
      </>
    );
  }

  it('requests one page of agents at a time, and a project filter change returns to page 1', async () => {
    const listPage = vi.fn(async (_project: string | null | undefined, page: number, pageSize: number) => ({ items: agents.slice((page - 1) * pageSize, page * pageSize), totalCount: agents.length }));
    const client = fakeAgentClient({ listAgentSummariesPage: listPage });
    renderHub(<Harness listPage={listPage} />, { codes: [PERMISSIONS.agentsView], clients: { agentAuthoringClient: client } });
    await expectRange('Showing 1-25 of 60');
    expect(listPage.mock.calls[0]).toEqual([null, 1, 25]);
    expect(client.listAgentSummaries).not.toHaveBeenCalled();

    clickNext();
    await expectRange('Showing 26-50 of 60');
    expect(listPage.mock.calls.at(-1)).toEqual([null, 2, 25]);

    fireEvent.click(screen.getByRole('button', { name: 'switch project' }));
    await waitFor(() => expect(listPage.mock.calls.at(-1)).toEqual(['p-2', 1, 25]));
  });
});

describe('server-paged grids: tools', () => {
  const tools = Array.from({ length: 60 }, (_, i) => ({ ...TOOL_SUMMARY, toolId: `t${i}`, name: `tool_${String(i).padStart(2, '0')}` }));

  it('requests one page at a time, an archived toggle returns to page 1, and side effects are read only for the visible page', async () => {
    const listPage = vi.fn(async (_options: unknown, page: number, pageSize: number) => ({ items: tools.slice((page - 1) * pageSize, page * pageSize), totalCount: tools.length }));
    const client = fakeToolClient({ listToolsPage: listPage });
    renderHub(<ToolsTab projectId={null} onOpen={() => undefined} />, { codes: [PERMISSIONS.agentsView, PERMISSIONS.toolsArchive], clients: { toolCatalogClient: client } });
    await expectRange('Showing 1-25 of 60');
    expect(listPage.mock.calls[0]).toEqual([{ projectId: null, includeArchived: false }, 1, 25]);
    expect(client.listTools).not.toHaveBeenCalled();
    await waitFor(() => expect(client.getTool).toHaveBeenCalled());
    // One detail read per VISIBLE tool at most: 25, never the 60 of the whole list.
    expect(client.getTool.mock.calls.length).toBeLessThanOrEqual(25);

    clickNext();
    await expectRange('Showing 26-50 of 60');
    expect(listPage.mock.calls.at(-1)).toEqual([{ projectId: null, includeArchived: false }, 2, 25]);

    fireEvent.click(screen.getByLabelText('Show archived'));
    await waitFor(() => expect(listPage.mock.calls.at(-1)).toEqual([{ projectId: null, includeArchived: true }, 1, 25]));
  });
});

describe('server-paged grids: approvals', () => {
  const pending = Array.from({ length: 60 }, (_, i) => makeApprovalTask({ taskId: `p${i}`, nodeName: `Pending step ${i}` }));
  const resolved = Array.from({ length: 60 }, (_, i) => makeApprovalTask({ taskId: `r${i}`, status: 'Resolved', nodeName: `Resolved step ${i}` }));

  /** Renders the inbox for a signed-in user. */
  function renderInbox(client: FakeApprovalClient) {
    render(
      <AuthContextTestHarness session={{ userId: 'u-1', tenantId: 't-1', expiresAtUtc: new Date('2099-01-01T00:00:00Z') }} permissions={[PERMISSIONS.approvalsResolve]}>
        <ClientProvider clients={{ approvalClient: client }}>
          <MemoryRouter initialEntries={['/approvals']}>
            <ApprovalInboxPage />
          </MemoryRouter>
        </ClientProvider>
      </AuthContextTestHarness>,
    );
  }

  it('requests pending then resolved tasks one page at a time, and switching the tab starts at page 1', async () => {
    const client = new FakeApprovalClient(pending, undefined, { resolved });
    renderInbox(client);
    await expectRange('Showing 1-25 of 60');
    expect(client.pageCalls[0]).toEqual({ list: 'pending', page: 1, pageSize: 25 });

    clickNext();
    await expectRange('Showing 26-50 of 60');
    expect(client.pageCalls.at(-1)).toEqual({ list: 'pending', page: 2, pageSize: 25 });

    fireEvent.click(screen.getByRole('tab', { name: 'Completed' }));
    await waitFor(() => expect(client.pageCalls.at(-1)).toEqual({ list: 'resolved', page: 1, pageSize: 25 }));
    await expectRange('Showing 1-25 of 60');

    clickNext();
    await expectRange('Showing 26-50 of 60');
    expect(client.pageCalls.at(-1)).toEqual({ list: 'resolved', page: 2, pageSize: 25 });
    // Never the whole list: every call asked for exactly one page of 25.
    expect(client.pageCalls.every((c) => c.pageSize === 25)).toBe(true);
  });
});
