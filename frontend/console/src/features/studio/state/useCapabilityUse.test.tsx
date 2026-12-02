// File: useCapabilityUse.test.tsx
// Added 2026-12-02 (build-capabilities-17d). Tests how Studio decides an agent step's "Can use" items: the link state of a connection for the project
// (approved, a change waiting still counts as approved, only a first request waiting, missing, not known without a project or readable links, none for a
// capability without a connection), the names (capability from the server's list, connection from the connections list or the link rows), and the hook:
// no request at all when no pinned version declares a capability, the project's links read once per project, a failed read leaves the link not known
// (never "missing"), and the model appears only after the reads finish. Also the capability map the pin lookup now yields.

import { renderHook, waitFor } from '@testing-library/react';
import type { ReactNode } from 'react';
import { describe, expect, it, vi } from 'vitest';
import { ApiError } from '@/shared/api/errors';
import { ClientProvider } from '@/shared/api/ClientProvider';
import type { AgentCatalogDetail } from '@/shared/api/IAgentCatalogClient';
import type { IConnectionsClient } from '@/shared/api/IConnectorFrameworkClient';
import type { IProjectLinksClient } from '@/shared/api/IProjectLinksClient';
import { AGENT_ID, AGENT_V1, AGENT_SUMMARY, agentVersion } from '@/shared/test/agentHubFixtures';
import { CONN_BROWSER, CONN_SQL, capabilityTypes, connectionSummaries, declared, fakeCapabilityClient } from '@/shared/test/capabilityFixtures';
import { linkRow } from '@/shared/test/projectLinksFixtures';
import type { WorkflowGraph } from '../domain/types';
import { buildCapabilityUse, linkStateOf, useCapabilityUse } from './useCapabilityUse';
import { computeAgentCapabilities } from './useAgentVersionPins';

const side = (connectionId: string, name: string, over = {}) => ({ ...linkRow(over), connection: { id: connectionId, name, typeKey: 'x' }, usedBy: { workflows: 0, intakes: 0 } });

describe('linkStateOf', () => {
  const rows = [side(CONN_BROWSER, 'Vendor Portal'), side('w', 'Waiting', { status: 'WaitingForApproval', approvedRevisionId: null }), side('cw', 'Change waiting', { status: 'ChangeWaitingForApproval' })];
  it('answers each state', () => {
    expect(linkStateOf(null, 'p1', rows)).toBe('none');
    expect(linkStateOf(CONN_BROWSER, 'p1', rows)).toBe('approved');
    expect(linkStateOf('cw', 'p1', rows)).toBe('approved');
    expect(linkStateOf('w', 'p1', rows)).toBe('waiting');
    expect(linkStateOf(CONN_SQL, 'p1', rows)).toBe('missing');
    expect(linkStateOf(CONN_BROWSER.toUpperCase(), 'p1', rows)).toBe('approved');
  });
  it('claims nothing without a project or readable links', () => {
    expect(linkStateOf(CONN_SQL, null, rows)).toBe('unknown');
    expect(linkStateOf(CONN_SQL, 'p1', null)).toBe('unknown');
    expect(linkStateOf(CONN_SQL, 'p1', undefined)).toBe('unknown');
  });
});

describe('buildCapabilityUse', () => {
  it('names capabilities from the list and connections from the names map, in declaration order', () => {
    const caps = new Map([['v1', [declared(), declared({ capabilityKey: 'maths', connectionId: null, allowedOperations: ['evaluate'] }), declared({ capabilityKey: 'mystery', connectionId: 'zz' })]]]);
    const out = buildCapabilityUse(caps, capabilityTypes(), new Map([[CONN_BROWSER, 'Vendor Portal']]), 'p1', [side(CONN_BROWSER, 'Vendor Portal')]);
    expect(out.byVersion.get('v1')).toEqual([
      { capabilityKey: 'webby', capabilityName: 'Browser', connectionId: CONN_BROWSER, connectionName: 'Vendor Portal', link: 'approved' },
      { capabilityKey: 'maths', capabilityName: 'Calculate', connectionId: null, connectionName: null, link: 'none' },
      { capabilityKey: 'mystery', capabilityName: 'mystery', connectionId: 'zz', connectionName: null, link: 'missing' },
    ]);
  });
});

describe('computeAgentCapabilities', () => {
  it('maps each pinned version to its capabilities (none for an older server) and skips unknown versions', () => {
    const graph: WorkflowGraph = { startNodeId: 'a', nodes: [{ nodeId: 'a', nodeType: 'agent.invoke', properties: { AgentId: AGENT_ID, AgentVersionId: AGENT_V1 } }, { nodeId: 'b', nodeType: 'agent.invoke', properties: { AgentId: AGENT_ID, AgentVersionId: 'gone' } }], edges: [] };
    const detail = (capabilities?: ReturnType<typeof declared>[]) => ({ agent: AGENT_SUMMARY, versions: [agentVersion({ capabilities })] }) as unknown as AgentCatalogDetail;
    expect(computeAgentCapabilities(graph, new Map([[AGENT_ID, detail([declared()])]])).get(AGENT_V1)).toEqual([declared()]);
    expect(computeAgentCapabilities(graph, new Map([[AGENT_ID, detail(undefined)]])).get(AGENT_V1)).toEqual([]);
    expect(computeAgentCapabilities(graph, new Map([[AGENT_ID, detail([declared()])]])).has('gone')).toBe(false);
    expect(computeAgentCapabilities(graph, new Map([[AGENT_ID, null]])).size).toBe(0);
  });
});

