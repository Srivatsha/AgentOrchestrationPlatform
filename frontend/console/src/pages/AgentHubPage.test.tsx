/**
 * File: AgentHubPage.test.tsx
 * Added 2026-11-13 (build-library-console). Component tests for the Agent Hub page with the narrow client
 * interfaces faked (never the network): the four tabs held in the URL, the loading, empty, error and 403 state of
 * the Agents, Tools and Connectors tabs, the read-only Node types tab, the columns each table shows (tools have no
 * Owner column), "Where used" including its 404 and 403 handling, and which controls each permission reveals.
 */
import { fireEvent, screen, waitFor, within } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import { ApiError } from '../api/errors';
import { PERMISSIONS } from '../auth/permissions';
import { AgentHubPage } from './AgentHubPage';
import { buildNodeTypeRegistry } from '../studio/domain/nodeTypes/registry';
import { NodeTypesTab } from '../components/agenthub/NodeTypesTab';
import { AGENT_SUMMARY, TOOL_SUMMARY, fakeAgentClient, fakeConnectorClient, fakeToolClient, renderHub } from '../test/agentHubFixtures';

const VIEW = [PERMISSIONS.agentsView];
const FORBIDDEN = () => Promise.reject(new ApiError('no', 403, 'forbidden'));

describe('AgentHubPage tabs', () => {
  it('shows the four tabs, in order, and the page header links to the Agent Hub help page', () => {
    renderHub(<AgentHubPage />, { codes: VIEW, clients: { agentAuthoringClient: fakeAgentClient(), toolCatalogClient: fakeToolClient(), connectorCatalogClient: fakeConnectorClient() } });
    expect(screen.getAllByRole('tab').map((t) => t.textContent)).toEqual(['Agents', 'Tools', 'Connectors', 'Node types']);
    expect(screen.getByRole('heading', { level: 1, name: 'Agent Hub' })).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Help for this page' })).toHaveAttribute('href', '/help/agent-hub');
    expect(screen.queryByRole('tab', { name: /knowledge/i })).not.toBeInTheDocument();
  });

  it('opens the tab named in the URL', async () => {
    renderHub(<AgentHubPage />, { codes: VIEW, url: '/agent-hub?tab=connectors', clients: { connectorCatalogClient: fakeConnectorClient() } });
    expect(await screen.findByText('Generic HTTP/REST API')).toBeInTheDocument();
    expect(screen.getByRole('tab', { name: 'Connectors' })).toHaveAttribute('aria-selected', 'true');
  });
});

