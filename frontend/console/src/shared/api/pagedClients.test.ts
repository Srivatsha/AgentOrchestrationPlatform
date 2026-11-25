/**
 * File: pagedClients.test.ts
 * The real HTTP clients' one-page list methods (build-console-pagination), against a mocked network (MSW). Each method must
 * send EXACTLY the page and page size it was given (never the largest page, never a loop over every page), carry its filters
 * and search text to the server, and return the server's rows with the server's total count.
 */
import { describe, expect, it } from 'vitest';
import { http, HttpResponse } from 'msw';
import { mockServer } from './mocks/server';
import { HttpAdminUsersClient } from './HttpAdminUsersClient';
import { HttpAgentCatalogClient } from './HttpAgentCatalogClient';
import { HttpApprovalClient } from './HttpApprovalClient';
import { HttpAssetClient } from './HttpAssetClient';
import { HttpProjectClient } from './HttpProjectClient';
import { HttpToolCatalogClient } from './HttpToolCatalogClient';

/** Serves one scripted envelope for a route and records every request URL. */
function serve(path: string, items: unknown[], totalCount: number, page = 2, pageSize = 25) {
  const urls: URL[] = [];
  mockServer.use(
    http.get(path, ({ request }) => {
      urls.push(new URL(request.url));
      return HttpResponse.json({ items, totalCount, page, pageSize });
    }),
  );
  return urls;
}

const TASK = {
  taskId: 't1',
  runId: 'r1',
  nodeId: 'n',
  nodeName: 'Step',
  assigneeKind: 'role',
  assignee: 'Approver',
  status: 'Pending',
  createdAt: '2026-11-07T10:00:00Z',
  slaDueAt: '2026-11-07T12:00:00Z',
  slaBreached: false,
  workflowId: null,
  workflowName: null,
  workflowVersionNumber: null,
  resolvedBy: null,
  resolvedByName: null,
  decision: null,
  comment: null,
  resolvedAt: null,
};

describe('HTTP clients: one server page per call', () => {
  it('approvals: pending and resolved send the page and size and map the rows', async () => {
    const urls = serve('/api/v1/approvals', [TASK], 150);
    const client = new HttpApprovalClient();
    const pending = await client.listPendingTasksPage(2, 25);
    const resolved = await client.listResolvedTasksPage(3, 50);
    expect(urls).toHaveLength(2);
    expect(urls[0].searchParams.get('state')).toBe('pending');
    expect([urls[0].searchParams.get('page'), urls[0].searchParams.get('pageSize')]).toEqual(['2', '25']);
    expect(urls[1].searchParams.get('state')).toBe('resolved');
    expect([urls[1].searchParams.get('page'), urls[1].searchParams.get('pageSize')]).toEqual(['3', '50']);
    expect(pending.totalCount).toBe(150);
    expect(pending.items[0].createdAt).toBeInstanceOf(Date);
    expect(resolved.totalCount).toBe(150);
  });

  it('approvals: the team list adds scope=team and the default sends no scope', async () => {
    const urls = serve('/api/v1/approvals', [TASK], 3);
    const client = new HttpApprovalClient();
    await client.listPendingTasksPage(1, 25, 'team');
    await client.listPendingTasksPage(1, 25);
    expect(urls[0].searchParams.get('scope')).toBe('team');
    expect(urls[0].searchParams.get('state')).toBe('pending');
    expect(urls[1].searchParams.get('scope')).toBeNull();
  });

  it('users: sends the search with the page and size and returns the server total', async () => {
    const urls = serve('/api/v1/admin/users', [{ userId: 'u' }], 40);
    const result = await new HttpAdminUsersClient().listUsersPage(' bo ', 2, 25);
    expect(urls).toHaveLength(1);
    expect(urls[0].searchParams.get('search')).toBe('bo');
    expect([urls[0].searchParams.get('page'), urls[0].searchParams.get('pageSize')]).toEqual(['2', '25']);
    expect(result).toEqual({ items: [{ userId: 'u' }], totalCount: 40 });
  });

  it('assets: sends the project scope or the Shared view with the page and size', async () => {
    const urls = serve('/api/v1/assets', [], 0);
    const client = new HttpAssetClient();
    await client.listAssetsPage('p-1', false, 2, 25);
    await client.listAssetsPage(null, true, 1, 100);
    await client.listAssetsPage(undefined, false, 1, 25);
    expect(urls[0].searchParams.get('projectId')).toBe('p-1');
    expect(urls[0].searchParams.get('sharedOnly')).toBeNull();
    expect(urls[1].searchParams.get('sharedOnly')).toBe('true');
    expect([urls[1].searchParams.get('page'), urls[1].searchParams.get('pageSize')]).toEqual(['1', '100']);
    expect(urls[2].searchParams.get('projectId')).toBeNull();
    expect(urls[2].searchParams.get('sharedOnly')).toBeNull();
  });

  it('project members: sends the page and size to the project route', async () => {
    const urls = serve('/api/v1/projects/p1/members', [{ userId: 'u' }], 90);
    const result = await new HttpProjectClient().listMembersPage('p1', 3, 25);
    expect([urls[0].searchParams.get('page'), urls[0].searchParams.get('pageSize')]).toEqual(['3', '25']);
    expect(result.totalCount).toBe(90);
  });

  it('agents: sends the project filter with the page and size', async () => {
    const urls = serve('/api/v1/agents', [{ agentId: 'a' }], 60);
    const result = await new HttpAgentCatalogClient().listAgentSummariesPage('p-9', 2, 25);
    expect(urls[0].searchParams.get('projectId')).toBe('p-9');
    expect([urls[0].searchParams.get('page'), urls[0].searchParams.get('pageSize')]).toEqual(['2', '25']);
    expect(result.totalCount).toBe(60);
  });

  it('tools: sends the project filter and the archived flag (only when true) with the page and size', async () => {
    const urls = serve('/api/v1/tools', [{ toolId: 't' }], 70);
    const client = new HttpToolCatalogClient();
    await client.listToolsPage({ projectId: 'p-9', includeArchived: true }, 2, 25);
    await client.listToolsPage({ includeArchived: false }, 1, 50);
    expect(urls[0].searchParams.get('projectId')).toBe('p-9');
    expect(urls[0].searchParams.get('includeArchived')).toBe('true');
    expect([urls[0].searchParams.get('page'), urls[0].searchParams.get('pageSize')]).toEqual(['2', '25']);
    expect(urls[1].searchParams.get('includeArchived')).toBeNull();
    expect([urls[1].searchParams.get('page'), urls[1].searchParams.get('pageSize')]).toEqual(['1', '50']);
  });
});