describe('useCapabilityUse', () => {
  /** Wraps the hook in the faked clients. */
  function setup(opts: { links?: () => Promise<unknown>; connections?: () => Promise<unknown> } = {}) {
    const capabilityTypesClient = fakeCapabilityClient();
    const connectionsClient = { listConnections: vi.fn(opts.connections ?? (() => Promise.resolve(connectionSummaries()))) } as unknown as IConnectionsClient;
    const projectLinksClient = { listForProject: vi.fn(opts.links ?? (() => Promise.resolve([side(CONN_BROWSER, 'Vendor Portal')]))) } as unknown as IProjectLinksClient;
    const wrapper = ({ children }: { children: ReactNode }) => <ClientProvider clients={{ capabilityTypesClient, connectionsClient, projectLinksClient }}>{children}</ClientProvider>;
    return { wrapper, capabilityTypesClient, connectionsClient, projectLinksClient };
  }
  const caps = new Map([['v1', [declared(), declared({ capabilityKey: 'datastore', connectionId: CONN_SQL, allowedOperations: ['describe'] })]]]);

  it('makes no request when no pinned version declares a capability', () => {
    const { wrapper, capabilityTypesClient, connectionsClient, projectLinksClient } = setup();
    const { result } = renderHook(() => useCapabilityUse(new Map([['v1', []]]), 'p1'), { wrapper });
    expect(result.current).toBeUndefined();
    expect(capabilityTypesClient.listTypes).not.toHaveBeenCalled();
    expect(connectionsClient.listConnections).not.toHaveBeenCalled();
    expect(projectLinksClient.listForProject).not.toHaveBeenCalled();
  });

  it('builds the items from the three reads: an approved link, and one that is missing', async () => {
    const { wrapper, projectLinksClient } = setup();
    const { result } = renderHook(() => useCapabilityUse(caps, 'p1'), { wrapper });
    expect(result.current).toBeUndefined();
    await waitFor(() => expect(result.current).toBeDefined());
    expect(result.current?.byVersion.get('v1')?.map((i) => [i.capabilityName, i.connectionName, i.link])).toEqual([
      ['Browser', 'Vendor Portal', 'approved'],
      ['SQL', 'DemoLab ERP', 'missing'],
    ]);
    expect(projectLinksClient.listForProject).toHaveBeenCalledWith('p1');
  });

  it('does not read links, and claims nothing, when no project is selected', async () => {
    const { wrapper, projectLinksClient } = setup();
    const { result } = renderHook(() => useCapabilityUse(caps, null), { wrapper });
    await waitFor(() => expect(result.current).toBeDefined());
    expect(projectLinksClient.listForProject).not.toHaveBeenCalled();
    expect(result.current?.byVersion.get('v1')?.every((i) => i.link === 'unknown')).toBe(true);
  });

  it('leaves the link not known (never missing) when the links cannot be read, and names a linked connection from its link row when connections cannot be listed', async () => {
    const { wrapper } = setup({ links: () => Promise.reject(new ApiError('no', 403, 'forbidden')) });
    const { result } = renderHook(() => useCapabilityUse(caps, 'p1'), { wrapper });
    await waitFor(() => expect(result.current).toBeDefined());
    expect(result.current?.byVersion.get('v1')?.every((i) => i.link === 'unknown')).toBe(true);

    const second = setup({ connections: () => Promise.reject(new ApiError('no', 403, 'forbidden')) });
    const again = renderHook(() => useCapabilityUse(caps, 'p1'), { wrapper: second.wrapper });
    await waitFor(() => expect(again.result.current).toBeDefined());
    const items = again.result.current?.byVersion.get('v1') ?? [];
    expect(items[0]).toMatchObject({ connectionName: 'Vendor Portal', link: 'approved' });
    expect(items[1]).toMatchObject({ connectionName: null, link: 'missing' });
  });

  it('reads the links again when the project changes', async () => {
    const { wrapper, projectLinksClient } = setup();
    const { result, rerender } = renderHook(({ p }) => useCapabilityUse(caps, p), { wrapper, initialProps: { p: 'p1' } });
    await waitFor(() => expect(result.current).toBeDefined());
    rerender({ p: 'p2' });
    await waitFor(() => expect(projectLinksClient.listForProject).toHaveBeenCalledWith('p2'));
  });
});