describe('Agents tab', () => {
  it('shows loading, then a dense table with name, project, owner, latest version, status and where used', async () => {
    let resolve!: (v: unknown) => void;
    const client = fakeAgentClient({ listAgentSummaries: vi.fn().mockReturnValue(new Promise((r) => (resolve = r))) });
    renderHub(<AgentHubPage />, { codes: VIEW, clients: { agentAuthoringClient: client } });
    expect(screen.getByText('Loading agents…')).toBeInTheDocument();
    resolve([AGENT_SUMMARY]);
    const table = await screen.findByRole('table', { name: 'Agents' });
    expect(within(table).getAllByRole('columnheader').map((h) => h.textContent)).toEqual(['Name', 'Project', 'Owner', 'Latest version', 'Status', 'Where used']);
    const row = within(table).getByRole('row', { name: /Triage agent/ });
    expect(within(row).getByText('Support')).toBeInTheDocument();
    expect(within(row).getByText('Alex Owner')).toBeInTheDocument();
    expect(within(row).getByText('v1 (v2 draft)')).toBeInTheDocument();
    expect(within(row).getByText('Published')).toBeInTheDocument();
  });

  it('shows an empty state', async () => {
    renderHub(<AgentHubPage />, { codes: VIEW, clients: { agentAuthoringClient: fakeAgentClient({ listAgentSummaries: vi.fn().mockResolvedValue([]) }) } });
    expect(await screen.findByText('No agents yet')).toBeInTheDocument();
  });

  it('shows an error with Retry that reloads', async () => {
    const listAgentSummaries = vi.fn().mockRejectedValueOnce(new ApiError('boom', 500, 'unknown')).mockResolvedValue([AGENT_SUMMARY]);
    renderHub(<AgentHubPage />, { codes: VIEW, clients: { agentAuthoringClient: fakeAgentClient({ listAgentSummaries }) } });
    expect(await screen.findByText('boom')).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Retry' }));
    expect(await screen.findByRole('table', { name: 'Agents' })).toBeInTheDocument();
  });

  it('shows a permission note for a 403, with no Retry', async () => {
    renderHub(<AgentHubPage />, { codes: VIEW, clients: { agentAuthoringClient: fakeAgentClient({ listAgentSummaries: vi.fn().mockImplementation(FORBIDDEN) }) } });
    expect(await screen.findByText(/do not have permission to view agents/)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Retry' })).not.toBeInTheDocument();
  });

  it('hides New agent without agents.manage and shows it with it', async () => {
    const clients = { agentAuthoringClient: fakeAgentClient() };
    const { unmount } = renderHub(<AgentHubPage />, { codes: VIEW, clients });
    await screen.findByRole('table', { name: 'Agents' });
    expect(screen.queryByRole('button', { name: 'New agent' })).not.toBeInTheDocument();
    unmount();
    renderHub(<AgentHubPage />, { codes: [...VIEW, PERMISSIONS.agentsManage], clients });
    expect(await screen.findByRole('button', { name: 'New agent' })).toBeInTheDocument();
  });

  it('creates an agent and opens it in the editor', async () => {
    const client = fakeAgentClient();
    renderHub(<AgentHubPage />, { codes: [...VIEW, PERMISSIONS.agentsManage], clients: { agentAuthoringClient: client, toolCatalogClient: fakeToolClient() } });
    fireEvent.click(await screen.findByRole('button', { name: 'New agent' }));
    const dialog = screen.getByRole('dialog');
    fireEvent.change(within(dialog).getByLabelText('Name'), { target: { value: 'Billing agent' } });
    fireEvent.click(within(dialog).getByRole('button', { name: 'Create agent' }));
    await waitFor(() => expect(client.createAgent).toHaveBeenCalledWith({ projectId: null, name: 'Billing agent', description: null }));
    expect(await screen.findByRole('button', { name: 'Back to agents' })).toBeInTheDocument();
  });

  it('Where used lists the workflows that pin the agent', async () => {
    const client = fakeAgentClient({
      getAgentUsage: vi.fn().mockResolvedValue([{ workflowId: 'w1', workflowName: 'Order flow', projectId: null, workflowVersionId: 'wv1', workflowVersionNumber: 3, workflowVersionStatus: 'Published', agentVersionId: 'x', agentVersionNumber: 1 }]),
    });
    renderHub(<AgentHubPage />, { codes: VIEW, clients: { agentAuthoringClient: client } });
    fireEvent.click(await screen.findByRole('button', { name: 'Where Triage agent is used' }));
    const dialog = screen.getByRole('dialog');
    expect(await within(dialog).findByRole('link', { name: 'Order flow' })).toHaveAttribute('href', '/workflow-studio?workflowId=w1');
    expect(within(dialog).getByText('v3 (Published)')).toBeInTheDocument();
  });

  it('Where used shows "This list may be incomplete." only when the server says truncated', async () => {
    const row = { workflowId: 'w1', workflowName: 'Order flow', projectId: null, workflowVersionId: 'wv1', workflowVersionNumber: 3, workflowVersionStatus: 'Published', agentVersionId: 'x', agentVersionNumber: 1 };
    const truncatedRows = Object.assign([row], { truncated: true });
    const falseRows = Object.assign([row], { truncated: false });
    for (const [rows, expected] of [[truncatedRows, true], [falseRows, false], [[row], false]] as const) {
      const client = fakeAgentClient({ getAgentUsage: vi.fn().mockResolvedValue(rows) });
      const { unmount } = renderHub(<AgentHubPage />, { codes: VIEW, clients: { agentAuthoringClient: client } });
      fireEvent.click(await screen.findByRole('button', { name: 'Where Triage agent is used' }));
      const dialog = screen.getByRole('dialog');
      await within(dialog).findByRole('link', { name: 'Order flow' });
      if (expected) expect(within(dialog).getByText('This list may be incomplete.')).toBeInTheDocument();
      else expect(within(dialog).queryByText('This list may be incomplete.')).not.toBeInTheDocument();
      unmount();
    }
  });

  it('Where used says so plainly for a 404 and for a 403', async () => {
    for (const [status, kind, text] of [[404, 'not-found', /not found, or you cannot reach it/], [403, 'forbidden', /do not have permission to see where this is used/]] as const) {
      const client = fakeAgentClient({ getAgentUsage: vi.fn().mockRejectedValue(new ApiError('x', status, kind)) });
      const { unmount } = renderHub(<AgentHubPage />, { codes: VIEW, clients: { agentAuthoringClient: client } });
      fireEvent.click(await screen.findByRole('button', { name: 'Where Triage agent is used' }));
      expect(await within(screen.getByRole('dialog')).findByText(text)).toBeInTheDocument();
      unmount();
    }
  });
});

describe('Tools tab', () => {
  const url = '/agent-hub?tab=tools';

  it('shows a table with project, latest version and status but no Owner column', async () => {
    renderHub(<AgentHubPage />, { codes: VIEW, url, clients: { toolCatalogClient: fakeToolClient() } });
    const table = await screen.findByRole('table', { name: 'Tools' });
    expect(within(table).getAllByRole('columnheader').map((h) => h.textContent)).toEqual(['Name', 'Project', 'Latest version', 'Status', 'Where used']);
  });

  it('shows loading, empty, error and 403 states', async () => {
    let resolve!: (v: unknown) => void;
    const slow = fakeToolClient({ listTools: vi.fn().mockReturnValue(new Promise((r) => (resolve = r))) });
    const first = renderHub(<AgentHubPage />, { codes: VIEW, url, clients: { toolCatalogClient: slow } });
    expect(screen.getByText('Loading tools…')).toBeInTheDocument();
    resolve([]);
    expect(await screen.findByText('No tools yet')).toBeInTheDocument();
    first.unmount();

    const failing = renderHub(<AgentHubPage />, { codes: VIEW, url, clients: { toolCatalogClient: fakeToolClient({ listTools: vi.fn().mockRejectedValue(new ApiError('tools broke', 500, 'unknown')) }) } });
    expect(await screen.findByText('tools broke')).toBeInTheDocument();
    failing.unmount();

    renderHub(<AgentHubPage />, { codes: VIEW, url, clients: { toolCatalogClient: fakeToolClient({ listTools: vi.fn().mockImplementation(FORBIDDEN) }) } });
    expect(await screen.findByText(/do not have permission to view tools/)).toBeInTheDocument();
  });

  it('hides Show archived and the archive buttons without tools.archive, and never asks for archived tools', async () => {
    const client = fakeToolClient();
    renderHub(<AgentHubPage />, { codes: [...VIEW, PERMISSIONS.toolsManage, PERMISSIONS.toolsPublish], url, clients: { toolCatalogClient: client } });
    await screen.findByRole('table', { name: 'Tools' });
    expect(screen.queryByLabelText('Show archived')).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /archive/i })).not.toBeInTheDocument();
    expect(client.listTools).toHaveBeenCalledWith({ projectId: null, includeArchived: false });
  });

  it('with tools.archive: Show archived reloads with includeArchived, an archived tool offers Unarchive, and Archive asks to confirm', async () => {
    const archived = { ...TOOL_SUMMARY, toolId: 't2', name: 'old_tool', isArchived: true, archivedAt: '2026-11-10T00:00:00Z' };
    const client = fakeToolClient({
      listTools: vi.fn().mockImplementation(async (o: { includeArchived?: boolean }) => (o?.includeArchived ? [TOOL_SUMMARY, archived] : [TOOL_SUMMARY])),
    });
    renderHub(<AgentHubPage />, { codes: [...VIEW, PERMISSIONS.toolsArchive], url, clients: { toolCatalogClient: client } });
    await screen.findByRole('table', { name: 'Tools' });
    expect(screen.queryByText('old_tool')).not.toBeInTheDocument();
    fireEvent.click(screen.getByLabelText('Show archived'));
    expect(await screen.findByText('old_tool')).toBeInTheDocument();
    expect(client.listTools).toHaveBeenLastCalledWith({ projectId: null, includeArchived: true });

    fireEvent.click(screen.getByRole('button', { name: 'Unarchive old_tool' }));
    await waitFor(() => expect(client.unarchiveTool).toHaveBeenCalledWith('t2'));

    fireEvent.click(await screen.findByRole('button', { name: 'Archive lookup_order' }));
    const dialog = screen.getByRole('dialog');
    expect(client.archiveTool).not.toHaveBeenCalled();
    fireEvent.click(within(dialog).getByRole('button', { name: 'Archive' }));
    await waitFor(() => expect(client.archiveTool).toHaveBeenCalledWith(TOOL_SUMMARY.toolId));
  });

  it('Where used for a tool lists agent versions, and a 404 is explained', async () => {
    const used = fakeToolClient({ getToolUsage: vi.fn().mockResolvedValue([{ agentId: 'a1', agentName: 'Triage agent', agentProjectId: null, agentVersionId: 'av', agentVersionNumber: 2, agentVersionStatus: 'Published', toolVersionId: 'tv', toolVersionNumber: 1 }]) });
    const first = renderHub(<AgentHubPage />, { codes: VIEW, url, clients: { toolCatalogClient: used } });
    fireEvent.click(await screen.findByRole('button', { name: 'Where lookup_order is used' }));
    expect(await within(screen.getByRole('dialog')).findByRole('link', { name: 'Triage agent' })).toBeInTheDocument();
    first.unmount();
    renderHub(<AgentHubPage />, { codes: VIEW, url, clients: { toolCatalogClient: fakeToolClient({ getToolUsage: vi.fn().mockRejectedValue(new ApiError('x', 404, 'not-found')) }) } });
    fireEvent.click(await screen.findByRole('button', { name: 'Where lookup_order is used' }));
    expect(await within(screen.getByRole('dialog')).findByText(/not found, or you cannot reach it/)).toBeInTheDocument();
  });
});

describe('Connectors tab', () => {
  const url = '/agent-hub?tab=connectors';

  it('lists connectors read-only with their capabilities', async () => {
    renderHub(<AgentHubPage />, { codes: VIEW, url, clients: { connectorCatalogClient: fakeConnectorClient() } });
    const table = await screen.findByRole('table', { name: 'Registered connectors' });
    expect(within(table).getByText('HttpApi')).toBeInTheDocument();
    expect(within(table).getByText('Screenshot')).toBeInTheDocument();
    expect(screen.queryByRole('button')).not.toBeInTheDocument();
  });

  it('shows loading, empty, error and 403 states', async () => {
    let resolve!: (v: unknown) => void;
    const first = renderHub(<AgentHubPage />, { codes: VIEW, url, clients: { connectorCatalogClient: fakeConnectorClient({ listConnectors: vi.fn().mockReturnValue(new Promise((r) => (resolve = r))) }) } });
    expect(screen.getByText('Loading connectors…')).toBeInTheDocument();
    resolve([]);
    expect(await screen.findByText('No connectors registered')).toBeInTheDocument();
    first.unmount();
    const failing = renderHub(<AgentHubPage />, { codes: VIEW, url, clients: { connectorCatalogClient: fakeConnectorClient({ listConnectors: vi.fn().mockRejectedValue(new ApiError('catalog down', 500, 'unknown')) }) } });
    expect(await screen.findByText('catalog down')).toBeInTheDocument();
    failing.unmount();
    renderHub(<AgentHubPage />, { codes: VIEW, url, clients: { connectorCatalogClient: fakeConnectorClient({ listConnectors: vi.fn().mockImplementation(FORBIDDEN) }) } });
    expect(await screen.findByText(/do not have permission to view connectors/)).toBeInTheDocument();
  });
});

describe('Node types tab', () => {
  it('lists the Studio registry read-only', () => {
    renderHub(<AgentHubPage />, { codes: VIEW, url: '/agent-hub?tab=node-types' });
    const table = screen.getByRole('table', { name: 'Node types available in Workflow Studio' });
    expect(within(table).getByText('agent.invoke')).toBeInTheDocument();
    expect(within(table).getByText('toolkit.http')).toBeInTheDocument();
    expect(screen.queryByRole('button')).not.toBeInTheDocument();
  });

  it('shows an empty state when the registry has no types', () => {
    renderHub(<NodeTypesTab registry={new Map()} />, { codes: VIEW });
    expect(screen.getByText('No node types')).toBeInTheDocument();
  });

  it('builds from the real registry', () => {
    expect(buildNodeTypeRegistry([]).size).toBeGreaterThan(0);
  });
});
